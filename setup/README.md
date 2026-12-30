# Letter Setup

Download [LetterSetup.exe for Windows x64](https://github.com/CyanBalloon/Letter/releases/latest/download/LetterSetup.exe) and choose **Install** to begin. The light setup window uses the original icon, Letter Sans, Letter Medium, Letter Serif and the colors in [the default palette](../app/ui/palettes.slint).

The setup executable and MSI are unsigned. Letter’s release signature covers the app payload. To compare your download with the [published checksum](https://github.com/CyanBalloon/Letter/releases/latest/download/LetterSetup.exe.sha256), run this in the download folder.

```powershell
(Get-FileHash -LiteralPath .\LetterSetup.exe -Algorithm SHA256).Hash
```

## What gets installed

- Windows Installer registers Letter for the current user, creates a Start menu entry and offers a desktop shortcut. The default folder is `%LOCALAPPDATA%\Programs\Letter`. If you browse to another parent folder, setup creates a dedicated Letter folder there. It checks for existing files first.
- The optional image helper goes in `C:\Letter\Letter.Images.exe`, the exact path Letter verifies. That folder is reserved for the helper because the app updater replaces the main installation folder. Setup preserves an existing helper and never changes ExpressVPN settings. See [Accounts and pictures](../WINDOWS.md#accounts-and-pictures).
- Setup checks for the .NET 10 x64 runtime under Program Files. If missing, it starts the bundled Microsoft installer, which can request administrator permission. Windows manages that shared runtime separately.
- Remove Letter under **Settings → Apps → Installed apps**. Windows Installer removes the files and shortcuts it installed. Your account settings, drafts and unrelated files stay on the PC.

## Build a release installer

Use PowerShell 7 on Windows x64 with .NET 10 SDK and the .NET Framework 4.8.1 targeting pack. The bootstrapper uses Windows' .NET Framework so it can install the app runtime on a new PC. Prepare the [verified image helper](../WINDOWS.md#accounts-and-pictures) first.

```powershell
.\setup\Build.ps1
```

The script uses WiX 5.0.2 in a local tool directory. It validates the release notice, checks the signed ZIP digest, checks the image helper against the hash in the app and verifies the Microsoft runtime's checksum and Authenticode signature. Get a matching release with `-Package` when building before publication. The local package filename is `artifacts\setup\Letter-Windows-x64.update`. Replace a stale package when updating the release. Use `-Offline` with the tools and inputs already cached.

Distribute `artifacts\setup\LetterSetup.exe` and `LetterSetup.exe.sha256` together. Setup includes the MSI and .NET runtime installer and needs no network access during installation. If you apply publisher code signing, regenerate the checksum from the final executable.

## Test without opening a mailbox

After the first build, run

```powershell
.\setup\Build.ps1 -Offline -ReuseMsi -Preview
.\setup\Test-Install.ps1
```

The preview build renders the setup states to `artifacts\setup\preview`, checks folder handling, and checks layout bounds. The integration check builds a disposable per-user MSI containing inert text fixtures, with fresh product and component identifiers, private shortcut folders and a temporary registry key. It tests all four shortcut and helper combinations and uninstalls each fixture. It also checks that uninstall leaves unrelated files alone.
