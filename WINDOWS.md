# Letter for Windows

Letter is a native Windows x64 mail client. The [user guide](app/README.md) covers the interface, shortcuts and privacy settings.

## Install and update

Download [LetterSetup.exe for Windows x64](https://github.com/CyanBalloon/Letter/releases/latest/download/LetterSetup.exe). Choose a folder, select the optional desktop shortcut and VPN image helper, then click **Install**. Setup works offline and installs the bundled Microsoft .NET 10 runtime if needed. To uninstall, open **Settings → Apps → Installed apps** in Windows.

The setup executable is unsigned. You can compare its SHA-256 hash with the [published checksum](https://github.com/CyanBalloon/Letter/releases/latest/download/LetterSetup.exe.sha256). See the [installer guide](setup/README.md) for build and verification details.

**Portable option.** Install the [.NET 10 x64 runtime](https://dotnet.microsoft.com/en-us/download/dotnet/10.0) in its standard location. Extract the entire [portable ZIP](https://github.com/CyanBalloon/Letter/releases/latest/download/Letter-Windows-x64.zip) into its own writable folder and run `Letter.exe`.

If you’re upgrading from a version older than 0.3.12, quit it with **Ctrl+Q** and choose a fresh folder. Letter uses its own Windows profile. It does not import data from other mail clients.

In Letter 0.3.12 or later, use **Settings → Updates → Download update → Restart and update**. Letter checks the [signed release notice on `master`](https://github.com/CyanBalloon/Letter/blob/master/updates/Letter-Windows-x64.latest.json). The app keeps sign-ins, preferences and drafts outside the installation directory.

## Get the source

Open PowerShell 7 on the new PC and clone the repository.

```powershell
git clone https://github.com/CyanBalloon/Letter.git Letter
Set-Location Letter
```

For an existing clean clone, run `git fetch origin`, `git switch master` and `git pull --ff-only`. Use `master` for new commits, pull requests and update notices.

## Build and run

Install the x64 MSVC C++ build tools with a Windows SDK, Rust for `x86_64-pc-windows-msvc`, the .NET 10 x64 SDK and Qt 6 for MSVC x64. The tested versions are Rust 1.101.0, .NET SDK 10.0.405 and Qt 6.12.1. The native host locates the x64 runtime under `%ProgramFiles%\dotnet`. Use the standard Windows .NET installer. Python 3 is only needed for the optional UI tests.

Run from the repository root. The script detects `C:\Qt\6.12.1\msvc2022_64\bin\qmake.exe` or `qmake.exe` on PATH. For a different Qt installation, set `$env:QMAKE` to that kit's full path to `qmake.exe` first.

```powershell
$app = '.\app'
& "$app\build-windows.ps1"
& '.\artifacts\windows\app\Letter.exe'
```

The first build restores locked Cargo and NuGet dependencies. Quit Letter with **Ctrl+Q** before rebuilding. Closing the window leaves it in the tray. After a successful restore, `-Offline` reuses the local caches. A local build works without a signing key. Source builds include the public key used to verify Letter updates. See [publishing a signed build](app/DEVELOPMENT.md#preparing-future-releases) for maintainer instructions.

For quick local edits after the first build, use the incremental build. It writes to a separate folder and keeps the dependencies optimized.

```powershell
.\app\build-windows.ps1 -Fast -Offline
& '.\artifacts\windows\app-fast\Letter.exe'
```

Use the regular build for distribution and performance tests.

### Letter Live with connected accounts

Letter Live loads layouts from this checkout and uses the same Windows profile, Microsoft sign-ins, drafts, preferences and image rules as Letter. Changes to mail or settings carry over to both apps. Use a trusted checkout since saved layout changes take effect in the running mail client.

```powershell
.\app\build-windows.ps1 -Live
& '.\artifacts\windows\app-live\Letter Live.exe'
```

To switch between Letter and Letter Live, quit the running app with **Ctrl+Q** or the tray menu. Closing the window leaves it in the tray. Only one can use the profile at a time.

Save changes to `app\ui\*.slint` to refresh the interface. Save drafts before editing layouts because transient input and scroll positions can reset. Keep the checkout in place. Rebuild with `-Live` after moving it or changing native code or the UI interface. Letter Live skips the production updater.

### Live UI preview with sample mail

For layout work, build the preview once and leave it open while editing files in `app\ui`.

```powershell
.\app\build-windows.ps1 -Preview
& '.\artifacts\windows\qa-preview\Letter.exe'
```

Save a `.slint` file to refresh the running preview. It uses sample accounts and pictures and reads layout files from this checkout. Rebuild for changes to Rust, C++, C# or the properties and callbacks shared with Rust.

## Accounts and pictures

Sample mailboxes work offline. For real mail, open **Settings → Accounts**, add the account and sign in with Microsoft. See [sign-in and permissions](ENTRA.md) for details. Mail syncs from Microsoft after sign-in. Git leaves sign-ins, local drafts, preferences, Windows-protected data and signing keys on the original PC. To copy selected preferences and pins between Letter installations, enable **Settings → Device sync** separately for each account on each PC.

External images use the VPN by default. Without the verified helper and a supported ExpressVPN connection, automatic loading pauses. Text and embedded images work independently.

- The shield beside the sender opens **Message privacy**. It shows suspected trackers blocked before any image request, image loading status and any items that need a closer look.
- In the toolbar’s picture menu, **Load images directly this time** requests pictures directly for the open email. Opening another email resets the choice, even for the same sender.
- **Always load images from this sender** remembers the exact address for this account. Click **Use VPN for this sender** to undo it. Messages with warnings pause automatic direct access.
- Both choices use a physical network adapter for direct downloads, which can reveal your IP address. If your VPN blocks direct traffic, Letter reports a failed download and keeps any pictures already displayed.
- Remove saved permissions or block all remote images under **Settings → Images**. These choices stay local to this PC. See the [Letter reader guide](app/README.md) for details.

To build the optional VPN helper from the repository root, use the tested .NET SDK and run

```powershell
& '.\app\build-windows.ps1' -WithImageWorker
```

The script compares the result with the SHA-256 pinned in [PrivateImages.cs](app/mail/PrivateImages.cs). Only use a build that prints **Verified image worker**. If it differs, check the SDK version and leave external images paused. The helper is staged in `artifacts\windows\image-worker`. The script leaves installations and VPN rules alone.

Select **Install the VPN image helper** in Letter Setup or place the verified helper at `C:\Letter\Letter.Images.exe` manually. Configure ExpressVPN to route that executable through the VPN. Setup leaves your VPN rules alone. A failed VPN request never falls back to direct networking.

## Test with simulated mail

From the repository root, run

```powershell
$app = '.\app'
& "$app\build-windows.ps1" -Fixtures
dotnet run --project "$app\tests\Letter.Tests.csproj" -c Release --no-restore
python -B "$app\tests\gui.py" .\artifacts\windows\qa .\artifacts\windows\wide 1440 900 1
```

These commands use in-memory mailboxes. The UI test runs on a separate Windows desktop and saves sample screenshots under `artifacts\windows\wide`. The [development guide](app/DEVELOPMENT.md) covers additional layouts, optional live checks and installer tests.

## Where to edit

| Area | Source |
| --- | --- |
| Window, list and settings | [Slint components](app/ui) |
| Mailbox actions, navigation and composition | [Rust client](app/src/client) |
| Qt rendering and Windows integration | [Native code](app/src) |
| Accounts, sync, message content and drafts | [Managed mail component](app/mail) |
| VPN-only image helper | [Pictures](pictures) |
| Automated checks | [Tests](app/tests) |
