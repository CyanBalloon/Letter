# Letter

> **Letter Hybrid for Windows** · [Install or update Hybrid](HYBRID.md#install-and-update) · [Build from source](HYBRID.md#build-and-run) · [User guide](prototypes/rust-letter/live/README.md) · [Entra setup](ENTRA.md) · [Feature comparison](prototypes/rust-letter/live/PARITY.md). The downloads and instructions below cover the original C# app.

Letter is a minimalist Windows mail app for Hotmail, Outlook.com, and Microsoft 365. Each mailbox has its own inbox, archive, and folders.

**[Download Letter for Windows x64](https://github.com/CyanBalloon/Letter/releases/latest/download/Letter-Windows-x64.zip)** · [Release notes](https://github.com/CyanBalloon/Letter/releases/latest) · [Updating Letter](#updating-letter)

## Start here

1. Download the Windows ZIP and extract both files into a folder you can write to.
2. Run `Letter.exe` from the extracted folder. Keep `Third-party notices.txt` alongside it. Letter includes the .NET runtime and uses Microsoft Edge WebView2 on Windows 11 x64.
3. Try the sample mailboxes or [connect your own mail](#connect-hotmail-and-microsoft-365).

Downloads and updates work without a GitHub or Microsoft account. To connect live mail in this build, you need a Microsoft application (client) ID and your regular Microsoft sign-in. An organization can share one suitable app registration among its users. Each user authorizes access to their own mailbox.

The first launch shows two sample mailboxes called **Work** and **Personal**. Sample messages are local examples. Sending saves a sample to Sent and never contacts Microsoft. When the first real account connects, the sample mailboxes leave the sidebar. Start any real drafts after connecting.

- Click the moon by **Settings** to switch to dark mode. In **Settings → Appearance**, you can follow Windows, adjust type size and change automatic read marking.
- In **Settings → Accounts**, type any local account name and press Enter. Switch on address display only if you want addresses in Favorites and From. Changing a label leaves the sender address and Microsoft profile unchanged.
- Click **+** beside Favorites to pin, reorder or rename folders. The star next to a folder also toggles its favorite status. Every favorite shows the account name above the folder name. Each shortcut keeps the account and folder IDs even if their labels change.
- Expand an account to see Inbox, Archive, Sent Items, Drafts, Junk Email and Deleted Items. **Custom Folders** holds your folders and the remaining Outlook folders, including Outbox and Sync Issues. Letter remembers the open or closed state per account and shares it with Favorites and Move to folder. Pinned folders stay accessible when the group is closed.
- In **Settings → Signatures**, choose an account, add a signature and choose its default. The signature menu in the editor can override it per message.
- **Compose** starts a message in the selected mailbox. Use the From menu to switch accounts. Each sender keeps a separate draft. Replies go through the mailbox that received the message.
- The **…** menu includes Reply all, Forward, Move, Flag and Open in Outlook. Search is scoped to the current folder.

## Updating Letter

When Letter opens, it checks a small signed announcement on GitHub. If a newer version is available, an **Update available** notice appears above Settings. Dismiss it for this session or click it to read what changed. In a narrow window, a dot on the folders button indicates an update.

1. Open **Settings → Updates** and select **Check for updates** at any time.
2. Choose **Download update** when you’re ready. You can keep reading while it downloads.
3. When the notice changes to **Update ready**, choose **Restart and update**. Finish sending or moving messages first. If drafts contain attachments, Letter reminds you to reattach them afterward.

The check uses a separate connection to the public release. It sends no mailbox identifiers, access tokens, or mail content. GitHub CLI is unnecessary. Letter also detects local signed packages in its folder.

Letter saves draft text and preferences before closing. The updater checks the release signature and file hashes, waits for Letter to exit, and restarts it at the same path. If the new app fails to launch or exits before opening, the updater attempts to restore the previous version. The last working executable is kept as `Letter.previous` after a successful upgrade. Account sign-ins and mail settings are stored separately.

**Upgrading from 0.5.0** — Download [Letter.update](https://github.com/CyanBalloon/Letter/releases/latest/download/Letter.update) into the same folder as `Letter.exe`. Open **Settings → Updates** and choose **Restart and update**. This works even if the old GitHub CLI check is unavailable.

For a version older than 0.5.0, quit with **Ctrl+Q** or **Quit Letter** in the tray, then replace the two files using the new ZIP. Closing the main window leaves Letter running.

## Show one line per email

Click **Single-line view** next to Refresh to see the sender, subject and date without a message preview. Click it again to restore previews. Letter remembers your choice across folders and restarts. You can also change it in **Settings → Appearance → Message list**, independently of the reading pane.

Hover over a shortened sender or subject to see the full text. Hover over a message or tab to its quick actions to pin it, change its read status, flag it or archive it. The star next to the folder heading controls Favorites.

## Read mail side by side

In a wide window, click a message to read and reply on the right. The list stays in place on the left and the selected row is highlighted. Choosing a folder leaves the reader empty until you select a message. Opening a message respects **Settings → Appearance → Mark messages as read when opened**.

- **Archive (A)**, **Delete** and **Send & archive** open the next visible message after the move succeeds. Letter follows the current search, filter and pin order. At a page boundary it checks for older mail first. At the end of the list it opens the previous message, or clears the pane if no messages remain. Archiving a different row keeps your current message open.
- **Load more** adds older mail to the current list. A refresh keeps the pages you’ve already opened. If a request fails, click **Retry** below the last row.
- Click the blue dot beside a sender to mark a message read without opening it. Hover over a read message and click the hollow circle to mark it unread. **U** changes the focused message's read status. **Shift+U** switches between unread mail and all messages in the list.
- Press **V** or click the split rectangle beside Refresh to switch between the right-hand pane and the full-page reader. Letter remembers the choice.
- Drag the divider to adjust the list width. Double-click to reset. You can also focus the divider and press **←** or **→** to resize it, or **Enter** to reset.
- Double-click a message or use the expand icon to give it the whole reading area temporarily. Press **Esc** to return to the split view. Press **Esc** again to close the message.
- **Settings → Appearance → Reading pane** offers **Automatic**, **Side by side** and **Full page**. Automatic uses the right-hand pane at window widths of 1,360 logical pixels or more. Side by side fits from 1,080 pixels. Narrower windows use full pages until there is room again.
- Hover over action buttons to see shortcut hints such as **Archive (A)**. The **…** menu also shows shortcut keys. See **Settings → Shortcuts** for the full list. Single-letter actions are inactive while you type.

## Pin a message

Hover over a row or open the message and click the pushpin. You can also press **P** with the message open or the row focused. Pinned mail stays above the dated groups in that folder. Choose **All → Pinned** to show just those messages. Click the pin again to remove it. Flags and folder favorites stay independent.

Letter stores pin choices on this PC, keyed by account, folder and immutable message ID. Each refresh checks that older pinned items are still in the source folder. Moving a pinned message out of the folder clears its local pin. **Undo** restores it with the message.

Microsoft’s [Graph mail message API](https://learn.microsoft.com/en-us/graph/api/resources/message?view=graph-rest-1.0) has no documented pin action. Letter checks for [Outlook’s Exchange pin timestamp](https://gsexdev.blogspot.com/2017/11/using-owas-pin-email-feature-using-ews.html) when a mailbox exposes it. This is a best-effort, read-only hint. Changes made to pins in Letter stay in Letter. Archive moves continue to sync both ways.

## Reading formatted mail

Letter displays formatted messages in a separate, script-disabled view. It keeps headings, tables, lists, buttons, labeled links and supported inline images. The default colors follow Letter’s theme. Use **… → Use original colors** for the sender’s palette, or **Show simplified text** for a plain reading view.

Newsletters use the sender’s responsive layout first. Letter preserves image sizes and rounded cards, uses supported light and dark styles, and scales a fixed-width message down if needed to fit the pane. Expand the message with **Enter** for a larger view. Exceptionally wide tables can still scroll horizontally to keep the text readable.

Letter displays text and embedded images immediately. A separate helper, `Letter.Images.exe`, loads external HTTPS images in the background without prompts. Only this helper handles external pictures. Sign-in, mailbox sync, and links you open keep their usual network settings.

For image-only routing, add `Letter.Images.exe` from the Letter installation folder to ExpressVPN’s list of apps that use the VPN. Leave `Letter.exe` off that list. Connect ExpressVPN before opening mail. The helper binds both DNS and image connections to the active ExpressVPN adapter. If that adapter is missing, changes, or disconnects, Letter skips the download without retrying directly. Reopen the message after reconnecting to try again.

Unique image URLs can still tell senders when you open a message. Turn off **Settings → Accounts → Load external images through ExpressVPN** to block external images across all accounts.

Letter skips tiny images with explicit dimensions, rejects redirects and limits a batch to 20 distinct images, four downloads at a time, 2 MiB per image and 8 MiB of accepted images in total. It reuses images in memory for up to 15 minutes within the same account and message. Switching messages cancels pending downloads. Sample mail stays offline.

## Connect Hotmail and Microsoft 365

If you already registered Letter, skip to **Sign in**. A Microsoft 365 mailbox through GoDaddy uses Microsoft sign-in. If your organization restricts registrations or consent, its administrator can help.

### Register once

1. Open the [Microsoft Entra admin center](https://entra.microsoft.com/) using an account allowed to register apps in your organization. Open **Entra ID → App registrations → New registration**.
2. Set the name to **Letter**. Under **Supported account types**, choose **Any Entra ID tenant + Personal Microsoft accounts**. The equivalent longer label mentions both organizational directories and personal Microsoft accounts. A single-tenant registration excludes your personal Hotmail account.
3. Set **Redirect URI** to **Public client/native (mobile & desktop)** and enter `http://localhost`. Leave the optional service management reference empty. Select **Register**. You can also configure this on the registration under **Authentication → Add a platform → Mobile and desktop applications**.
4. Open **API permissions → Add a permission → Microsoft Graph → Delegated permissions**. Keep `User.Read`. Add `Mail.ReadWrite` and `Mail.Send`. Grant only the delegated access needed for your own sign-in. Tenant-wide consent is outside this setup.
5. In **Overview**, copy the **Application (client) ID**. Letter only asks for that public ID. No client secret, passphrase or password goes into Letter.

Microsoft documents the [account type choices](https://learn.microsoft.com/en-us/entra/identity-platform/quickstart-register-app), [desktop redirect](https://learn.microsoft.com/en-us/entra/identity-platform/scenario-desktop-app-configuration) and [mail permissions](https://learn.microsoft.com/en-us/graph/permissions-reference).

### Sign in

Select **Connect** in the sidebar, or **Settings → Accounts → Add account**. Give this mailbox a name, paste the Application ID and click **Sign in with Microsoft**. Choose the intended account in your browser. Repeat **Add account** for the second mailbox. Letter reuses the application ID.

For a redirect mismatch, check the desktop redirect URI and the application ID in the same registration. If Microsoft says approval is required, ask the organization that manages the mailbox. Removing an account from Letter removes its local sign-in and drafts. It leaves the mailbox in Outlook.

## Verify the archive

Letter uses the regular [one-click Archive folder](https://learn.microsoft.com/en-us/graph/api/resources/mailfolder?view=graph-rest-1.0#well-known-folder-names) of each mailbox. Exchange Online Archive, local PST files and Outlook AutoArchive are separate features.

1. In Outlook, pick an unimportant message with a distinctive subject. Note the account and move it to Archive with Outlook's Archive button.
2. In Letter, open that same account's Archive. Press F5 and search for the subject if the message is older. The order follows message date.
3. In Letter, open the message and choose **Move to inbox**. Verify the original is back in that account's Inbox in Outlook.
4. Archive it from Letter. Check the same account's Archive in Outlook, then move it back to restore the starting state. Repeat with the other mailbox if desired.

The active folder refreshes when opened, on return to the app and roughly every 25 seconds while visible, or every minute in the tray. **F5** refreshes on demand. Opening a different folder queries that folder directly. Moves use [Microsoft Graph](https://learn.microsoft.com/en-us/graph/api/message-move?view=graph-rest-1.0) with [immutable message IDs](https://learn.microsoft.com/en-us/graph/outlook-immutable-id). If a move response is lost, Letter checks the destination before reporting success. An uncertain send is never automatically retried. Check Sent Items first.

## Windows tray

Closing or minimizing the window leaves Letter running. Click the envelope in the Windows tray to reopen the current view, including unsent work. The icon may be under **Show hidden icons**. A second launch restores the same window. Right-click the icon for **Open Letter**, **Compose**, **Refresh**, and **Quit Letter**. To start hidden, use `Letter.exe --tray`. This build makes no changes to Windows startup.

| Key | Action |
| --- | --- |
| Ctrl+N | Compose |
| Ctrl+F or / | Search the open folder |
| V | Toggle the right-hand reading pane |
| J / K | Next / previous message |
| ↓ / ↑ | Browse the message list |
| Enter | Open a focused row or expand the selected message |
| A or E | Archive a selected message or move it back to Inbox |
| P | Pin or unpin the selected message in Letter |
| U | Mark read or unread |
| F | Flag or unflag |
| M | Move to folder |
| Delete | Move to Deleted Items |
| R / Shift+R | Reply / Reply all |
| Shift+F | Forward |
| Ctrl+O | Attach files while writing |
| Ctrl+Enter | Send while writing |
| Ctrl+Shift+Enter | Send and archive while replying |
| Esc | Back or close a panel |
| F5 | Refresh |
| Ctrl+, | Settings |
| Ctrl+Q | Quit Letter |

## What's included

- Individual Hotmail, Outlook.com and Exchange Online accounts, including Microsoft 365 through GoDaddy. Gmail is deferred.
- Formatted and plain-text reading, plain-text writing with attachments, per-account signatures and local draft recovery. Use **Open in Outlook** for attached Outlook items and existing Outlook drafts.
- Outgoing attachments are limited to 2.5 MB combined. Draft text is saved on this PC. Attachments stay in memory while the app is running. After a restart Letter asks you to reattach them. Drafts written in Letter do not sync to Outlook Drafts.
- A network connection is needed for live mail. The native app keeps MSAL's sign-in cache, local preferences, sample messages and draft text in Windows user-protected files in `%LOCALAPPDATA%\LetterMail`. No client secret or message database is bundled. The executable has no Windows Authenticode certificate. Letter checks the signature on its update packages separately.

## Development

Source is in `ui/` and `desktop/`. The build uses Node 24, .NET 10 SDK and Windows x64. Install the SDK and run `npm ci`. The scripts also support a local SDK in `.tools/dotnet`.

The Windows build and test scripts publish the self-contained image helper from `pictures/` before compiling Letter. The signed app embeds the helper and verifies its contents before launch. It needs a writable installation folder to install or refresh `Letter.Images.exe` alongside `Letter.exe`. If you run `dotnet` directly, run `. ./scripts/common.ps1` in PowerShell first to prepare the helper.

- `npm run desktop` creates a self-contained Windows build in `build/Letter.exe` on first install. For later versions, it stages `build/Letter.update` for the running app. Use `npm version patch --no-git-tag-version` to increment the version before building a new release. Pass short release notes with `npm run desktop -- -Notes "Changes in this release"`.
- To prepare a public release, run `npm run desktop -- -PrepareOnly -Notes "Changes in this release"`. Attach `Letter-Windows-x64.zip`, `Letter.update` and `Letter.latest.json` from `artifacts/release/` to the matching stable tag, such as `v0.6.0`. Publish all three together and mark the release as latest.
- Build releases under the same Windows signing account. The ECDSA key stays in the Windows key store under `Letter.Release.1`. Each executable includes the public key and accepts only updates signed with the matching key. Independent builds use a separate key unless built by the same publisher. Losing the signing key requires a fresh installation.
- Run `dotnet run --project tests/desktop/Letter.Tests.csproj -- --updates` and `npm run test:ui -- tests/updates.spec.ts` for focused update checks after a frontend build.
- `npm test` builds the frontend, runs the Graph transport and native WebView2 checks and runs the Playwright tests with installed Chrome. These checks use isolated samples and mocked Graph responses. They never sign in to a real mailbox.
- `npm run dev` runs the browser UI in sample mode only. It stores only browser sample data locally. Microsoft integration is available in the desktop executable.
- `node scripts/screens.mjs` captures the visual examples from the built app. `node scripts/icon.mjs` rebuilds the application icon from `public/letter.svg`.
- `LETTER_CLIENT_ID` optionally supplies a public registration ID before the first account is connected.
