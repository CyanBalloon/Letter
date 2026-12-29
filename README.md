# Letter

A minimalist Windows mail client for Outlook.com, Hotmail and Microsoft 365. Each account keeps its own folders. Pin the ones you use, search your mail, write formatted replies and archive messages in sync with Outlook.

**[Download Letter for Windows x64](https://github.com/CyanBalloon/Letter/releases/latest/download/Letter-Windows-x64.zip)** · [Release notes](https://github.com/CyanBalloon/Letter/releases/latest) · [User guide](app/README.md)

## Get started

1. Install the [.NET 10 x64 runtime](https://dotnet.microsoft.com/en-us/download/dotnet/10.0). Extract the whole ZIP into a writable folder and run **Letter.exe**.
2. Try the offline sample mailboxes or open **Settings → Accounts → Add account**. Microsoft sign-in is built in. Your organization may require administrator approval.
3. Open **Settings → Updates** to check for signed releases. When an update is available, select **Download update**, then **Restart and update**.

Drafts stay on this PC while you write. External pictures use the [VPN helper](WINDOWS.md#accounts-and-pictures) by default. See [Microsoft sign-in](ENTRA.md) for permissions and optional custom registration.

## Development

Letter has one supported Windows build and one [signed update feed on `master`](https://github.com/CyanBalloon/Letter/blob/master/updates/Letter-Windows-x64.latest.json). The [app](app) uses Rust and Slint for the interface, Qt for text rendering and .NET for Microsoft mail and account access.

[Windows setup](WINDOWS.md) · [Source map](WINDOWS.md#where-to-edit) · [Tests and releases](app/DEVELOPMENT.md)
