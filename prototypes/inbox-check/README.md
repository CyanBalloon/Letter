# Letter inbox comparison

This is a local capture harness for the Windows research prototype. The installed client, its package and the original hybrid sources stay unchanged. The interactive result lives in `artifacts/inbox-comparison/index.html`. That one file is self-contained and includes real email screenshots. Treat the whole output folder as private.

## What the captures measure

- The left side uses the released Letter assembly and its embedded web resources in an offscreen WebView2 control. A temporary bridge supplies just the selected messages. It ignores persistence commands and rejects unrecognized ones.
- The first hybrid pass uses the Slint window and the existing Qt rich text renderer with a test adapter for an in-memory message and its decoded pictures. The adapter drops hidden nodes and active links and maps font families to the prototype font.
- The revised hybrid uses the same Rust and Slint shell, wraps long subjects and uses Qt text layout and painting with a limited implementation of email tables. It uses Windows fonts. Its column allocation adapts to narrower panes. It is an experimental option in the staged build.
- Both hybrid runs receive the same sanitized, themed content from Letter. They get no browser line boxes, image coordinates or screenshots as layout input. The comparison does not establish the performance of a standalone sanitizer or support for arbitrary HTML.
- Full-window captures show the initial viewport. Body captures combine the original reader's scroll regions or export the actual Qt image layer. The report checks each visible body against its own window. The time and folder panes are test UI, with personal account data replaced.

## Privacy and scope

Mailbox discovery and retrieval are separate, explicit harness operations. The Graph handler accepts reads and read-only folder batches. Only already-read, selected messages are eligible for body capture. External pictures go to the installed Letter image helper over anonymous pipes. Its release bytes are checked against the embedded helper. The live operation requires the VPN, and the report rejects unexpected or empty interface samples. Interface sampling covers this connected run. There was no forced VPN disconnect.

All other passes reuse the same temporary encrypted cache. A failed image stays absent for both readers. The Qt adapter resolves only numbered in-memory pictures. The helper exposes successful image data without the HTTP error details. A missing image alone cannot identify the cause of a server refusal.

This run used four messages, including two copies with identical visible bodies. The temporary mailbox, recipient filters, signed URL digests, image cache and sanitized trees were cleared after verification. Local screenshots contain message text and imagery even though recipient details are masked. The captures and report are excluded from source control.

## Local filters

Set the exact subject in `LETTER_CHECK_SUBJECT` or supply a semicolon-separated list of sender search terms in `LETTER_CHECK_SENDERS` before running the inventory. The optional `LETTER_CHECK_POSTER_HOST` and `LETTER_CHECK_ICON_HOST` settings identify which image hosts the local comparison should label. Keep local filters and captured mail outside source control. The included report is a template for the original four-message layout. Its sample indexes and expected image counts need adjusting for other captures.

## Rebuild the local report

From the repository root, with the original capture files in place, run `node prototypes/inbox-check/report.mjs`. This step uses the installed Playwright package and Chrome in offline mode. It does not sign in or retrieve mail. The script assembles the interactive view, stills and verification log. Its checks are specific to the selected sample set.

The acquisition harness requires the matching Windows release build, the packaged image helper, .NET 10, the Letter desktop build cache, Python, the local Rust and Qt toolchains and the prototype assets. `stage.py` applies the test adapter only to a temporary copy. Running the report does not require this build or the encrypted message cache.
