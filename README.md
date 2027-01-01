<p align="center"><img src="docs/images/banner.svg" width="100%" alt="Rusty Dev Tools: Format, convert and inspect developer data offline"></p>
<h1 align="center"><img src="docs/images/icon.svg" width="40" height="40" align="middle" alt=""> Rusty Dev Tools</h1>
<p align="center">
  <a href="https://github.com/rusty-win-tools/DevTools/actions/workflows/windows.yml"><img src="https://github.com/rusty-win-tools/DevTools/actions/workflows/windows.yml/badge.svg?branch=main" alt="Windows CI and release"></a>
  <a href="https://github.com/rusty-win-tools/DevTools/actions/workflows/security.yml"><img src="https://github.com/rusty-win-tools/DevTools/actions/workflows/security.yml/badge.svg?branch=main" alt="Repository security"></a>
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-MIT-blue" alt="MIT license"></a>
</p>
<p align="center"><a href="#windows-downloads">Install</a> &middot; <a href="#get-started">Get started</a> &middot; <a href="#keyboard-shortcuts">Shortcuts</a> &middot; <a href="#privacy-and-limits">Privacy</a> &middot; <a href="#build-from-source">Build</a> &middot; <a href="https://github.com/rusty-win-tools/DevTools/blob/main/docs/images/icon.ico?raw=true">Windows icon</a></p>

A native, offline workbench for Windows. Search 100 tools, keep a few favorites close, and switch between tasks without losing a draft. No sign-in, server, browser engine or background service is required.

## Windows downloads

Choose the download that matches **Settings > System > About > System type**. No GitHub account is required.

| Your PC | Installer | Portable |
| --- | --- | --- |
| Intel or AMD (x64) | [Install x64](https://github.com/rusty-win-tools/DevTools/releases/latest/download/DevTools-windows-x64.msi) | [x64 ZIP](https://github.com/rusty-win-tools/DevTools/releases/latest/download/DevTools-windows-x64.zip) |
| Windows on Arm (ARM64) | [Install ARM64](https://github.com/rusty-win-tools/DevTools/releases/latest/download/DevTools-windows-arm64.msi) | [ARM64 ZIP](https://github.com/rusty-win-tools/DevTools/releases/latest/download/DevTools-windows-arm64.zip) |

- **Installer:** Close the app before updating. Run the MSI, then open **Rusty Dev Tools** from Start. It installs for your account only. Uninstall in **Settings > Apps** without removing your data or portable copies.
- **Portable:** Extract the **entire ZIP** into a new folder and run `DevTools.exe`. Keep `rusty-devtools-engine.exe`, the runtime, resources and subfolders together.

Both formats contain the WinUI 3 app, its local Rust engine, .NET and the Windows App SDK.
`DevTools.exe` alone is not a portable copy. To check the download in PowerShell, run
`Get-FileHash .\DevTools-windows-x64.msi -Algorithm SHA256`, replacing the filename with your MSI or ZIP.
Compare the hash with the entry in [SHA256SUMS.txt](https://github.com/rusty-win-tools/DevTools/releases/latest/download/SHA256SUMS.txt) from the same release.

Use Windows 10 or 11 with an OpenGL-capable graphics driver.

## Get started

1. Search by name or task, such as `csv`, `time zone`, `diff` or `color`. Select a card, or press **Enter** on a search to open the first match. The star saves a favorite.
2. Choose **Sample** to load and run an example, or type, paste, open or drop one file. Dropping a file on the library or opening it from Hub lets you choose a tool before the file is read. For comparisons, fill both input tabs. Choose options and press **Run**. Reference tools can show all entries with a blank filter.
3. **Send…** passes text up to 128 KiB or supported file bytes directly to another tool without touching the clipboard. For example, send CSV-to-JSON output to JSON studio and switch to Tree. **Copy** sends the full text result to the Windows clipboard. **Save** writes a new file without overwriting anything. **Use as input** replaces the selected input after confirmation. A previous result stays marked until you rerun.
4. Return to the library to see **In use** workspaces. **Clear** resets one tool; the trash button in the library clears all workspaces. Closing discards session contents.

## Keyboard shortcuts

| Shortcut | Action |
| --- | --- |
| Ctrl+K | Search the whole library |
| Ctrl+F | Focus library search, or return to search from a tool |
| Esc | Back from a tool, clear a focused search or dismiss a dialog |
| Ctrl+D | Toggle the current tool’s favorite |
| Ctrl+Enter | Run, find or generate |
| Ctrl+O | Open a file in the selected input |
| Ctrl+Shift+C | Copy the full text result |
| Ctrl+S | Save a new result file |
| Ctrl+B | Toggle the sidebar; narrow windows use compact navigation |

## Inside the workbench

| Category | Tools |
| --- | --- |
| Data · 18 | JSON studio with tree, pretty print, sort and minify; JSON pointer, paths, diff, merge patch, JSON lines and TypeScript inference; JSON conversions with YAML, TOML, CSV and XML; YAML, TOML, XML and SQL formatting; CSV workshop, column selection and Markdown/HTML tables. |
| Text · 24 | Text statistics, word frequency, diff, grapheme-based edit distance, regex lab and reference, literal replacement, case, slug, NATO spelling, Unicode inspector and normalization, sorting, duplicates, filtering, list comparison, split/join, word wrap, indentation, line numbering and endings, random samples, lorem ipsum and emoji finder. |
| Codecs & files · 14 | Base64 text and binary files, UTF-16 transcoding, data URLs, SHA-256/SHA-512/CRC32 checksums, hex inspector, Base32, hex, binary, Unicode code points, JSON string escaping, URL components, HTML entities and ASCII reference. |
| Web & design · 17 | URL inspection and query strings, sanitized Markdown, HTML meta tags, HTTP status and MIME lookup, Git reference, SemVer checks, QR codes with SVG and PNG export, SVG placeholders, color formats, WCAG 2 contrast, palettes, gradients, shadows, fluid typography and CSS lengths. |
| Math & units · 14 | Expression calculator, bases, Roman numerals, percentages, number statistics, fractions, bit inspection, measurement units, temperature, data sizes, transfer ETA, aspect ratio, screen density and number sequences. |
| Time & IDs · 13 | Unix timestamps, time-zone conversion and directory, date differences and shifts, ISO weeks, durations, video timecode including drop-frame rates, iCalendar event export, cron schedules, UUID v4/v7 and ULID generation, ID inspection. |

## Privacy and limits

- Tools run locally. DevTools does not fetch URLs or remote assets, execute input, monitor the clipboard or send telemetry. Select local files, not cloud-synced or mapped network folders. Windows file pickers and clipboard history or sync follow your system settings. Avoid confidential input. Clearing a workspace does not erase the Windows clipboard, exported files or OS-level history.
- Workspaces and attached file bytes are held in memory, not saved between launches. `%LOCALAPPDATA%\Rusty\DevTools.WinUI` contains appearance preferences, favorite tool IDs and the single-instance lock. No input history is persisted by the app.
- Each text editor accepts up to **128 KiB** of UTF-8, each option **2 KiB**. Text imports remove a UTF-8 BOM and reject null bytes. Base64 files, UTF-16 files, data URLs, checksums and hex inspection accept **16 MiB** of raw file data. Detach a file to return to typed text. Binary results must be saved, not copied. Check the source before opening any exported data, especially CSV in spreadsheet software.
- Text results are bounded at **24 MiB** and paged in the viewer. Copy and Save use the full result. Large reports, nesting, tables and patterns have additional limits. One background operation runs at a time. Cancellation is cooperative; an individual library call can finish before cancellation takes effect.
- JSON rejects duplicate object keys and numbers that would lose precision in its 64-bit representation. YAML and TOML formatting rewrites values, not comments. YAML anchors, aliases and tags are unsupported. XML conversion is for simple, non-namespaced elements with `@attributes`, `#text` and adjacent repeated siblings. XML text and CSV cells become strings; missing and null JSON fields export as blank CSV cells. SQL formatting is not validation.
- Regex syntax follows the Rust `regex` crate, not JavaScript or PCRE. Character display depends on installed fonts. Calculations generally use floating-point arithmetic. Time zones use bundled IANA data; weekday calculations exclude weekends but not holidays. Cron uses five fields in UTC and searches about ten years ahead. Generated IDs are for records, not credentials.

## App updates

**App updates > Check for updates** compares this copy with the latest stable release on GitHub.
Turn on **Check automatically** for daily checks while the app is open and an in-app notice for each new version.
Checks are optional and off by default. They request only this app's public release address, never upload
your files or install anything. Check preferences and results are saved locally.

## Worksets and offline guide

Open **Worksets** from the sidebar or press **Ctrl+Alt+J**. Search page names,
saved worksets and the built-in guide. Press Enter to open the first matching page.
Choose **Build**, add pages in the order you use them, rearrange the steps and
save a named workset. Reopen it under **Saved** and choose a step to go there.
Press **Ctrl+Alt+J** again to pick up at the next step. A step changes the view;
it never automatically runs a command. Up to 24 worksets are stored locally in
`worksets.txt` alongside appearance settings.

To reuse inputs, drop them into the app first. **Attach last drop** adds up to
64 local paths to a draft. Saving records the paths in plain text, not the files
or unsaved changes. Review the list and use **Open inputs in this view** to send
it through the normal drop handler. Existing format and item limits still apply.
Removing a workset never removes source files.

From Hub or a shortcut, `DevTools.exe --handoff "C:\Example\input"` routes local
paths through the same import flow at startup. Use supported input types only.

## WinUI 3 and local builds

The Windows downloads use WinUI 3 and a local Rust engine. Settings and
Worksets live in `%LOCALAPPDATA%\Rusty\DevTools.WinUI`, separate from the classic app.

For a framework-dependent build, use the .NET 10 SDK, Windows App Runtime 2, stable Rust
for MSVC, Visual C++ tools and the Windows SDK:

```powershell
dotnet build .\winui\RustyDevTools.csproj -c Release -r win-x64 -p:Platform=x64
cargo test --locked --release --manifest-path .\winui\engine\Cargo.toml
```

Open `DevTools.exe` in the build output. Keep `rusty-devtools-engine.exe` and
the other output files beside it. Press **Ctrl+Alt+J** for Worksets and help.

For a self-contained build, run `.\release.ps1` from the repository root.
It checks the Rust engine, publishes the WinUI project and verifies the ZIP
under `dist`. The root Cargo project also contains the classic interface.
GitHub Actions builds x64 and ARM64, checks the installers against the ZIPs,
and publishes both formats and checksums only for the PR merge at the tip of `main`.

## Build from source

Use Windows with a current stable Rust MSVC toolchain, Visual Studio C++ Build Tools and the Windows SDK including the resource compiler. Install the corresponding Rust target and MSVC libraries for cross-compilation. Dependency resolution and first builds require access to crates.io unless dependencies are already cached.

```powershell
cargo test --locked
cargo clippy --locked --all-targets -- -D warnings
.\release.ps1
.\release.ps1 -Architecture arm64
```

The release script checks formatting, runs tests on the native architecture (or compiles them when cross-building), lints, builds the Rust engine with the static CRT and writes the portable archive to `dist`.

### Build the Windows installer

From the repository root in PowerShell 7.3 or later, with the .NET 10 SDK:

```powershell
.\release.ps1 -Architecture x64
.\installer\build.ps1 -Architecture x64
```

Use `arm64` in both commands for Windows on Arm. The installer script restores WiX 5.0.2
in a temporary folder and checks every installed file against the ZIP before writing
the MSI to `dist`.
