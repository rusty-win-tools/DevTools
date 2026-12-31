#[path = "jobs.rs"]
mod jobs;
#[path = "local.rs"]
mod local;
#[path = r"..\..\..\src\tools\mod.rs"]
mod tools;

use anyhow::{Context, Result, bail, ensure};
use jobs::{Completed, Job, Operation};
use serde_json::{Value, json};
use std::{
    collections::{BTreeSet, HashMap},
    path::Path,
    sync::{Arc, atomic::AtomicBool},
};
use tools::{EDIT_LIMIT, FILE_LIMIT, Field, FileInput, Input, Output, Preview, Tool};

const PAGE_BYTES: usize = 32 * 1024;

#[derive(Default)]
pub struct Engine {
    files: HashMap<&'static str, FileInput>,
    results: HashMap<&'static str, Arc<Output>>,
    job: Option<Job>,
    serial: u64,
}

impl Drop for Engine {
    fn drop(&mut self) {
        if let Some(job) = self.job.take() {
            job.cancel();
            let _ = job.join();
        }
    }
}

fn tool(id: &Value) -> Result<&'static Tool> {
    tools::catalog()
        .find(|(_, t)| id == t.id)
        .map(|(_, t)| t)
        .context("Choose a tool in the library.")
}

fn catalog(query: &str) -> Vec<Value> {
    tools::catalog()
        .filter(|(index, t)| t.matches(*index, query))
        .map(|(index, t)| {
            let fields: Vec<_> = t
                .fields
                .iter()
                .map(|field| match field {
                    Field::Choice(name, values) => json!({"name": name, "choices": values}),
                    Field::Flag(name, _) => json!({"name": name, "flag": true}),
                    Field::Value(name, _) => json!({"name": name}),
                })
                .collect();
            let input = match t.input {
                Input::None => "none",
                Input::Optional => "filter",
                Input::Text => "text",
                Input::TextOrFile => "file",
            };
            json!({
                "id": t.id, "name": t.name, "help": t.help, "tags": t.tags,
                "group": tools::NAV[index].1, "glyph": tools::NAV[index].0,
                "input": input, "second": t.pair.map(|pair| pair.0),
                "fields": fields, "defaults": t.request(false).options
            })
        })
        .collect()
}

fn local_path(path: &Value) -> Result<&Path> {
    let path = Path::new(path.as_str().context("Choose a local file.")?);
    ensure!(
        crate::store::local(path),
        "Select a local file, not a share, device or alternate stream."
    );
    Ok(path)
}

fn input_path(r: &Value) -> Result<&Path> {
    match r.get("paths") {
        Some(paths) => {
            let Some([file]) = paths.as_array().map(Vec::as_slice) else {
                bail!("Choose one file per tool input.");
            };
            ensure!(r.get("path").is_none(), "Choose one file per tool input.");
            local_path(file)
        }
        None => local_path(&r["path"]),
    }
}

fn favorites() -> Result<BTreeSet<String>> {
    let path = crate::data_dir()?.join("favorites.json");
    if !path.try_exists()? {
        return Ok(BTreeSet::new());
    }
    serde_json::from_slice(&jobs::read_limited(
        &path,
        16 * 1024,
        &AtomicBool::new(false),
    )?)
    .context("The preview favorites file could not be read.")
}

fn excerpt(text: &str) -> String {
    if text.len() <= 180 {
        text.to_owned()
    } else {
        format!("{}…", &text[..text.floor_char_boundary(180)])
    }
}

fn tree_node(key: &str, value: &Value) -> Value {
    let (text, expand) = match value {
        Value::Object(fields) => (format!("{{ {} }}", fields.len()), !fields.is_empty()),
        Value::Array(items) => (format!("[ {} ]", items.len()), !items.is_empty()),
        Value::String(s) => (format!("{:?}", excerpt(s)), false),
        _ => (value.to_string(), false),
    };
    json!({"label": format!("{key}   {text}"), "expand":expand})
}

fn preview(output: &Output) -> Value {
    match &output.preview {
        None => Value::Null,
        Some(Preview::Json(value)) => {
            json!({"kind": "json", "root":tree_node("Root", value)})
        }
        Some(Preview::Colors(colors)) => json!({"kind": "colors", "colors": colors}),
        Some(Preview::Contrast { fg, bg }) => json!({"kind": "contrast", "fg": fg, "bg": bg}),
        Some(Preview::Gradient { colors, degrees }) => {
            json!({"kind": "gradient", "colors": colors, "degrees": degrees})
        }
        Some(Preview::Qr { size, dark }) => {
            let modules: String = dark.iter().map(|v| if *v { '1' } else { '0' }).collect();
            json!({"kind": "qr", "size": size, "modules": modules})
        }
        Some(Preview::Placeholder {
            size,
            fg,
            bg,
            label,
            font_size,
        }) => {
            json!({"kind": "placeholder", "size": size, "fg": fg, "bg": bg, "label": label, "font": font_size})
        }
    }
}

fn page(output: &Output, index: u64) -> Result<Value> {
    let text = &output.text;
    let pages = text.len().div_ceil(PAGE_BYTES).max(1);
    ensure!(index < pages as u64, "That result page is unavailable.");
    let start = index as usize * PAGE_BYTES;
    let page = &text[text.floor_char_boundary(start)..text.floor_char_boundary(start + PAGE_BYTES)];
    Ok(json!({"text": page, "index": index, "pages": pages}))
}

fn branch(output: &Output, r: &Value) -> Result<Value> {
    const CHUNK: usize = 100;
    let Some(Preview::Json(root)) = &output.preview else {
        bail!("This result does not contain a JSON tree.");
    };
    let path: Vec<usize> = serde_json::from_value(r["path"].clone())?;
    ensure!(path.len() <= 128, "Switch to text for deeper levels.");
    let mut node = root;
    for index in path {
        node = match node {
            Value::Object(fields) => fields.values().nth(index),
            Value::Array(rows) => rows.get(index),
            _ => None,
        }
        .context("This JSON branch is no longer available.")?;
    }
    let offset = usize::try_from(r["offset"].as_u64().unwrap_or_default())?;
    let (total, rows): (_, Vec<_>) = match node {
        Value::Object(fields) => (
            fields.len(),
            fields
                .iter()
                .skip(offset)
                .take(CHUNK)
                .map(|(key, value)| tree_node(&format!("{:?}", excerpt(key)), value))
                .collect(),
        ),
        Value::Array(items) => (
            items.len(),
            items
                .iter()
                .enumerate()
                .skip(offset)
                .take(CHUNK)
                .map(|(i, value)| tree_node(&format!("[{i}]"), value))
                .collect(),
        ),
        _ => bail!("Select an object or array."),
    };
    ensure!(
        offset == 0 || offset < total,
        "That JSON range is unavailable."
    );
    Ok(json!({"total":total,"chunk":CHUNK,"rows":rows}))
}

impl Engine {
    fn start(&mut self, t: &'static Tool, operation: Operation, request: &Value) -> Result<Value> {
        self.serial += 1;
        let job = Job::start(self.serial, t, operation)?;
        if request["background"] == true {
            self.job = Some(job);
            Ok(json!({"job": self.serial}))
        } else {
            self.finish(job)
        }
    }

    fn finish(&mut self, job: Job) -> Result<Value> {
        let id = job.id;
        match job.join()? {
            None => Ok(json!({"cancelled":true})),
            Some(Completed::Output(out, ms, sample)) => {
                let info = json!({
                    "bytes": out.size(), "ms": ms, "extension": out.extension,
                    "binary": out.binary.is_some(),
                    "copy": out.binary.is_none() && !out.text.is_empty() && !out.text.contains('\0'),
                    "png": out.png.is_some(), "preview": preview(&out), "page": page(&out, 0)?
                });
                if sample {
                    self.files.remove(id);
                }
                self.results.insert(id, out);
                Ok(info)
            }
            Some(Completed::Text(text, bom)) => Ok(json!({"text":text,"bom":bom})),
            Some(Completed::Attachment(file)) => {
                let info = json!({"file": file.name, "bytes": file.data.len()});
                self.files.insert(id, file);
                Ok(info)
            }
            Some(Completed::Saved(len)) => Ok(json!(len)),
        }
    }

    pub fn handle(&mut self, r: &Value) -> Result<Value> {
        let op = r["op"].as_str().context("Choose an operation.")?;
        match op {
            "catalog" => return Ok(json!(catalog(r["query"].as_str().unwrap_or_default()))),
            "favorites" => return Ok(json!(favorites()?)),
            "cancel" | "progress" => {
                let job = self
                    .job
                    .as_ref()
                    .filter(|job| r["job"] == job.number)
                    .context("That operation is no longer active.")?;
                if op == "cancel" {
                    job.cancel();
                    return Ok(json!(true));
                }
                if !job.finished() {
                    return Ok(json!({"pending":true}));
                }
                let completed = self.job.take().context("Operation already completed.")?;
                return self.finish(completed);
            }
            _ if self.job.is_some() && op != "favorite" => {
                bail!("Finish or cancel the current operation.")
            }
            "clearAll" => {
                self.results.clear();
                self.files.clear();
                return Ok(Value::Null);
            }
            _ => {}
        }
        let t = tool(&r["id"])?;
        match op {
            "favorite" => {
                let mut list = favorites()?;
                if r["on"] == true {
                    list.insert(t.id.into());
                } else {
                    list.remove(t.id);
                }
                crate::store::save(
                    &crate::data_dir()?.join("favorites.json"),
                    serde_json::to_vec(&list)?,
                )?;
                Ok(json!(list))
            }
            "open" => self.start(t, Operation::Open(input_path(r)?.to_owned()), r),
            "sample" => {
                ensure!(t.input != Input::None, "This generator has no input.");
                let example = t.request(true);
                Ok(json!({"text":example.text, "second": example.second}))
            }
            "detach" | "clear" => {
                self.files.remove(t.id);
                if op == "clear" {
                    self.results.remove(t.id);
                }
                Ok(Value::Null)
            }
            "run" => {
                if r["sample"] == true {
                    ensure!(t.input != Input::None, "This generator has no input.");
                    return self.start(t, Operation::Run(t.request(true), true), r);
                }
                let mut request = t.request(false);
                request.text = r["text"].as_str().unwrap_or_default().into();
                request.second = r["second"].as_str().unwrap_or_default().into();
                request.file = self.files.get(t.id).cloned();
                ensure!(
                    r["attached"] != true || request.file.is_some(),
                    "The attachment is no longer in memory. Open it again or detach it before running."
                );
                if !r["options"].is_null() {
                    let values: Vec<String> = serde_json::from_value(r["options"].clone())?;
                    ensure!(values.len() == t.fields.len(), "Refresh the tool options.");
                    for (value, field) in values.iter().zip(t.fields) {
                        match field {
                            Field::Choice(label, choices) => ensure!(
                                choices.contains(&value.as_str()),
                                "Choose a valid setting for {label}."
                            ),
                            Field::Flag(label, _) => ensure!(
                                matches!(value.as_str(), "true" | "false"),
                                "Invalid toggle: {label}."
                            ),
                            Field::Value(..) => {}
                        }
                    }
                    request.options = values;
                }
                self.start(t, Operation::Run(request, false), r)
            }
            "page" | "branch" | "copy" | "save" | "send" => {
                let out = self.results.get(t.id).context("Run the tool first.")?;
                match op {
                    "branch" => branch(out, r),
                    "page" => page(out, r["index"].as_u64().context("Invalid page.")?),
                    "copy" => {
                        ensure!(
                            out.binary.is_none() && !out.text.contains('\0'),
                            "Save this output as a file."
                        );
                        Ok(json!(out.text))
                    }
                    "save" => {
                        let path = local_path(&r["path"])?.to_owned();
                        self.start(
                            t,
                            Operation::Save(path, Arc::clone(out), r["png"] == true),
                            r,
                        )
                    }
                    _ => {
                        let target = tool(&r["target"])?;
                        let second = r["second"] == true;
                        ensure!(
                            !second || (target.pair.is_some() && out.binary.is_none()),
                            "Choose a second text input."
                        );
                        if let Some(data) = &out.binary {
                            ensure!(
                                target.input == Input::TextOrFile && data.len() <= FILE_LIMIT,
                                "Choose a tool that accepts files."
                            );
                            let name = format!("{}.{}", t.id, out.extension);
                            self.files.insert(
                                target.id,
                                FileInput {
                                    name: name.clone(),
                                    data: data.clone(),
                                },
                            );
                            Ok(json!({"file": name, "bytes": data.len()}))
                        } else {
                            let limit = if target.input == Input::Optional {
                                256
                            } else {
                                EDIT_LIMIT
                            };
                            ensure!(
                                target.input != Input::None
                                    && out.text.len() <= limit
                                    && !out.text.contains('\0'),
                                "The result does not fit that input."
                            );
                            if !second {
                                self.files.remove(target.id);
                            }
                            Ok(json!({"text": out.text}))
                        }
                    }
                }
            }
            _ => bail!("Unknown Dev Tools operation."),
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::fs;

    #[test]
    fn sort_compact_and_reject_duplicate_keys_without_losing_result() {
        let mut engine = Engine::default();
        let out = engine.handle(&json!({"op":"run", "id":"json", "text":"{\"z\":2,\"a\":1}", "options":["Compact","true"]})).unwrap();
        assert_eq!(out["page"]["text"], r#"{"a":1,"z":2}"#);
        for r in [
            json!({"op":"run", "id":"json", "text":"{\"z\":2,\"z\":1}"}),
            json!({"op":"run", "id":"json", "text":"{}", "options":["Compact"]}),
            json!({"op":"run", "id":"json", "text":"{}", "options":["bad","true"]}),
        ] {
            assert!(engine.handle(&r).is_err());
        }
        assert_eq!(
            engine.handle(&json!({"op":"copy", "id":"json"})).unwrap(),
            out["page"]["text"]
        );
    }

    #[test]
    fn binary_handoff_stays_in_memory_and_cannot_be_copied_as_text() {
        let mut engine = Engine::default();
        engine.handle(&json!({"op":"run", "id":"base64-file", "text":"AP8=", "options":["Decode","Standard","true"]})).unwrap();
        assert!(
            engine
                .handle(&json!({"op":"copy", "id":"base64-file"}))
                .is_err()
        );
        assert!(
            engine
                .handle(&json!({"op":"send", "id":"base64-file", "target":"json"}))
                .is_err()
        );
        engine
            .handle(&json!({"op":"send", "id":"base64-file", "target":"hex-view"}))
            .unwrap();
        let out = engine
            .handle(&json!({"op":"run", "id":"hex-view"}))
            .unwrap();
        assert!(
            out["page"]["text"]
                .as_str()
                .unwrap()
                .to_lowercase()
                .contains("00 ff")
        );
    }

    #[test]
    fn unicode_result_pages_reassemble_without_loss() {
        let mut engine = Engine::default();
        let input = format!("{}雪", "x".repeat(PAGE_BYTES - 2));
        let out = engine
            .handle(&json!({"op":"run", "id":"string", "text":input}))
            .unwrap();
        let next = engine
            .handle(&json!({"op":"page", "id":"string", "index":1}))
            .unwrap();
        let text =
            out["page"]["text"].as_str().unwrap().to_owned() + next["text"].as_str().unwrap();
        assert_eq!(text, format!("\"{input}\""));
    }

    #[test]
    fn export_is_create_only_and_rejects_nonlocal_paths() {
        assert!(local_path(&json!(r"\\invalid\share\notes")).is_err());
        assert!(local_path(&json!(r"C:\notes.txt:stream")).is_err());
        let path = Path::new("src").join(format!("export-{}.bin", uuid::Uuid::new_v4()));
        assert!(jobs::save_new(&path, b"cancelled", &AtomicBool::new(true)).is_err());
        assert!(!path.exists());
        let flag = AtomicBool::new(false);
        jobs::save_new(&path, b"first", &flag).unwrap();
        assert!(jobs::save_new(&path, b"replace", &flag).is_err());
        assert_eq!(fs::read(&path).unwrap(), b"first");
        fs::remove_file(path).unwrap();
    }

    #[test]
    fn cancelling_pending_work_keeps_the_previous_result_and_rejects_late_requests() {
        let mut e = Engine::default();
        e.handle(&json!({"op":"run","id":"string","text":"before"}))
            .unwrap();
        let token = e
            .handle(&json!({"op":"run","id":"string","text":"replace","background":true}))
            .unwrap();
        assert!(e.handle(&json!({"op":"clearAll"})).is_err());
        let cancel = json!({"op":"cancel","job":token["job"]});
        e.handle(&cancel).unwrap();
        let completed = e.job.take().unwrap();
        assert_eq!(e.finish(completed).unwrap()["cancelled"], true);
        assert_eq!(
            e.handle(&json!({"op":"copy","id":"string"})).unwrap(),
            "\"before\""
        );
        e.handle(&json!({"op":"run","id":"string","text":"second","background":true}))
            .unwrap();
        assert!(e.handle(&cancel).is_err());
        let completed = e.job.take().unwrap();
        let page = e.finish(completed).unwrap();
        assert_eq!(page["page"]["text"], "\"second\"");
    }

    #[test]
    fn scalar_and_empty_json_roots_have_standalone_tree_labels() {
        let mut engine = Engine::default();
        for (text, expected) in [
            (r#""a\nb""#, r#""a\nb""#),
            ("null", "null"),
            ("[]", "[ 0 ]"),
        ] {
            let output = engine
                .handle(&json!({"op":"run","id":"json","text":text}))
                .unwrap();
            let root = &output["preview"]["root"];
            assert_eq!(root["expand"], false);
            assert!(root["label"].as_str().unwrap().contains(expected));
        }
    }

    #[test]
    fn tree_reads_only_the_requested_children_and_supports_long_unicode_keys() {
        let mut e = Engine::default();
        let mut values = vec![json!(false); 211];
        values[210] = json!({"snow":"雪".repeat(80)});
        let text = json!({("雪".repeat(90)):values}).to_string();
        e.handle(&json!({"op":"run","id":"json","text":text}))
            .unwrap();
        let root = e
            .handle(&json!({"op":"branch","id":"json","path":[]}))
            .unwrap();
        assert_eq!(root["rows"][0]["expand"], true);
        let last = e
            .handle(&json!({"op":"branch","id":"json","path":[0],"offset":200}))
            .unwrap();
        assert_eq!(last["rows"].as_array().unwrap().len(), 11);
        let leaf = e
            .handle(&json!({"op":"branch","id":"json","path":[0,210]}))
            .unwrap();
        assert!(leaf["rows"][0]["label"].as_str().unwrap().contains('…'));
        assert!(
            e.handle(&json!({"op":"branch","id":"json","path":[0,211]}))
                .is_err()
        );
    }

    #[test]
    fn file_read_preserves_line_endings_and_pair_handoff_is_explicit() {
        let path = Path::new(env!("CARGO_MANIFEST_DIR"))
            .join("src")
            .join(format!("rows-{}.txt", uuid::Uuid::new_v4()));
        fs::write(&path, "\u{feff}first\r\nnext\nlast\r").unwrap();
        let mut e = Engine::default();
        let read = e
            .handle(&json!({"op":"open","id":"string","paths":[path]}))
            .unwrap();
        fs::remove_file(path).unwrap();
        assert_eq!(read["text"], "first\r\nnext\nlast\r");
        assert_eq!(read["bom"], true);
        e.handle(&json!({"op":"run","id":"string","text":read["text"]}))
            .unwrap();
        assert!(
            e.handle(&json!({"op":"send","id":"string","target":"json","second":true}))
                .is_err()
        );
        let received = e
            .handle(&json!({"op":"send","id":"string","target":"json-diff","second":true}))
            .unwrap();
        assert_eq!(received["text"], "\"first\\r\\nnext\\nlast\\r\"");
    }

    #[test]
    fn rejected_attachment_handoffs_leave_the_previous_bytes_in_place() {
        let path = Path::new(env!("CARGO_MANIFEST_DIR"))
            .join("src")
            .join(format!("binary-{}.bin", uuid::Uuid::new_v4()));
        fs::write(&path, [0, 255]).unwrap();
        let mut e = Engine::default();
        e.handle(&json!({"op":"open","id":"hex-view","paths":[path]}))
            .unwrap();
        for paths in [
            json!([]),
            json!([path, path]),
            json!([path.parent()]),
            json!([r"F:\NUL.txt"]),
        ] {
            assert!(
                e.handle(&json!({"op":"open","id":"hex-view","paths":paths}))
                    .is_err()
            );
        }
        assert!(
            e.handle(&json!({"op":"open","id":"string","paths":[path]}))
                .is_err()
        );
        fs::remove_file(path).unwrap();
        assert_eq!(e.files["hex-view"].data.as_ref(), &[0, 255]);
    }

    #[test]
    fn cancelled_sample_preserves_previous_attachment_and_result_until_success() {
        let mut e = Engine::default();
        let run = json!({"op":"run","id":"hex-view","attached":true});
        assert!(e.handle(&run).is_err());
        e.files.insert(
            "hex-view",
            FileInput {
                name: "note.bin".into(),
                data: Arc::from([0, 255]),
            },
        );
        let old = e.handle(&run).unwrap();
        e.handle(&json!({"op":"sample","id":"hex-view"})).unwrap();
        let token = e
            .handle(&json!({"op":"run","id":"hex-view","sample":true,"background":true}))
            .unwrap();
        e.handle(&json!({"op":"cancel","job":token["job"]}))
            .unwrap();
        let job = e.job.take().unwrap();
        assert_eq!(e.finish(job).unwrap()["cancelled"], true);
        assert_eq!(
            e.handle(&json!({"op":"copy","id":"hex-view"})).unwrap(),
            old["page"]["text"]
        );
        assert_eq!(e.files["hex-view"].data.as_ref(), &[0, 255]);
        e.handle(&json!({"op":"run","id":"hex-view","sample":true}))
            .unwrap();
        assert!(!e.files.contains_key("hex-view"));
    }
}
