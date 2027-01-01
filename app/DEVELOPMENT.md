# Maintaining Letter

The Windows desktop client lives in this directory. See [setup on another PC](../WINDOWS.md) for prerequisites and the first build. Use the [user guide](README.md) for controls, keyboard shortcuts, privacy settings and behavior in each pane.

## Application structure

| Feature | Where to find it in Letter | Implementation |
| --- | --- | --- |
| Microsoft accounts and reconnect | Settings → Accounts, account switcher | `mail/Accounts.cs` and `mail/Engine.cs` use the Windows-protected MSAL profile. `mail/Workspace.cs` manages preferences and local drafts. |
| Folder hierarchy and Favorites | Account groups, Custom Folders, star by folder title, Favorites manager | `src/client/workspace.rs` keeps local names, ordering and expansion by account and folder ID. |
| Folder sync and request limits | Automatic checks and Refresh | `mail/FolderChanges.cs` holds one complete folder index and Graph delta link per signed-in session. `mail/GraphTraffic.cs` shares four request slots and a retry deadline per account. It retries read-only batches by failed lookup ID. |
| Search and filters | Magnifying glass, filter menu, Load more | `mail/Search.cs`, `mail/Pages.cs` and `src/client/search.rs` keep queries, paging and source folders scoped to one account. |
| Device sync | Settings → Device sync | `mail/DeviceSync.cs` validates an allowlist, merges individual settings and pins and verifies the mailbox property after writing. `src/client/sync.rs` schedules opt-in sync and avoids replacing newer edits. |
| Large attachments | Compose → Send → Cancel upload | `mail/LocalAttachments.cs` protects file chunks in the draft shelf. `mail/Upload.cs` implements the send-only temporary message, bounded transfers and cleanup. |
| Archive, delete, move, read, flag and undo | List, reader toolbar and More | `src/client/changes.rs` applies single-row gestures immediately, submits writes in order per account and matches replies by sequence and original scope. It reconciles uncertain results and refreshes shifted page offsets before loading older rows. |
| Reader toolbar | Message → … → Customize toolbar or Settings → Appearance | `ui/toolbar.slint` defines the controls. `src/client/toolbar.rs` partitions actions by applicability, available space and the local `readerToolbar` preference. An empty array leaves the permanent Reply, Forward and More controls. `ReaderGeometry` in `ui/letter.slint` exposes the current frame and footer positions for tests and menus. |
| Layout and appearance | Settings → Appearance, compact button, divider, expand | `ui/letter.slint` implements the two densities, pane breakpoints, keyboard navigation, resizing and full-page reader. `Metrics` in `ui/common.slint` aligns the column headers, fields and icon buttons. Keep buttons on the 34 px square target with an 18 px icon. |
| Formatted, original and simplified mail | Reader → …, message details, earlier messages, Open in Outlook | `mail/MailDocument.cs` and `mail/Presentation.cs` reduce markup to constrained drawing data. `src/flow.hpp` and `src/render.rs` lay out and draw it on a worker, including overflow tables. |
| Junk reporting | Octagon beside Delete → Report junk or Not junk | `mail/Junk.cs` checks the source folder and submits feedback once. An unclear reply triggers checks by immutable ID. If an accepted report leaves the message in its source folder, Letter requests one move scoped to that folder. An uncertain result refreshes the list and counts automatically. Undo sends the opposite feedback. |
| Pictures | Reader → Picture menu, Message privacy, Settings → Images | `mail/ImageScreen.cs` filters suspected trackers. `mail/PrivateImages.cs` checks the hash-pinned worker and ExpressVPN session. `mail/ImagePermissions.cs` chooses the route. `mail/DirectImages.cs` uses `mail/DirectInterface.cs` only for an explicit current-view or saved sender permission. |
| Message safety | Sender shield, link previews and attachment rows | `mail/MailSafety.cs` checks sender and destination details locally. `mail/AttachmentSafety.cs` stages incoming files, applies Windows Attachment Manager checks on an STA thread and retains the zone mark. |
| Compose, reply, reply all, forward, Send & archive | Compose, reader header, inline reply and expanded editor | `src/client/compose.rs` and the mail engine handle account-specific drafts, sender switching, Cc/Bcc, uploads, confirmation and send outcomes. |
| Formatting and appearance | Composer toolbar, quick reply and Settings → Appearance | `src/editor.cpp` uses QtGui to edit native text and structured format runs. `mail/ComposeHtml.cs` generates escaped HTML for Graph sends. `ui/palettes.slint` defines the original and ten optional palettes in two modes. |
| Signatures and drafts | Settings → Signatures, signature picker, Drafts → Local drafts | The draft shelf stores separate new, reply, reply-all and forward records under Windows user protection, including attached file copies. |
| Tray and shortcuts | Windows tray, Settings → Shortcuts | `src/host.cpp` owns the tray subclass. `src/client/actions.rs` routes native and keyboard actions and prevents repeat sends while busy. |
| Offline samples | Work and Personal appear with no connected accounts | `mail/Samples.cs` has a local mailbox implementation and no Graph transport. |
| Updates | Settings → Updates and release notices | `mail/Updates.cs` verifies announcements and packages. `mail/UpdateInstaller.cs` stages a verified directory and rolls back a failed early launch. |

### Runtime behavior

- The reader supports bounded HTML, text, tables, common CSS and raster formats. Some complex layouts, animations, fonts and blocked images can differ. Drag across rendered text to select it. **Select or copy text** still provides the full plain-text version, including unshortened link addresses. Use **Open in Outlook** for provider-specific content. The app never silently opens a browser to obtain pictures.
- Link destinations are reviewed before the system browser opens. The image helper remains at the path protected by the existing VPN rule. A changed helper needs a verified build-time hash update. The app uses .NET 10 x64 for the in-process mail library and needs the Windows runtime on the machine.
- File attachments stay with their encrypted local drafts. Update signatures cover the release metadata and ZIP digest. This verification is separate from Windows Authenticode.

## Build

Use PowerShell on Windows x64. Install the Rust MSVC toolchain and Windows SDK, Qt 6.12.1, .NET 10 x64 SDK and Python. The build script recognizes this checkout’s tools under `.tools`, or uses Cargo and dotnet on PATH and Qt’s qmake via `QMAKE`. Build the full repository so shared assets and `pictures` sources are available.

Run from `app`. Use a clean production directory and a separate fixture directory.

```powershell
.\build-windows.ps1 -Fixtures
dotnet run --project .\tests\Letter.Tests.csproj -c Release
$env:QT_PLUGIN_PATH = (& $env:QMAKE -query QT_INSTALL_PLUGINS).Trim()
cargo test --release --locked --offline --bin letter
$base = Resolve-Path ..\artifacts\windows
python -B .\tests\gui.py "$base\qa" "$base\wide" 1440 900 1
python -B .\tests\gui.py "$base\qa" "$base\features" 680 576 1 --features
python -B .\tests\gui.py "$base\qa" "$base\selection" 884 900 1 --selection
python -B .\tests\gui.py "$base\qa" "$base\multi" 1440 900 1 --multi
python -B .\tests\gui.py "$base\qa" "$base\toolbar" 1080 720 1.25 --toolbar
python -B .\tests\gui.py "$base\qa" "$base\pane" 884 900 1 --reading-pane
python -B .\tests\gui.py "$base\qa" "$base\activity" 1440 900 1 --activity
python -B .\tests\gui.py "$base\qa" "$base\scaled-activity" 1080 720 1.25 --activity
python -B .\tests\gui.py "$base\qa" "$base\compact-activity" 680 576 1 --activity
python -B .\tests\gui.py "$base\qa" "$base\composer" 884 900 1 --format
python -B .\tests\gui.py "$base\qa" "$base\wide-composer" 1928 900 1 --format
.\tests\restart.ps1
.\build-windows.ps1
```

After dependency restore, add `-Offline` to reuse the locked caches. The output folders default to `artifacts\windows\qa` and `artifacts\windows\app`. The normal production build omits the QA feature, screenshot driver, test assemblies, fake identities and fixture pictures. A release needs all production files beside the executable, including fonts, plugins, managed libraries and notices.

For everyday development, run these from `app` as needed.

```powershell
.\build-windows.ps1 -Fast -Offline
.\build-windows.ps1 -Fast -Offline -Fixtures
```

These write to `artifacts\windows\app-fast` and `artifacts\windows\qa-fast`. Run the builds in sequence because they share Cargo’s target directory. The first build warms the incremental cache. Rust changes reuse the generated `letter-ui` library, and layout edits reuse the native Qt objects. Both variants share the UI library. The two local Rust packages skip optimization in fast mode, so omit `-Fast` for release packages and runtime benchmarks.

For layout-only work, `.\build-windows.ps1 -Preview` enables Slint live reload and the fixture backend. Allow dependency restore on the first preview build. Leave `..\artifacts\windows\qa-preview\Letter.exe` running to see edits on save. For isolated checks, rerun the GUI test against the same preview executable after each edit.

```powershell
python -B .\tests\gui.py "$base\qa-preview" "$base\preview-pane" 680 576 1 --reading-pane
```

Preview depends on the source checkout and rejects the read-only mailbox probe. Rebuild after changing the public UI interface or native code. Use the compiled fixture build for final checks because the preview interprets the layout at runtime.

For real accounts, `.\build-windows.ps1 -Live` uses the same live UI bindings with the production mail host. It writes `artifacts\windows\app-live\Letter Live.exe`. Keep this build separate from the installed app and any release package. Both real-account apps share the profile lock. Only the production installation handles signed updates. See [Letter Live](../WINDOWS.md#letter-live-with-connected-accounts) for switching and rebuilding.

The managed and native layout tests run without desktop interaction, account access or remote pictures. The Rust test uses the Qt SDK's offscreen platform plugin and creates one Qt application on the test thread. Set `QT_PLUGIN_PATH` for the test process only when using a nonstandard Qt SDK location.

- `tests/LayoutChecks.cs` exercises the HTML-to-scene conversion, including visible fixed-size icons inside zero-sized wrappers and a CSS avatar that reuses an existing image slot. CSS alone cannot add a network destination. The tests also cover hidden or clipped elements and tracking pixels.
- `src/document/tests.rs` checks button and picture positions using the Qt painter and the same link rectangles used by the reader. It covers single and repeated photo rows, gutters, row spans and separator tables with percentage heights. Each fixture uses synthetic content.

### Verification

- `tests/ImageChecks.cs` checks VPN loss and partial results, direct refresh after a successful VPN load, one-time permission lifetime, exact sender and account boundaries, restart, cancellation, removal and the master switch. HTTP tests use an in-memory handler. The Windows socket test binds locally without sending a request. The UI fixtures exercise both routes without contacting real email image hosts.
- For direct HTTPS, Letter checks the adapter identity and hardware flag with [GetIfEntry2](https://learn.microsoft.com/en-us/windows/win32/api/netioapi/nf-netioapi-getifentry2) and [MIB_IF_ROW2](https://learn.microsoft.com/en-us/windows-hardware/drivers/network/mib-if-row2). It sets [IP_UNICAST_IF](https://learn.microsoft.com/en-us/windows/win32/winsock/ipproto-ip-socket-options) or [IPV6_UNICAST_IF](https://learn.microsoft.com/en-us/windows/win32/winsock/ipproto-ipv6-socket-options), binds the source address and checks the connection again before handing it to TLS.
- `tests/SafetyChecks.cs` exercises local sender and link warnings, pixel filtering and attachment names. A harmless text attachment runs through Windows Attachment Manager. Simulated rejection, removal and destination conflicts verify that the destination stays untouched on failure.

- `tests/UploadChecks.cs` simulates interrupted uploads, uncertain send results and cleanup. Pass `--attachment-limit` to the test executable for a full 150 MB local upload simulation. `tests/SyncChecks.cs` uses isolated accounts and two local profiles to test offline edits, removals and conflicts. The `--features` UI run starts with both accounts connected and tests scoped search, Ctrl+Z, upload cancellation and account-specific sync settings.
- `tests/Checks.cs` and `FakeGraph.cs` test the mail engine with simulated users and in-memory Graph writes. They cover cross-account isolation, pin hydration, paging, refresh anchors, draft recovery, attachment limits, send failures, picture routing and responsive CSS. Use the installed matching worker when checking the worker fingerprint.
- `tests/gui.py --selection` checks text selection in the reader, keyboard focus, copying through the Windows context menu, and clicking versus dragging a link. It captures copied message text inside the fixture app and compares hover snapshots before and after the tooltip delay. Use 884×900 at 1 or 1440×900 at 1.25 to keep the sample link in view.
- `tests/gui.py --multi` checks Ctrl and Shift clicks, keyboard ranges, group actions, cancellation, rejected moves, cross-folder undo, paging and account isolation. It compares row text pixels across Ctrl and Shift selection in both densities and checks that long subjects stay on one line and show their full text on hover. Use 1440×900 at 1 or 1080×720 at 1.25 for the narrow list.
- `tests/gui.py --toolbar` checks the picker in More and Settings, hidden and overflowing buttons, preference reload, resetting, quick reply retention and J/K navigation. Use 1080×720 at 1.25 to test the narrowest split pane.
- `tests/gui.py --reading-pane` runs the framed reader through every light and dark palette. It exercises large type, native middle-click scrolling in both directions, a synthetic attachment download below the subject, inline and full replies, forwarding, long headers, sender details and privacy. The fixture saves the test file in its output directory. Use 1080×720 at 1.25 to test a narrow split layout.
- `tests/gui.py --reader` exercises the sender bar, file disclosure above the body and its reset, the image menu, junk reports, corrections and the Sent Items guard.
- `tests/gui.py --activity` pauses a report, a message read and an image download independently. It checks that the reader clears immediately, shows the message while images are still pending, and handles messages without images. It also covers rapid navigation, queued flag edits, rejection recovery and switching accounts with a report in flight.
- `tests/TrafficChecks.cs` covers concurrent request limits, cancellation, throttled reads and batches, single-attempt writes, partial folder updates, interrupted and expired delta rounds, and the fallback for unsupported stores.
- `tests/gui.py` runs the QA build on a private Windows desktop. A Win32 click opens a synthetic message. `src/qa.rs` exercises the rest of the workflow through the controller and Slint input events. It captures only fixture mail. The window matrix uses logical sizes and scale factors of 680×576 at 1, 940×632 at 1, 1040×720 at 1.25, 1120×736 at 1.5, 1080×576 at 1, 1440×900 at 1 and 1680×1000 at 1. The tray check uses an isolated shell stub.
- `tests/read_ui.py` is an optional live smoke check. Set the process environment variable `LETTER_TEST_SUBJECT` to the exact subject of an already-read test message in the first page of your inbox. The check expects a message with remote images and at least two pages of mail. It allows read-only Graph requests, blocks external pictures and never takes screenshots. The separate `--read-video` diagnostic uses the same subject and requests remote images through the real helper. Neither check runs during the default fixture tests.
- `tests/UpdateChecks.cs` checks accepted and rejected packages and simulated launches. `tests/restart.ps1` exercises the actual two-process handshake against disposable dummy applications, an isolated profile and a throwaway signing key. It tests a healthy launch, a premature exit and restoration of the old files. It never launches a real mailbox or uses the production signing key.

### Preparing future releases

Letter follows the signed notice at `updates/Letter-Windows-x64.latest.json` on `master`. Publish one stable Windows release at `v<version>`. The portable ZIP and update payload must be byte-identical. Each contains one launcher, `Letter.exe`.

1. Increase the three-part version in the mail project, Cargo manifest, Cargo lockfile, notices and user guide. Test, commit and push the source on `master`.
2. On the signing PC, start in this directory with a clean checkout. Use a new output folder. `package-update.ps1` requires the Windows CNG signing key `Letter.Release.1` to match the public key in the staged build. It writes only local files. The notice signs the SHA-256 digest of the ZIP.

```powershell
$repo = (git rev-parse --show-toplevel)
$commit = (git rev-parse HEAD)
$out = Join-Path $repo "artifacts/letter-release-$commit"
$notes = Read-Host 'Release notes'
$env:CARGO_ENCODED_RUSTFLAGS = "--remap-path-prefix=$((Resolve-Path $repo).Path)=letter" + [char]31 + "--remap-path-prefix=$env:USERPROFILE=builder"
& .\build-windows.ps1 -OutputDirectory "$out/app"
& .\package-update.ps1 -Stage "$out/app" -OutputDirectory "$out/release" -Notes $notes -Portable
$version = [Reflection.AssemblyName]::GetAssemblyName("$out/app/mail/Letter.Mail.dll").Version.ToString(3)
```

3. Publish the versioned assets as the latest stable release. Check the download before updating the branch notice. Never replace the package under a published tag.

```powershell
if ((git branch --show-current) -ne 'master' -or (git status --porcelain) -or (git rev-parse origin/master) -ne $commit) { throw 'Use a clean, pushed master commit.' }
gh release create "v$version" --target $commit --latest --title "Letter $version for Windows" --notes $notes "$out/release/Letter-Windows-x64.update" "$out/release/Letter-Windows-x64.latest.json" "$out/release/Letter-Windows-x64.zip"
if ($LASTEXITCODE) { throw 'Publication failed. Keep the previous feed.' }
Invoke-WebRequest "https://github.com/CyanBalloon/Letter/releases/download/v$version/Letter-Windows-x64.update" -OutFile "$out/check.update" -ErrorAction Stop
if ((Get-FileHash "$out/check.update").Hash -ne (Get-FileHash "$out/release/Letter-Windows-x64.update").Hash) { throw 'Downloaded package differs.' }
[void](New-Item -ItemType Directory -Path "$repo/updates" -Force)
Copy-Item -LiteralPath "$out/release/Letter-Windows-x64.latest.json" -Destination "$repo/updates/Letter-Windows-x64.latest.json" -ErrorAction Stop
git -C $repo add -- updates/Letter-Windows-x64.latest.json
git -C $repo commit -m "Publish Letter $version update notice" -- updates/Letter-Windows-x64.latest.json
if ($LASTEXITCODE -eq 0) { git push origin HEAD:refs/heads/master }
```

4. Once the signed notice matches the published package, follow the [installer build guide](../setup/README.md) to prepare the image helper and build the offline installer. Upload the installer and checksum to the same tag.

```powershell
& "$repo/setup/Build.ps1" -Package "$out/release/Letter-Windows-x64.update" -OutputDirectory "$out/release"
gh release upload "v$version" "$out/release/LetterSetup.exe" "$out/release/LetterSetup.exe.sha256"
if ($LASTEXITCODE) { throw 'Installer upload failed.' }
```

The in-app updater validates the release identity, signature, version, digest, extraction limits and paths before staging. It waits for explicit restart and for the original process to exit. A short-lived copy of the managed library performs the swap. The previous directory stays beside the updated version for rollback. The profile is outside that directory.

Check that the public installer, checksum, portable ZIP, signed package and notice all match the local files. Confirm the new app reports the current version on `master`. Keep the `v0.3.12` release, its tag and its original downloads available for manual rollback. The `master` feed advertises the latest stable version.
