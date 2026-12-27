# Letter Hybrid 0.3.6 for Windows

To work on Hybrid on a new PC, follow the [Windows setup and build guide](../../../HYBRID.md).

Use **Letter Hybrid** for this build and **Letter** for the original C# app. Either can run while the other is open. Changes to live mail, including read status and moves, sync through Microsoft and can appear in both apps. Their local preferences, pins, drafts and sign-ins are independent after import.

## First launch

Open the Letter Hybrid shortcut. The app opens the last available account and folder and waits for you to select a message. On first setup it reads existing Microsoft sign-ins from Letter into its own Windows user profile. On upgrade it imports available account labels, favorites, local pin choices, signatures, display preferences and drafts for linked accounts. It keeps the hybrid’s existing theme, list density and matching drafts.

- Open **Settings → Accounts** to rename a mailbox locally, show addresses, add an account, reconnect or remove a sign-in. Use the arrows to switch the account being edited. Removing it also removes that account’s hybrid drafts. Your mailbox and the original app remain available.
- If a sign-in is required, choose **Reconnect**. The Microsoft flow opens in your normal browser. Without an existing registration, use the application ID described in the [Letter setup guide](../../../README.md#connect-hotmail-and-microsoft-365).
- With no connected mailbox you can try two offline sample accounts. Sample sends stay in local Sent Items. Connect your real account before starting real drafts.

## Find and organize mail

Click an account’s arrow for Inbox, Archive, Sent Items, Drafts, Junk Email and Deleted Items. **Custom Folders** contains the other Outlook and personal folders, including nested folders. Its expansion state is shared by the sidebar, Favorites and Move for that account.

Use the star beside a folder or its heading to toggle a favorite. **+** by Favorites opens a manager for reordering, removing and renaming shortcuts. Names only change on this PC. Message pins are separate from both stars and flags. Pins stay in Letter Hybrid and can include read-only Outlook hints when available.

Search stays in the current folder. Use **All** to filter by unread, flagged or pinned. Use **Load more** for older mail or **Retry** after an interrupted page. Refresh preserves loaded pages. Live mail checks on return, about every 25 seconds while visible and about once per minute in the tray. F5 refreshes the folder tree too.

Hover over a row for quick actions. The dot changes read status without opening the message. Unread senders and subjects are blue. Use **Undo** immediately after a move. In split view, archiving or deleting the current message opens the next visible message, checking for older mail at a page boundary. Moving another row leaves the current message in place. In a full-page reader a move returns to the list.

## Read and write

Use **Settings → Appearance** for the theme, reading size, serif text, unread counts, automatic read marking, single-line or preview rows, and reading pane. **Automatic** switches at 1,360 logical pixels. **Side by side** fits from 1,080. Drag the divider to resize, double-click to reset, or focus the divider and use the arrow keys and Enter.

The reader’s **…** menu includes reply all, forward, move, original colors, simplified text, **Select or copy text** and **Open in Outlook**. The native Qt reader lays out mail without an embedded browser. It adapts tables, images and text to the available width. In a narrow pane, a single wide record can appear in groups with the headings above each value. Very wide tables can scroll horizontally.

Use **… → Use original colors** for the sender’s palette or **… → Show simplified text** for larger text. The native reader supports a subset of HTML and CSS. Sender fonts, animations and external pictures can differ from Outlook. If a layout fails, **Read as text** opens a text version.

Long links displayed as literal Microsoft Safe Links may show the destination domain and **via Microsoft Safe Links**. Opening a link still uses the original Microsoft URL. **Select or copy text** keeps the full address. Review a link before opening it in the system browser. Save supported attachments to a new local file. Use Outlook for attached messages, unsupported items and server drafts.

**Compose** starts or resumes a new draft for the current sender. **From** switches between senders and their separate new drafts. Replies and forwards use the account that received the original. Add Cc or Bcc, attach files, and choose a signature. Set defaults in **Settings → Signatures**. For a short reply, use **Write a reply** below the message and expand it to continue in the editor.

**Drafts → Local drafts** lists saved messages, replies, replies to all and forwards. Drafts stay on this PC. Hybrid retains Windows-protected copies of attached files across restarts. A draft imported from Letter can require reattaching files. Outgoing messages support up to ten files totaling 2.5 MiB. Supported incoming files can be saved up to 32 MiB each.

**Send** submits one request. Microsoft acceptance does not guarantee delivery. If a send result is uncertain, check Sent Items before trying again. If **Send & archive** sends successfully but the move fails, only the move needs attention.

## Keyboard and tray

| Keys | Action |
| --- | --- |
| Ctrl+N | Compose or resume |
| Ctrl+F or / | Search the current folder |
| V, C | Toggle the reading pane or list density |
| J / K or ↓ / ↑ | Next or previous message |
| Enter, Esc | Open or expand, then step back |
| A or E, Delete, M | Archive or return to Inbox, move to Deleted Items, choose a folder |
| P, U, F | Pin, change read status, flag |
| Shift+U | Toggle the unread filter |
| R, Shift+R, Shift+F | Reply, reply all, forward |
| Ctrl+O, Ctrl+S | Attach files, save and close the draft |
| Ctrl+Enter, Ctrl+Shift+Enter | Send, send and archive while replying |
| F5 or Ctrl+R | Refresh |
| Ctrl+comma | Settings |
| Ctrl+Q | Quit Letter Hybrid |

Close or minimize to keep the app in the Windows tray. Click the tray icon or launch the shortcut again to restore it. Right-click for Open, Compose, Refresh and Quit. `Letter-Hybrid.exe --tray` starts hidden. The installer leaves Windows startup alone.

## Message privacy

Click the shield beside the sender or choose **More actions → Message privacy**. Ordinary messages have no extra prompts. An amber shield highlights details worth checking. These checks run locally and can miss threats or flag legitimate mail.

- Click a sender warning to inspect the From and Reply-To addresses. Letter checks for misleading names, lookalike domains and replies going to another domain.
- Hover over a link to see the destination domain. The existing link preview highlights mismatched text, lookalike domains and unencrypted HTTP. For Microsoft Safe Links, Letter can show the embedded destination and opens the original protected link. Letter does not contact a site to preview links.
- Hover over **Caution** on an attachment to see why it was flagged. Checks include scripts, shortcuts, executable files, macro-enabled documents, disguised names and double extensions. Letter saves files without opening them. Windows Attachment Manager applies the configured Windows security checks. The destination must support Windows security markings. A blocked or failed check prevents the file from being saved at that destination.

## Image loading and local storage

- Rust runs the Slint interface. A Qt Gui worker draws mail. The .NET 10 mailbox component runs in-process using the existing MSAL, Graph and protected storage code. It keeps its profile under `%LOCALAPPDATA%\LetterHybrid`. It reads the original `%LOCALAPPDATA%\LetterMail` profile for import and never writes it.
- The reader has no script engine or network URL loader. It accepts restricted drawing instructions and local raster images. Embedded pictures and text appear independently of external requests.
- **VPN by default.** Each message opens immediately. Letter requests up to 20 eligible external images in the background through the verified ExpressVPN worker at `C:\Letter\Letter.Images.exe`. If the worker or tunnel is unavailable, images pause. A failed VPN request never triggers a direct request.
- **Load images** below the sender downloads missing pictures directly for this message only. If the VPN already loaded every picture, this requests fresh copies directly. Changing the layout or theme keeps the choice. Opening another message ends it, even if the sender is the same. Reopening the first message uses the VPN again.
- **Always load images from this sender** enables direct downloads now and for future mail from that exact From address in this receiving account. Use **Use VPN for this sender** or remove the address under **Settings → Images** to undo it. Sender addresses can be forged. Letter pauses automatic direct loading for messages with sender, link or attachment warnings.
- Previous **Always show** entries remain listed as **VPN only** until you explicitly grant direct access again. Both routes skip suspected tracking pixels before download. The shield counts distinct blocked URLs in the displayed message.
- **Settings → Images → Allow external images** controls all accounts, including saved senders. Turn it off to block every external picture request. Sample mail stays offline.
- Both direct choices bind the image connection to a physical network adapter. Windows still handles DNS. If the adapter is unavailable or a VPN policy blocks direct traffic, the request fails without switching routes. Direct requests may reveal your IP address. A unique link can identify an email opening on either route. Letter skips known tiny images, redirects, local destinations and unsupported content. Access checks at the image server can still prevent some pictures from loading.
- VPN images can be reused in memory for up to 15 minutes within the same account, message and tunnel session. Direct downloads stay in the current view. Switching messages cancels outstanding work. Neither path writes a remote image cache to disk.
- Microsoft sign-in, mail synchronization, public release checks and the browser you explicitly open use normal system networking.

## Updates and maintenance

The Settings header shows the running version on every tab.

With a connected account, Hybrid checks for signed updates on the `hybrid` branch at startup and every six hours while running, including in the tray. The sidebar shows a dismissible notice when one is available. You can check manually in **Settings → Updates**, including when using sample mail.

Select **Download update** and then **Restart and update** when convenient. Hybrid verifies the package before offering to restart. If the new program exits at launch, the installer attempts to restore the previous directory. Both your profile and the original Letter installation stay separate. See [installation and upgrades](../../../HYBRID.md#install-and-update) for older builds.

See [development and verification](PARITY.md) for build instructions, test coverage and release packaging.
