use super::tools::{self, EDIT_LIMIT, FILE_LIMIT, FileInput, Input, Output, Request, Tool};
use anyhow::{Context, Result, anyhow, ensure};
use std::{
    fs::{self, File},
    io::{Read, Write},
    path::{Path, PathBuf},
    sync::{
        Arc,
        atomic::{AtomicBool, Ordering},
    },
    thread::{self, JoinHandle},
    time::Instant,
};

pub enum Operation {
    Run(Request, bool),
    Open(PathBuf),
    Save(PathBuf, Arc<Output>, bool),
}

pub enum Completed {
    Output(Arc<Output>, u128, bool),
    Text(String, bool),
    Attachment(FileInput),
    Saved(usize),
}

pub struct Job {
    pub number: u64,
    pub id: &'static str,
    stop: Arc<AtomicBool>,
    worker: JoinHandle<Result<Completed>>,
}

impl Job {
    pub fn start(number: u64, tool: &'static Tool, operation: Operation) -> Result<Self> {
        let stop = Arc::new(AtomicBool::new(false));
        let flag = Arc::clone(&stop);
        let worker = thread::Builder::new()
            .name("devtools-worker".into())
            .stack_size(8 * 1024 * 1024)
            .spawn(move || match operation {
                Operation::Run(mut request, sample) => {
                    request.stop = flag;
                    let start = Instant::now();
                    let value = tool.run(&request).map_err(|message| {
                        anyhow::Error::msg(message[..message.floor_char_boundary(1600)].to_owned())
                    })?;
                    Ok(Completed::Output(
                        Arc::new(value),
                        start.elapsed().as_millis(),
                        sample,
                    ))
                }
                Operation::Open(path) => open(&path, tool.input, &flag),
                Operation::Save(path, result, png) => {
                    let _guards = super::local::guard(&path, false)?;
                    let data = if png {
                        result.png.as_deref().context("No PNG is available.")?
                    } else {
                        result.binary.as_deref().unwrap_or(result.text.as_bytes())
                    };
                    save_new(&path, data, &flag)?;
                    Ok(Completed::Saved(data.len()))
                }
            })?;
        Ok(Self {
            number,
            id: tool.id,
            stop,
            worker,
        })
    }

    pub fn cancel(&self) {
        self.stop.store(true, Ordering::Relaxed);
    }

    pub fn finished(&self) -> bool {
        self.worker.is_finished()
    }

    pub fn join(self) -> Result<Option<Completed>> {
        let result = self
            .worker
            .join()
            .map_err(|_| anyhow!("The tool stopped. Try a smaller or simpler input."))?;
        // A committed export cannot be treated as cancelled. In-memory changes can still be dropped.
        match result {
            Ok(saved @ Completed::Saved(_)) => Ok(Some(saved)),
            Ok(_) if self.stop.load(Ordering::Relaxed) => Ok(None),
            Err(error) if error.to_string() == tools::CANCELLED => Ok(None),
            other => other.map(Some),
        }
    }
}

fn check(stop: &AtomicBool) -> Result<()> {
    ensure!(!stop.load(Ordering::Relaxed), tools::CANCELLED);
    Ok(())
}

pub fn read_limited(path: &Path, limit: usize, stop: &AtomicBool) -> Result<Vec<u8>> {
    check(stop)?;
    let mut file = File::open(path).context("Could not open the file.")?;
    let metadata = file.metadata()?;
    ensure!(metadata.is_file(), "Select a regular file.");
    let maximum = || format!("Select a file up to {} KiB.", limit / 1024);
    ensure!(metadata.len() <= limit as u64, maximum());
    let mut bytes = Vec::with_capacity(metadata.len() as usize);
    let mut buffer = [0; 64 * 1024];
    loop {
        check(stop)?;
        let n = file.read(&mut buffer)?;
        if n == 0 {
            return Ok(bytes);
        }
        ensure!(bytes.len() + n <= limit, maximum());
        bytes.extend_from_slice(&buffer[..n]);
    }
}

fn open(path: &Path, input: Input, stop: &AtomicBool) -> Result<Completed> {
    ensure!(input != Input::None, "This generator has no input.");
    let _guards = super::local::guard(path, true)?;
    if input == Input::TextOrFile {
        let name = path
            .file_name()
            .context("Choose a file.")?
            .to_string_lossy();
        let bytes = read_limited(path, FILE_LIMIT, stop)?;
        Ok(Completed::Attachment(FileInput {
            name: name.into_owned(),
            data: bytes.into(),
        }))
    } else {
        let mut text = String::from_utf8(read_limited(path, EDIT_LIMIT, stop)?)
            .context("Choose a UTF-8 document, or use Hex inspector for raw bytes.")?;
        ensure!(!text.contains('\0'), "Null bytes found. Try Hex inspector.");
        let bom = text.starts_with('\u{feff}');
        if bom {
            text.drain(..3);
        }
        Ok(Completed::Text(text, bom))
    }
}

pub fn save_new(path: &Path, bytes: &[u8], stop: &AtomicBool) -> Result<()> {
    check(stop)?;
    let mut file = File::create_new(path).context("Choose a new, unused filename.")?;
    let written: Result<()> = (|| {
        for chunk in bytes.chunks(64 * 1024) {
            check(stop)?;
            file.write_all(chunk)?;
        }
        file.sync_all()?;
        check(stop)
    })();
    drop(file);
    if written.is_err() {
        fs::remove_file(path).context("Could not remove the incomplete export.")?;
    }
    written
}
