# Letter

Letter is a minimalist Windows mail client for Hotmail, Outlook.com and Microsoft 365. Each account has its own folders. Pin shortcuts to the folders you use most, write formatted replies, and archive messages in sync with Outlook.

**[Download Letter for Windows x64](https://github.com/CyanBalloon/Letter/releases/download/hybrid-v0.3.11/Letter-Hybrid-Windows-x64.zip)** · [Release notes](https://github.com/CyanBalloon/Letter/releases/tag/hybrid-v0.3.11) · [User guide](prototypes/rust-letter/live/README.md)

## Get started

1. Install the .NET 10 x64 runtime. Extract the entire ZIP into a writable folder and run **Letter.exe**. The published 0.3.11 ZIP still uses **Letter-Hybrid.exe**.
2. Try the offline sample mailboxes or open **Settings → Accounts** to sign in. If prompted for a client ID, see [Microsoft Entra setup](ENTRA.md).
3. For future versions, open **Settings → Updates**, select **Download update**, then **Restart and update**.

See the [Windows setup guide](HYBRID.md#install-and-update) for upgrades and [VPN image helper instructions](HYBRID.md#accounts-and-pictures). Drafts stay on your PC while you write. External images use the VPN helper by default.

## Development

Use `master` for all new work. The active Windows client lives in [prototypes/rust-letter/live](prototypes/rust-letter/live). It uses Rust and Slint for the interface, Qt for text rendering, and .NET for mail and account access. The build also uses shared files in `desktop/` and `pictures/`.

[Build from source](HYBRID.md#build-and-run) · [Source map](HYBRID.md#where-to-edit) · [Tests and releases](prototypes/rust-letter/live/PARITY.md)

Letter checks [signed updates on `master`](https://github.com/CyanBalloon/Letter/blob/master/updates/Letter-Hybrid.latest.json). Older installations can still get 0.3.11 from `hybrid`. Installing it switches future checks to `master` automatically.

Development of Letter Classic has ended. Its [archived guide](CLASSIC.md) is available for existing users.
