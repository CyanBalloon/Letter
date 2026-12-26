# Letter in Rust

These are two interactive Windows mail client prototypes with one Rust mailbox. Each app starts with the same eight inbox messages and three sample messages in other mailboxes. No account access, network fetches, persistence or changes to the installed Letter are part of the prototypes.

## Try them

Open either executable in the [local comparison folder](../../artifacts/rust-comparison) and leave its companion files in place.

- [Letter with Slint](../../artifacts/rust-comparison/Slint/Letter-Slint.exe)
- [Letter with Qt Quick](../../artifacts/rust-comparison/Qt/Letter-Qt.exe)
- [Interactive comparison and captured windows](../../artifacts/rust-comparison/index.html)

Try **Field Notes** for a poster and a link, **Maya Chen** for a personal note, **Stride Weekly** for a seven-column table, **Harbor Rail** for inline HTML styles and **Elena Brooks** for right-to-left text, accented Latin, Cyrillic and an emoji. The poster link opens a larger local image. The apps do not play a video.

The list button next to Inbox switches between previews and one row per message. The adjacent filter shows unread mail. The moon button at the bottom changes theme. The toolbar can archive, move to Trash, mark unread, star, hide the list and move between messages. In Archive or Trash, the inbox icon restores the message. Compose and Reply save an in-memory draft. Closing the prototype resets everything.

| Keys | Command |
| --- | --- |
| J / K | Next or previous email |
| S | Toggle star |
| C | Toggle one-line mode |
| Ctrl+F | Search this folder |
| Ctrl+N | Compose a sample draft |
| Esc | Leave a preview or dismiss the editor |

Both executables accept `--case=film`, `--case=plain`, `--case=weekly`, `--case=ticket` and `--case=language`. Other options include `--dark`, `--compact`, `--focus` and `--size=940x760`. The default is a 1440 × 900 light window.

## Implementation

- [Shared model](core/src/lib.rs) owns the sample mailbox, filtering, local actions, escaped draft text and benchmark marks. [The fixtures](core/mail) are bundled XHTML with local assets. They never come from a real inbox.
- [Slint](slint-ui/ui/letter.slint) uses a Rust adapter, winit and the Slint software renderer. Rust maps recognized blocks to a native composition. Image rows have explicit cells. Text tables keep their row order and discard CSS. The fixture parser expects well-formed trusted input.
- [Qt Quick](qt-ui/Main.qml) uses CXX-Qt. Rust drives a QML view. A small [Qt paint adapter](qt-ui/src/maildocument.h) handles the native QTextDocument and limits image requests to bundled fixture names. Qt draws the HTML table, spans and inline styles. The reader normalizes heading sizing and provides local layout styles. No web engine runs in either app.
- Fonts derive from Letter's Inter and Newsreader packages. The Lucide icons and font licenses are in [assets](assets). The application icon is from Letter. Both render the same local JPEG, seven activity images and text. The desktop builds live outside the production source and install path.

These are local evaluation builds. The simple fixture handling is **not safe for arbitrary incoming mail**. A production client would need a separate content boundary, sanitization, resource policies, account integration, accessibility testing and a much larger rendering test set. The experiment makes no claim about VPN enforcement, network privacy, production resource use or Linux behavior. See [Qt's supported HTML subset](https://doc.qt.io/qt-6/richtext-html-subset.html).

## Reproduce on Windows

Use the x64 MSVC toolchain, Windows SDK, Rust 1.101.0 and Qt 6.12.1 with qtbase, qtdeclarative and qtsvg. The local build helper recognizes repository-local tools in `.tools/rust-letter`. Otherwise put Cargo, qmake and windeployqt on PATH and set QMAKE to the matching Qt installation. Use a Windows host with the Visual C++ runtime. Run these commands from the prototype directory.

```powershell
.\build-windows.ps1
$dest = (Resolve-Path ..\..\artifacts\rust-comparison).Path
python.exe bench\smoke.py "$dest\Slint\Letter-Slint.exe" "$dest\Qt\Letter-Qt.exe"
python.exe bench\measure.py --runs 20 --other 6
python.exe bench\capture.py
node.exe bench\report.mjs
```

The benchmark uses Python 3.14 with Win32 calls via ctypes on Windows 11. Pillow is used for pixel checks in the capture step. Report generation uses the repository's Playwright dependency and an installed Chrome channel for a separate, offline browser reference and layout tests. No browser takes part in the performance measurements. Use the default display scale of 100% for the Windows benchmarks. Avoid concurrent builds during measurements. The scripts use an unshown Windows desktop and only interact with processes they launch.

## Method

Each executable gets one untimed warm-up. Each measured run uses a fresh process. Order alternates between Slint and Qt. A high-resolution clock starts before CreateProcessW. Qt queues the timing mark after frameSwapped. Slint queues it after winit handles the redraw. This estimates launch to first painted content, excluding physical screen scanout. The clock is recorded before the diagnostic file is written. Captures run separately.

Each newsletter trial opens the plain message, activity report, ticket, multilingual note and newsletter in that order twice. A Win32 mouse down and up targets each real list row. The report measures from the posted click to the queued post-paint callback and checks the selected message ID. The newsletter is a return visit on both passes.

The script samples Windows [working set counters](https://learn.microsoft.com/en-us/windows/win32/api/psapi/ns-psapi-process_memory_counters_ex2) five times, 150 ms apart, starting one second after the first frame. It repeats the sampling 600 ms after the last navigation. Each run contributes one median per counter. Private working set is the per-process resident memory estimate. Total working set includes shared pages. Private commit is reported separately. Values use MiB. P90 uses nearest rank.

The report includes [raw trials](../../artifacts/rust-comparison/data/runs.csv), [summary metrics and binary hashes](../../artifacts/rust-comparison/data/summary.json) and [screenshot checks](../../artifacts/rust-comparison/data/screens.json). Rebuilding after source changes creates new binaries and requires rerunning the measurements.
