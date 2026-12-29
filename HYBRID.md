# Letter Hybrid for Windows

The default branch, `master`, contains the active Windows x64 client. Start in [prototypes/rust-letter/live](prototypes/rust-letter/live). The Rust and Slint interface uses Qt for mail rendering and .NET for Microsoft sign-in, mail and protected local storage.

## Install and update

For a fresh install, download [Letter Hybrid 0.3.11 for Windows x64](https://github.com/CyanBalloon/Letter/releases/download/hybrid-v0.3.11/Letter-Hybrid-Windows-x64.zip). Install the .NET 10 x64 runtime in its standard location. Extract the entire ZIP into a separate writable folder and run `Letter-Hybrid.exe`. Keep the original Letter and the separate VPN image helper outside this folder.

Open **Settings → Updates**. Select **Download update** and then **Restart and update**. Your accounts, settings and drafts stay in your Windows profile. Letter checks the [signed release notice on `master`](https://github.com/CyanBalloon/Letter/blob/master/updates/Letter-Hybrid.latest.json).

**Switching from `hybrid`** · Version 0.3.11 is the final update on that branch. Once installed, it switches future checks to `master` automatically. If you are catching up from an older version, check again after restarting to see any newer releases.

**Upgrading from a build before 0.3.5** · Save [Letter-Hybrid.update](https://github.com/CyanBalloon/Letter/releases/download/hybrid-v0.3.11/Letter-Hybrid.update) next to `Letter-Hybrid.exe` once. Click **Check for updates** and then **Restart and update**. Older builds without a verification key need the full ZIP instead.

## What’s new in Letter Hybrid 0.3.11

- Letter checks `master` for signed updates and shows the branch in **Settings → Updates**.
- After a junk report, Letter refreshes the folder automatically if Outlook takes time to move the message.

## Highlights from 0.3.10

- **Compose and reply** with bold, italic, underline, strikethrough, lists and links. Drafts retain formatting, and outgoing messages preserve paragraph breaks and multiline signatures. Click **To** in a reply to add a recipient.
- **Find mail** by sender, subject, date range or attachments. Search across accounts keeps the results separate. Press **Ctrl+Z** to undo a recent move, archive or deletion.
- **Read and organize** with a compact header, collapsible attachments, selectable message text, button tooltips, junk reporting and an image menu.
- **Send larger attachments** with up to 150 MB in total, subject to mailbox limits. Drafts stay local while you write. For large files, pressing **Send** starts a temporary Outlook draft for the upload.
- **Personalize Letter** with ten new color themes in light, dark or Windows mode. Optional **Device sync** shares pins, favorites and selected preferences across PCs.

See the [Hybrid user guide](prototypes/rust-letter/live/README.md) and [Microsoft Entra setup instructions](ENTRA.md).

## Get the source

Open PowerShell 7 on the new PC and clone the entire branch. Hybrid links shared source files from the rest of the repository.

```powershell
git clone https://github.com/CyanBalloon/Letter.git Letter-Hybrid
Set-Location Letter-Hybrid
```

For an existing clean clone, run `git fetch origin`, `git switch master` and `git pull --ff-only`. Use `master` for new commits, pull requests and update notices. Keep `hybrid` at 0.3.11 for older installations.

## Build and run

Install the x64 MSVC C++ build tools with a Windows SDK, Rust for `x86_64-pc-windows-msvc`, the .NET 10 x64 SDK and Qt 6 for MSVC x64. The tested versions are Rust 1.101.0, .NET SDK 10.0.405 and Qt 6.12.1. The native host locates the x64 runtime under `%ProgramFiles%\dotnet`. Use the standard Windows .NET installer. Python 3 is only needed for the optional UI tests.

Run from the repository root. The script detects `C:\Qt\6.12.1\msvc2022_64\bin\qmake.exe` or `qmake.exe` on PATH. For a different Qt installation, set `$env:QMAKE` to that kit's full path to `qmake.exe` first.

```powershell
$live = '.\prototypes\rust-letter\live'
& "$live\build-windows.ps1"
& '.\artifacts\hybrid-parity\app\Letter-Hybrid.exe'
```

The first build restores locked Cargo and NuGet dependencies. Quit Hybrid with **Ctrl+Q** before rebuilding. Closing the window leaves it in the tray. After a successful restore, `-Offline` reuses the local caches. Building Hybrid requires no Node.js installation, signing key or running copy of Letter. Source builds include the public key used to verify Hybrid updates. See [publishing a signed build](prototypes/rust-letter/live/PARITY.md#preparing-future-releases) for maintainer instructions.

## Accounts and pictures

Sample mailboxes work offline. For real mail, open **Settings → Accounts**, add the account and sign in with Microsoft. If prompted, use your existing public application (client) ID from [the Microsoft registration](ENTRA.md). An existing Letter profile on that PC can be imported automatically. Mail syncs from Microsoft after sign-in. Git leaves sign-ins, local drafts, preferences, Windows-protected data and signing keys on the original PC. To copy selected preferences and pins between Hybrid installations, enable **Settings → Device sync** separately for each account on each PC.

External images use the VPN by default. Without the verified helper and a supported ExpressVPN connection, automatic loading pauses. Text and embedded images work independently.

- The shield beside the sender opens **Message privacy**. It shows suspected trackers blocked before any image request, image loading status and any items that need a closer look.
- In the toolbar’s picture menu, **Load images directly this time** requests pictures directly for the open email. Opening another email resets the choice, even for the same sender.
- **Always load images from this sender** remembers the exact address for this account. Click **Use VPN for this sender** to undo it. Messages with warnings pause automatic direct access. Existing 0.3.1 permissions stay listed as **VPN only** until explicitly enabled again.
- Both choices use a physical network adapter for direct downloads, which can reveal your IP address. If your VPN blocks direct traffic, Letter reports a failed download and keeps any pictures already displayed.
- Remove saved permissions or block all remote images under **Settings → Images**. These choices stay local to this PC. See the [Hybrid reader guide](prototypes/rust-letter/live/README.md) for details.

To build the optional VPN helper from the repository root, use the tested .NET SDK and run

```powershell
& '.\prototypes\rust-letter\live\build-windows.ps1' -WithImageWorker
```

The script compares the result with the SHA-256 pinned in [PrivateImages.cs](prototypes/rust-letter/live/mail/PrivateImages.cs). Only use a build that prints **Verified image worker**. If it differs, check the SDK version and leave external images paused. The helper is staged in `artifacts\hybrid-parity\image-worker`. The script leaves installations and VPN rules alone.

On a new PC, place the verified `Letter.Images.exe` at `C:\Letter\Letter.Images.exe` and configure ExpressVPN to route that executable through the VPN. If the matching helper is already installed, keep it. A failed VPN request never falls back to direct networking.

## Test with simulated mail

From the repository root, run

```powershell
$live = '.\prototypes\rust-letter\live'
& "$live\build-windows.ps1" -Fixtures
dotnet run --project "$live\tests\Hybrid.Tests.csproj" -c Release --no-restore
python -B "$live\tests\gui.py" .\artifacts\hybrid-parity\qa .\artifacts\hybrid-parity\wide 1440 900 1
```

These commands use in-memory mailboxes. The UI test runs on a separate Windows desktop and saves sample screenshots under `artifacts\hybrid-parity\wide`. The [development guide](prototypes/rust-letter/live/PARITY.md) covers additional layouts, optional live checks and installer tests.

## Where to edit

| Area | Source |
| --- | --- |
| Window, list and settings | [Slint components](prototypes/rust-letter/live/ui) |
| Mailbox actions, navigation and composition | [Rust client](prototypes/rust-letter/live/src/client) |
| Qt rendering and Windows integration | [Native code](prototypes/rust-letter/live/src) |
| Accounts, sync, message content and drafts | [Managed mail component](prototypes/rust-letter/live/mail) |
| VPN-only image helper | [Pictures](pictures) |
| Automated checks | [Tests](prototypes/rust-letter/live/tests) |
