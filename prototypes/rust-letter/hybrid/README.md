# Letter with Slint and QtGui

This separate Rust prototype keeps Slint in charge of the window and uses Qt to render the message body. It shares the existing offline [mailbox](../core/src/lib.rs), [fixtures](../core/mail), fonts and graphics with the two reference builds. It does not access real mail or change the installed Letter.

- [Open the hybrid app](../../../artifacts/rust-hybrid/Hybrid/Letter-Hybrid.exe)
- [Open the standalone visual report](../../../artifacts/rust-hybrid/index.html)
- [Inspect the raw runs](../../../artifacts/rust-hybrid/data/runs.csv)

## Results on this PC

These are median results on Windows 11 x64 with an Intel Core i9-14900K, a 1440 × 900 window, 100% scale and software rendering. All rows describe the packaged executables. Both middle rows use the same hybrid executable.

| App | First complete email | Private RAM at launch | Private RAM after 10 switches | Total working set after 10 switches | Private RAM after 500 switches |
| --- | ---: | ---: | ---: | ---: | ---: |
| Slint | 57.23 ms | 12.67 MiB | 14.89 MiB | 44.96 MiB | 15.36 MiB |
| Hybrid | 66.39 ms | 12.69 MiB | 22.15 MiB | 59.13 MiB | 23.74 MiB |
| Hybrid with Windows font discovery | 165.1 ms | 16.00 MiB | 37.07 MiB | 108.71 MiB | 38.27 MiB |
| Qt Quick | 331.45 ms | 24.01 MiB | 46.27 MiB | 127.86 MiB | 46.71 MiB |

For the 20-launch study the default hybrid retained 97% of the startup advantage, 77% of the private RAM savings and 83% of the total working set savings of Slint over Qt Quick after reading. The final column comes from an independent longer run. Each process opened the same five messages 100 times.

In a separate 500-paragraph test the hybrid used 17.19 MiB of private RAM and opened the message in 15.15 ms. Painting the whole email at once in the hybrid used 57.36 MiB and took 43.76 ms. The Slint reference used 19.50 MiB and the Qt Quick reference used 112.34 MiB. This trial starts on the newsletter, then opens a numbered English message. The multilingual message and its fallback fonts are outside this trial.

## Try the reader

Open **Harbor Rail** to see a styled HTML ticket, **Field Notes** to try a local poster link, **Stride Weekly** to see a seven-column table and **Elena Brooks** for Cyrillic, Arabic and a color emoji. Use J and K to navigate, C to toggle one line per message, and the moon button for dark mode. Search, draft, archive, trash, restore and star actions operate in memory. The sample data resets on exit.

A normal launch uses Qt’s offscreen plugin with the three packaged font faces. The reader loads Segoe UI and Segoe UI Emoji from Windows when additional glyphs are needed. This covers the fixtures, with narrower fallback coverage than a system font search. For a broader Windows font set, launch the same binary with `--system-fonts`. This changes Qt's platform plugin and font discovery together. The hybrid has one visible Slint window in either configuration.

Other switches include `--case=ticket`, `--case=plain`, `--case=weekly`, `--case=language`, `--dark`, `--compact`, `--focus` and `--size=940x760`.

## Architecture and boundaries

1. The [Slint view](ui/letter.slint) mirrors the reference shell. All mailbox state and actions go through the same Rust controller.
2. The [Rust adapter](src/main.rs) runs Slint’s window loop, owns the Qt application on the main thread and queues document requests. A change of message, reader width, scale or theme invalidates the old request. The worker checks the generation before layout. The UI checks again before presenting pixels.
3. The [renderer](src/document.rs) applies the same heading and image sizing as the Qt Quick reference. A small [C++ bridge](src/document.cpp) creates a QTextDocument on the worker and paints it into an RGBA buffer owned by Slint. No Qt Quick, WebView, helper service, second process or network fetch is used.
4. The document and painter stay on the worker. Only completed pixels and the local poster hit box are transferred back. Layout is repeated when another message is opened. Short messages fit in a single image. Long messages reuse one laid-out document on the worker. The worker draws the visible rows and a few extra rows on either side into a strip. The prior strip remains visible until the new one arrives. Source text is shared across scroll requests. A cap of 16,777,216 pixels guards each display buffer.
5. The unit tests exercise strip bounds across many scroll positions. For a 120-paragraph document they compare every returned pixel with a full-page image at 100%, 125%, 150% and 200% scale, including the last partial strip and reversal.

This is a local evaluation build. Input is limited to trusted sample XHTML and escaped draft text. Image loading only accepts the fixture basenames. It is **not ready for arbitrary incoming mail**. A raster body does not automatically expose text selection, copying, accessible text or general link navigation. A production version would need those features, robust sanitization, a resource policy, bounds on parsing and decoding, broader font fallback and testing with long, complex layouts. The strip limit bounds displayed pixels. Qt still lays out the full document. No VPN, account, server, Linux or real-world email compatibility testing is implied.

## Rebuild and test

Use Rust 1.101.0 with the x64 MSVC toolchain, Windows SDK, Qt 6.12.1 MSVC x64 and the matching qmake and windeployqt tools. The helper recognizes the project-local Rust and Qt developer files in `.tools/rust-letter`. Otherwise put the tools on PATH and set QMAKE. Use Windows 11 x64 with the Microsoft Visual C++ runtime. The benchmarks use Python 3.14, Pillow for image checks, and the original [Windows harness](../bench/windows_gui.py). The optional report UI check uses the repository’s Playwright dependency and a locally installed Chrome channel.

Run from this directory. The timing script expects the two original reference folders and their hashes in `artifacts/rust-comparison`. Keep those builds fixed for a like-for-like comparison. Build the references and run the original study first if working from a fresh checkout.

```powershell
.\build-windows.ps1
python.exe bench\compare.py --runs 20
python.exe bench\cycles.py
python.exe bench\lengths.py
python.exe bench\verify.py
python.exe bench\report.py
node.exe bench\check-report.mjs
```

## How to interpret the study

A balanced four-way schedule rotates three applications and a second configuration of the hybrid. Each configuration receives an untimed warm-up followed by 20 fresh process launches. The UI and image data are identical across the runs. The harness uses a private Windows desktop, 1440 × 900 client pixels, 100% scale and software rendering. It times one process at a time and avoids development tool paths.

The startup counter starts immediately before CreateProcessW. The hybrid records the first Slint frame and, separately, the first completed frame containing the matching Qt result. The main metric uses the latter. Monitor scanout and network time are outside the measurement. Message selection time starts when posting a click. The test opens the same five messages twice and checks each resulting message ID. Memory is sampled between 1.0 and 1.6 seconds after startup and between 0.6 and 1.2 seconds after reading. Each run contributes the median of five readings at each point.

Private working set is the physical RAM unique to the process. Total working set also includes shared pages. The values overlap. All size figures are in MiB. The retained fraction for any lower-is-better metric equals (Qt − hybrid) / (Qt − Slint). Reported medians are over all 20 rounds. P90 uses nearest rank. Bootstrap intervals resample complete rounds together 4,000 times. They show run variability on this machine only.

A [second study](../../../artifacts/rust-hybrid/data/cycles.csv) checks whether repeatedly drawing messages increases memory use. Each of four balanced rounds opens each configuration in a new process. Each process opens the same five messages 100 times each, always waiting for the matching frame. The harness samples memory five times, 50 ms apart, starting 300 ms after selection 10, 50, 100, 250 and 500. These checkpoints always end on the newsletter. The table uses the median per checkpoint across the four sessions for each configuration. These are 8,000 additional selections, independent of the startup study. They measure reuse of five sample messages. They do not predict memory use for a large mailbox.

A [controlled length experiment](../../../artifacts/rust-hybrid/data/lengths.csv) measures the cost of drawing a 10-, 50-, 200- or 500-paragraph message. Its [script](bench/lengths.py) copies the source tree into a temporary directory and compiles three test programs. It adds a generator to the shared Rust sample store, a paragraph count to the frame log and a test switch for forcing a single full-document image. The two hybrid columns use the same test binary and offscreen fonts. Only the strip size differs. The original source and shipped binaries have no such switch. The test hashes are recorded in [lengths.json](../../../artifacts/rust-hybrid/data/lengths.json).

Each of the four rounds rotates both message length and program order. A fresh process starts on the same newsletter. The harness opens the generated message, verifies the selected message and paragraph count, then returns to the newsletter. At each stage it samples memory five times, 50 ms apart, starting 250 ms after the completed frame. The reported change is the median of the paired differences within each process. These 64 launches are separate from the timing study. The test uses simple numbered paragraphs and exercises message length independently of network and image size.

The test builds also scroll a 500-paragraph message on a private Windows desktop. The program checks matching scrollbar positions, confirms an identical early scroll and measures whether the text remains visible at the bottom and after reversing direction. The [scroll checks](../../../artifacts/rust-hybrid/data/scroll.json) and the full-size [hybrid](../../../artifacts/rust-hybrid/screens/long-hybrid.png) and [whole-page control](../../../artifacts/rust-hybrid/screens/long-whole.png) captures are included. In the tested software renderer the control's reading area went blank far down the page. The visible-area version showed paragraph 500. This observation is specific to the tested build.

The verification script simulates 100%, 125%, 150% and 200% scale using Slint’s runtime override. It measures the navigation edge and the bounds of the ticket in logical pixels in each render. This checks layout and rasterization independently of physical monitor switching. The build script clears the scale override during compilation because Slint can make it a compile-time constant. Both original references are kept exactly as delivered and benchmarked at 100%.

The verification script checks the Slint shell against reference pixels, the Qt-style ticket header, poster, ring alignment, multilingual emoji and compact rows. It posts 34 rapid message selections to each hybrid mode, then compares the final body with the directly opened ticket. Screenshots and interactions are tested separately from timed runs.

The Rust worker owns a QEventLoop object to make a dispatcher available for timers during the layout of long documents. The worker asks for the document size synchronously. Slint continues to run the main event loop. See the [Qt 6.12.1 event loop implementation](https://github.com/qt/qtbase/blob/v6.12.1/src/corelib/kernel/qeventloop.cpp#L65-L75).

Qt documents [painting on a worker thread](https://doc.qt.io/qt-6/threads-modules.html) and [its HTML subset](https://doc.qt.io/qt-6/richtext-html-subset.html). Microsoft documents the [working set counters](https://learn.microsoft.com/en-us/windows/win32/api/psapi/ns-psapi-process_memory_counters_ex2).
