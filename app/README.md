# Letter 0.3.15 for Windows

[Windows setup and build guide](../WINDOWS.md)

## First launch

Open `Letter.exe`. Choose **Settings → Accounts → Add account** to sign in with Microsoft. Enter an optional name for each mailbox. When you return, Letter opens the last available account and folder and waits for you to select a message.

- Open **Settings → Accounts** to rename a mailbox locally, show addresses, add an account, reconnect or remove a sign-in. Use the arrows to switch the account being edited. Removing it also removes that account’s local drafts. Your mailbox at Microsoft stays intact.
- If a sign-in is required, choose **Reconnect**. The Microsoft flow opens in your normal browser. New profiles use Letter’s built-in application ID. For a custom registration, see the [Microsoft Entra setup guide](../ENTRA.md).
- With no connected mailbox you can try two offline sample accounts. Sample sends stay in local Sent Items. Connect your real account before starting real drafts.

## Find and organize mail

Click an account’s arrow for Inbox, Archive, Sent Items, Drafts, Junk Email and Deleted Items. **Custom Folders** contains the other Outlook and personal folders, including nested folders. Its expansion state is shared by the sidebar, Favorites and Move for that account.

Letter loads the folder list once per account and asks Outlook for changes on subsequent checks where supported. It updates unread counts locally after confirmed actions. If Microsoft limits requests, Letter pauses that account’s requests and retries safe reads automatically. You can keep using other accounts.

Use the star beside a folder or its heading to toggle a favorite. **+** by Favorites opens a manager for reordering, removing and renaming shortcuts. Letter names and message pins are local by default. Message pins are separate from flags and can include read-only Outlook hints when available.

Type in the search box to search the current account. Click the magnifying glass or press **Ctrl+Shift+F** for sender, subject, an inclusive local date range and attachments. Choose **This folder** to narrow the scope. **All accounts** sends the query to each connected mailbox, then lets you switch between separate result lists using the account name under the search box. An empty search never combines inboxes. The folder beside each result determines where Archive, Move, Delete and Undo act. Use the **×** to clear search criteria.

Use the filter menu beside search for unread, flagged, pinned or attached mail. Quick filters work on loaded results. Microsoft limits [text searches](https://learn.microsoft.com/en-us/graph/search-query-parameter#use-search-on-message-collections) to 1,000 results. Narrow the date range if necessary. Use **Load more** for older mail or **Retry** after an interrupted page. Refresh preserves loaded pages. Live mail checks on return, about every 25 seconds while visible and about once per minute in the tray. F5 refreshes the folder tree too.

Hover over a row for quick actions. The dot changes read status without opening the message. Unread senders and subjects are blue. Use **Undo** or **Ctrl+Z** while the move notice is visible. In text fields, Ctrl+Z edits text. In split view, archiving or deleting the current message opens the next visible message, checking for older mail at a page boundary. Moving another row leaves the current message in place. In a full-page reader a move returns to the list.

**Ctrl+click** adds or removes one message. **Shift+click** selects every message from the last individually selected row through the one you click, in the order shown. **Ctrl+Shift+click** adds a range to the current selection. Checkboxes appear while selecting. Use **Esc** to clear the selection or click a message to open it. Selecting messages this way leaves their read status unchanged.

Use the selection toolbar to archive, delete, move, mark read or unread, flag, or pin. **Ctrl+Z** undoes the whole group move while the notice is visible. **Esc** during a group action stops after the current message. Actions stay within the current account and apply only to selected rows. New results and hidden rows are excluded.

The sender, timestamp, subject and attachments stay above the framed message as you scroll. Long attachment lists scroll independently when expanded. Subjects stay on one line and end with an ellipsis when they don't fit. Hover over the subject or open the sender details to read the full text. Press **J** for the next message or **K** for the previous one.

Use the back arrow in the message header to return to the list. The **×** at the far right closes the window. Drag the Letter wordmark or an empty part of the header to move the window.

Choose **… → Customize toolbar** in a message or **Settings → Appearance → Customize toolbar**. Check the actions you want on the right of the bottom bar. **Reply** and **Forward** are available even when no other buttons are selected. Hidden actions and buttons that don’t fit stay in **…**. Letter remembers your choices on this computer across all accounts. **Restore defaults** brings back Archive, Delete, Report junk and Image options when applicable.

## Sync Letter across computers

In **Settings → Device sync**, select an account and turn on **Sync pins and preferences** on each computer. This syncs Letter message pins, favorite folders and their order within the account, plus custom mailbox and folder names. Outlook’s own pin controls stay independent. If both computers have conflicting values when first connected, the saved mailbox values take priority. Later edits are merged per setting, including removals. Leave sync off for accounts that should remain local.

The first enabled account also syncs appearance. To change it, use **Use this account for appearance**. Select the same mailbox on both PCs for theme, reading size and typeface, list density, reading pane mode and unread count display. Letter checks after changes and about every two minutes. **Sync now** refreshes immediately. Failures appear in Device sync and leave local settings available.

Letter stores a compressed record of the selected IDs and preferences in a [custom property on the Inbox](https://learn.microsoft.com/en-us/graph/api/singlevaluelegacyextendedproperty-post-singlevalueextendedproperties?view=graph-rest-1.0). Mailbox access policies apply. Turning sync off leaves the saved record in the mailbox. Signatures, drafts, attachments, sign-ins, image permissions, automatic read behavior, address visibility and window dimensions are excluded.

## Read and write

Choose a color theme in **Settings → Appearance**. Harbor, Iris, Lagoon, Rose, Ember, Dune, Olive, Glacier, Berry and Slate each support **Light**, **Dark** and **Windows**. **Letter original** restores the green palette. The sidebar sun or moon switches modes while keeping the selected palette. The message frame, paper, default text and links follow your theme. **Use original colors** restores the sender’s palette for the open message.

New profiles use serif type for plain and simplified messages. Existing profiles keep their saved choice. Change **Serif text in messages** and reading size in **Settings → Appearance**.

The same panel controls unread counts, automatic read marking, single-line or preview rows, and the reading pane. **Automatic** switches at 1,360 logical pixels. **Side by side** fits from 1,080. Drag the divider to resize, double-click to reset, or focus the divider and use the arrow keys and Enter.

Hover over a button to see its action and any keyboard shortcut. Drag across message text, including a link, to select it. Double-click a word in the body to select it. Use **Ctrl+C** to copy and **Ctrl+A** to select all text in the focused field or message body. You can also right-click read-only text for **Copy** or **Copy all text**. A single click on a link still opens its preview. Text inside an image is part of the picture.

Select the arrow beside the sender for the full address, subject and recipients. The shield opens message privacy. Drag to select the subject, name or timestamp.

Middle-click a long email to start scrolling. Move the pointer above or below the marker to choose the direction. Move farther away to scroll faster. Click again or press **Esc** to stop. You can also hold the wheel down, move the mouse and release to stop.

Attachments appear under the subject, above the email body. Use the download arrow for a single file. For multiple files or a warning, select the paperclip and count, then **Save** beside the file. Drag over a filename or size to select it. A warning means at least one file needs checking.

When you switch messages, a small animated envelope appears while Letter prepares the email. The header and body appear together as soon as the message is ready to read. External images load in the background. Switching again cancels the previous read.

Select **Report junk** on the toolbar or in **…**. Letter removes the row immediately and asks [Microsoft to report and move the message](https://learn.microsoft.com/en-us/graph/api/message-reportmessage?view=graph-rest-1.0) in the background. In Junk Email the same button reports **Not junk** and moves the email to Inbox. You can keep reading, filing messages or switching accounts while the list footer shows progress. If Outlook rejects the report, Letter restores the row. If the reply is lost, Letter checks the folder automatically without repeating the report.

After confirmation, **Ctrl+Z** during the Undo notice sends a correction and requests a move back to the original folder. Microsoft can retain earlier feedback. For filing alone, use **Move to folder**. Sample mail stays offline.

By default, **…** includes Reply all, Forward, Move to folder, **Select or copy text** and **Open in Outlook**. The native Qt reader lays out mail without an embedded browser. It adapts tables, images and text to the available width. In a narrow pane, a single wide record can appear in groups with the headings above each value. Very wide tables can scroll horizontally.

Choose **Use original colors** for the sender’s palette or **Show simplified text** for larger text. Both are in **…** by default. The native reader supports a subset of HTML and CSS. Sender fonts, animations and external pictures can differ from Outlook. If a layout fails, **Read as text** opens a text version.

Long links displayed as literal Microsoft Safe Links may show the destination domain and **via Microsoft Safe Links**. Opening a link still uses the original Microsoft URL. **Select or copy text** keeps the full address. Review a link before opening it in the system browser. Save supported attachments to a new local file. Use Outlook for attached messages, unsupported items and server drafts.

**Compose** starts or resumes a new draft for the current sender. **From** switches between senders and their separate new drafts. Replies and forwards use the account that received the original. Add Cc or Bcc, attach files, and choose a signature. Set defaults in **Settings → Signatures**. Select **Reply** on the bottom bar to write inline. Choose **Expand** to continue in the editor or press **R** while reading to open the editor directly.

The same formatting toolbar appears in quick replies and the full composer. Select text or choose a style before typing. Press Enter twice to leave a list. **Ctrl+K** adds or edits a link. Paste keeps supported text styles, lists and links, with embedded pictures omitted. Use **Ctrl+Shift+V** to paste plain text. Letter saves these styles in the local draft and sends HTML with explicit line breaks for paragraphs and signatures.

In a reply, click the **To** field to add another address after the original recipients. The gray example disappears when you type. It is never saved with the message.

**Drafts → Local drafts** lists saved messages, replies, replies to all and forwards. Drafts stay on this PC. Letter retains Windows-protected copies of attached files across restarts. Microsoft accounts support up to ten attachments totaling 150 MB in Letter. Your mailbox or recipient can impose a lower message-size limit. Supported incoming files can be saved up to 150 MB each. Sample mail retains a 2.5 MiB outgoing limit.

**Send** is the first step that can create an Outlook draft. Small messages go directly to Microsoft. When attachments total more than 2.5 MiB, Letter creates a temporary Outlook draft, uploads the files and submits it once. Large files use [Microsoft Graph upload sessions](https://learn.microsoft.com/en-us/graph/outlook-large-attachments). **Cancel upload** stops preparation before submission. Letter keeps the local draft on failure and attempts to remove its unsent temporary draft. An interrupted connection can leave a copy in Outlook Drafts.

Microsoft acceptance does not guarantee delivery. If a send result is uncertain, check Sent Items before trying again. If **Send & archive** sends successfully but the move fails, only the move needs attention.

## Keyboard and tray

| Keys | Action |
| --- | --- |
| Ctrl+N | Compose or resume |
| Ctrl+A | Select loaded rows in the list, or all text in the reader or a text field |
| Ctrl+C | Copy selected text |
| Shift+↑ / ↓ | Extend a range in the message list |
| Ctrl+F or / | Focus search |
| Ctrl+Shift+F | Search options |
| Ctrl+Z | Undo the last move, archive or delete while Undo is available |
| V, C | Toggle the reading pane or list density |
| J / K or ↓ / ↑ | Next or previous message |
| Enter, Esc | Open or expand, then step back |
| A or E, Delete, M | Archive or return to Inbox, move to Deleted Items, choose a folder |
| P, U, F | Pin, change read status, flag |
| Shift+U | Toggle the unread filter |
| R, Shift+R, Shift+F | Reply, reply all, forward |
| Ctrl+B, Ctrl+I, Ctrl+U, Ctrl+Shift+X | Bold, italic, underline, strikethrough |
| Ctrl+Shift+8, Ctrl+Shift+7 | Bulleted list, numbered list |
| Ctrl+K, Ctrl+\\ | Insert or edit a link, clear formatting |
| Ctrl+Shift+V | Paste as plain text |
| Ctrl+Z, Ctrl+Y | Undo or redo an edit while writing |
| Ctrl+O, Ctrl+S | Attach files, save and close the draft |
| Ctrl+Enter, Ctrl+Shift+Enter | Send, send and archive while replying |
| F5 or Ctrl+R | Refresh |
| Ctrl+comma | Settings |
| Ctrl+Q | Quit Letter |

Close or minimize to keep the app in the Windows tray. Click the tray icon or launch the shortcut again to restore it. Right-click for Open, Compose, Refresh and Quit. `Letter.exe --tray` starts hidden. The installer leaves Windows startup alone.

## Message privacy

Click the shield beside the sender or choose **More actions → Message privacy**. Ordinary messages have no extra prompts. An amber shield highlights details worth checking. These checks run locally and can miss threats or flag legitimate mail.

- Click a sender warning to inspect the From and Reply-To addresses. Letter checks for misleading names, lookalike domains and replies going to another domain.
- Hover over a link to see the destination domain. The existing link preview highlights mismatched text, lookalike domains and unencrypted HTTP. For Microsoft Safe Links, Letter can show the embedded destination and opens the original protected link. Letter does not contact a site to preview links.
- Hover over **Caution** on an attachment to see why it was flagged. Checks include scripts, shortcuts, executable files, macro-enabled documents, disguised names and double extensions. Letter saves files without opening them. Windows Attachment Manager applies the configured Windows security checks. The destination must support Windows security markings. A blocked or failed check prevents the file from being saved at that destination.

## Image loading and local storage

- Rust runs the Slint interface. A Qt Gui worker draws mail. The .NET 10 mailbox component runs in-process using the existing MSAL, Graph and protected storage code. It keeps its profile under `%LOCALAPPDATA%\LetterHybrid`.
- The reader has no script engine or network URL loader. It accepts restricted drawing instructions and local raster images. Embedded pictures and text appear independently of external requests.
- **VPN by default.** You can read the message while images load. Letter requests up to 20 eligible external images in the background through the verified ExpressVPN worker at `C:\Letter\Letter.Images.exe`. If the worker or tunnel is unavailable, images pause. A failed VPN request never triggers a direct request.
- The picture icon opens the image menu. If the button is hidden, choose **… → Image options**. The menu shows the current route, **Retry via VPN** when available, and sender controls. **Load images directly this time** downloads missing pictures directly for this message only. If the VPN already loaded every picture, this requests fresh copies directly. Changing the layout or theme keeps the choice. Opening another message ends it, even if the sender is the same. Reopening the first message uses the VPN again.
- **Always load images from this sender** enables direct downloads now and for future mail from that exact From address in this receiving account. Use **Use VPN for this sender** or remove the address under **Settings → Images** to undo it. Sender addresses can be forged. Letter pauses automatic direct loading for messages with sender, link or attachment warnings.
- Both routes skip suspected tracking pixels before download. The shield counts distinct blocked URLs in the displayed message.
- **Settings → Images → Allow external images** controls all accounts, including saved senders. Turn it off to block every external picture request. Sample mail stays offline.
- Both direct choices bind the image connection to a physical network adapter. Windows still handles DNS. If the adapter is unavailable or a VPN policy blocks direct traffic, the request fails without switching routes. Direct requests may reveal your IP address. A unique link can identify an email opening on either route. Letter skips known tiny images, redirects, local destinations and unsupported content. Access checks at the image server can still prevent some pictures from loading.
- VPN images can be reused in memory for up to 15 minutes within the same account, message and tunnel session. Direct downloads stay in the current view. Switching messages cancels outstanding work. Neither path writes a remote image cache to disk.
- Microsoft sign-in, mail synchronization, public release checks and the browser you explicitly open use normal system networking.

## Updates and maintenance

The Settings header shows the running version on every tab.

With a connected account, Letter checks for signed updates on the `master` branch at startup and every six hours while running, including in the tray. The sidebar shows a dismissible notice when one is available. You can check manually in **Settings → Updates**, including when using sample mail.

Select **Download update** and then **Restart and update** when convenient. Letter verifies the package before offering to restart. If the new program exits at launch, the installer attempts to restore the previous directory. Your profile stays outside the program directory.

See [development and verification](DEVELOPMENT.md) for build instructions, test coverage and release packaging.
