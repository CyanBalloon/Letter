using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Encodings.Web;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Identity.Client;

namespace Letter;

internal record Request(long N, string Op, string Account = "", string Folder = "", string Key = "", string Destination = "", string Query = "",
    string Next = "", int Width = 560, bool Dark = true, string Client = "", bool? Read = null, bool? Flag = null, bool Cached = false,
    Draft? Draft = null, string[]? Files = null, int Index = -1, string Path = "", bool? Compact = null,
    JsonObject? Options = null, string Mode = "new", int Depth = 1, string Filter = "All", string[]? Ids = null, bool Discover = true,
    bool Images = true, string Display = "formatted", int Size = 18, bool Serif = false, bool Quotes = false, bool Archive = false, string Source = "", string Anchor = "", bool AnchorPinned = false,
    string ImageAction = "", SearchOptions? Criteria = null, string SentFolder = "", string DraftFolder = "");

internal sealed record Draft(string Mode, string Original, string To, string Cc, string Bcc, string Subject, string Text, string ReplyAddress = "", StoredUpload[]? Attachments = null, string Signature = "", bool HadFiles = false, string Folder = "", StoredUpload[]? ProtectedFiles = null, ComposeFormat? Formatting = null, string ExtraTo = "");
internal sealed record StoredUpload(string Id, long Size, Upload File, bool Local = false);
internal sealed record Prefs(bool Dark = true, bool Compact = true, string Preferred = "", JsonObject? Options = null,
    Dictionary<string, string[]>? ImageSenders = null, Dictionary<string, string[]>? DirectImageSenders = null);
internal sealed record Loaded(string Account, LetterBody Body, Dictionary<string, string> Pictures, string State,
    string[]? Attempted = null, object? Tunnel = null, string Route = "vpn", bool HasRemote = false, bool Caution = false,
    bool RefreshDirect = false);

internal sealed partial class MailEngine
{
    readonly HttpClient http;
    readonly IAccounts auth;
    readonly Vault vault;
    readonly IImageSource images;
    readonly IImageSource? direct;
    readonly PictureMemory pictureMemory = new();
    readonly MessageCursors cursors = new();
    readonly CancellationTokenSource lifetime = new();
    readonly object gate = new();
    CancellationTokenSource? reader, listing;
    readonly Dictionary<string,CancellationTokenSource> previews = new();
    readonly Dictionary<string,CancellationTokenSource> preferenceSync = new();
    Loaded? current;
    HybridUpdates? releases;
    Prefs settings;
    readonly bool samples;
    bool Demo => samples && auth.Profiles.Accounts.Length == 0;
    Profiles Group => Demo ? new(auth.Profiles.ClientId, SampleMailbox.Identities) : auth.Profiles;
    string Alias(Account a) => Demo ? SampleMailbox.Alias(a) : auth.Alias(a);
    readonly Dictionary<string, SampleMailbox> examples = new();
    int sending, connecting;
    long saved = 0;
    readonly HashSet<long> submitted = new();
    readonly Dictionary<string, (string Owner, StoredUpload Item)> staged = new();
    long editing = 0;
    internal static readonly JsonSerializerOptions Json = new(Wire.Json) { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    internal MailEngine(HttpClient http, IAccounts auth, Vault vault, IImageSource images, bool samples = false, IImageSource? direct = null)
    {
        this.samples = samples; this.http = http; this.auth = auth; this.vault = vault; this.images = images; this.direct = direct;
        var previous = vault.Load<Prefs>("preferences");
        settings = previous ?? new();
        if (settings.Options == null)
        {
            var old = auth is MicrosoftAccounts ? Workspace.Original(Local.Original) : null;
            var options = Workspace.Import(settings, auth.Profiles, old, previous != null);
            foreach (var profile in auth.Profiles.Accounts) new DraftShelf(vault, profile.Id).Import(old);
            settings = settings with { Options = options, Compact = (bool?)options["singleLine"] ?? settings.Compact };
            if (auth is MicrosoftAccounts)
            {
                vault.Save("preferences", settings);
                foreach (var profile in auth.Profiles.Accounts) new DraftShelf(vault, profile.Id).RetireLegacy();
            }
        }
        if (Demo) SampleMailbox.Prepare(settings.Options!);
        foreach (var account in Group.Accounts) new DraftShelf(vault,account.Id).Sweep();
    }
    internal static MailEngine Create()
    {
        var http = Local.MailHttp();
        var vault = Local.Hybrid;
        return new(http, new MicrosoftAccounts(vault, Local.Original, http), vault, new PrivateImages(), true, new DirectImages());
    }
    static string Field(string s, int limit = 512) => MailDocument.Clean(s, limit);
    static string Initials(string name)
    {
        var parts = name.Split([' ', '@', '.'], StringSplitOptions.RemoveEmptyEntries);
        return string.Concat(parts.Take(2).Select(p => System.Globalization.StringInfo.GetNextTextElement(p))).ToUpperInvariant();
    }
    Account Known(string id) => Group.Accounts.FirstOrDefault(a => a.Id == id) ?? throw new LetterException("Choose a connected account.", "auth");
    async Task<IMailbox> Box(string id, CancellationToken ct)
    {
        var profile = Known(id);
        if (Demo)
        {
            lock (gate)
            {
                if (!examples.TryGetValue(id, out var sample)) examples[id] = sample = new SampleMailbox(profile, vault);
                return sample;
            }
        }
        var access = await auth.Access(id, ct);
        return new GraphMailbox(http, access, ct, id, cursors);
    }
    object Start()
    {
        var group = Group;
        var preferred = settings.Preferred;
        if (!group.Accounts.Any(a => a.Id == preferred)) preferred = auth.Preferred;
        if (!group.Accounts.Any(a => a.Id == preferred)) preferred = group.Accounts.FirstOrDefault()?.Id ?? "";
        return new
        {
            preferred,
            demo = Demo,
            updated = samples && auth is MicrosoftAccounts ? HybridInstaller.Result(HybridUpdates.Cache, HybridUpdates.Current) : "",
            hasClient = Guid.TryParse(group.ClientId, out _),
            settings.Dark,
            settings.Compact,
            options = settings.Options,
            systemDark = Workspace.SystemDark(),
            version = typeof(MailEngine).Assembly.GetName().Version!.ToString(3),
            vpn = images.Available,
            accounts = group.Accounts.Select(a => new
            {
                id = a.Id,
                imageSenders = ImageSenders(a.Id),
                directSenders = DirectSenders(a.Id),
                address = Field(a.Address),
                name = Field(Alias(a), 92),
                initials = Initials(Alias(a))
            }).ToArray()
        };
    }
    static object Preview(Item m, string? role = null)
    {
        var from = role is "sentitems" or "drafts" ? m.To.FirstOrDefault() ?? m.From : m.From;
        string sender = Field(string.IsNullOrWhiteSpace(from.Name) ? from.Address : from.Name);
        if (sender.Length == 0) sender = "Unknown sender";
        bool valid = DateTimeOffset.TryParse(m.Date, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var parsed);
        var date = parsed.LocalDateTime;
        var now = DateTime.Now;
        string group = date.Date == now.Date ? "Today" : date.Date == now.Date.AddDays(-1) ? "Yesterday" : date.Date >= now.Date.AddDays(-6) ? "This week" : date.ToString("MMMM yyyy");
        return new
        {
            id = m.Id,
            subject = Field(string.IsNullOrWhiteSpace(m.Subject) ? "(No subject)" : m.Subject, 1600),
            sender,
            address = Field(from.Address),
            initials = Initials(sender),
            m.Read,
            m.Flagged,
            m.HasFiles,
            m.IsDraft,
            folder = m.Folder,
            sort = valid ? parsed.ToUnixTimeMilliseconds() : 0,
            fullDate = valid ? date.ToString("f") : "",
            preview = Field(m.Preview, 440),
            group = valid ? group : "Earlier",
            date = !valid ? "" : date.ToString(date.Date == now.Date ? "HH:mm" : date.Year == now.Year ? "MMM d" : "d MMM yy"),
            stamp = valid ? date.ToString(date.Year == now.Year ? "MMM d, HH:mm" : "MMM d yyyy") : ""
        };
    }
    // Only display-safe projection crosses the ABI. The document string is
    // structured drawing data, never assigned to a WebView or HTML importer.
    object View(Loaded loaded, MailDocument doc, string status)
    {
        var b = loaded.Body;
        string reply = b.ReplyTo.Length == 0 ? b.Item.From.Address : string.Join(", ", b.ReplyTo.Select(a => a.Address));
        var copies = string.Join(", ", b.Cc.Select(a => a.Address));
        var self = Known(loaded.Account).Address;
        var all = new[] { reply }.Concat(b.Item.To.Concat(b.Cc).Select(a => a.Address)).SelectMany(x => x.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)).Where(x => !x.Equals(self, StringComparison.OrdinalIgnoreCase)).Distinct(StringComparer.OrdinalIgnoreCase);
        var webLink = IsOutlook(b.WebLink) ? b.WebLink : "";
        var tos = string.Join(", ", b.Item.To.Select(a => a.Address));
        return new
        {
            item = Preview(b.Item),
            reply = Field(reply, 16384),
            replyAll = Field(string.Join(", ", all), 16384),
            webLink,
            formatted = !string.IsNullOrEmpty(b.Html),
            recipients = Field(tos, 16384),
            copies = Field(copies, 16384),
            doc.HasQuotes,
            text = doc.Text,
            scene = doc.Scene(),
            links = doc.Links,
            doc.LinkHints,
            doc.LinkAlerts,
            doc.BlockedTrackers,
            senderWarning = doc.Sender.Sender,
            replyWarning = doc.Sender.Reply,
            loaded.Caution,
            remote = doc.Remote.Length,
            imageRoute = loaded.Route,
            imageSender = SenderForImages(loaded),
            canLoadDirect = !Demo && direct != null && loaded.HasRemote && loaded.State != "disabled",
            received = loaded.Pictures.Keys.Count(doc.Remote.Contains),
            status,
            doc.Truncated,
            b.MissingFiles,
            files = b.Files.Select(AttachmentSafety.Describe).ToArray()
        };
    }
    static bool IsOutlook(string? link)
    {
        if (link == null || !MailPictures.Allowed(link)) return false;
        var host = new Uri(link).IdnHost.ToLowerInvariant();
        return host is "outlook.live.com" or "outlook.office.com" or "outlook.office365.com" or "outlook.office365.us" or "outlook.cloud.microsoft";
    }
    async Task Open(Request r, CancellationToken ct, Action<string, object> deliver)
    {
        Known(r.Account);
        Loaded? loaded;
        lock (gate) loaded = r.Cached && SameView(current, r) ? current : null;
        if (r.ImageAction != "" && loaded == null) throw new LetterException("Open the message again to load images.");
        if (loaded == null)
        {
            var box = await Box(r.Account, ct);
            var body = await box.Read(r.Key);
            if (body.Item.Id != r.Key) throw new LetterException("This message could not be identified.");
            if (body.Item.Folder != r.Folder) { deliver("read", new { moved = true, destination = body.Item.Folder }); return; }
            loaded = new Loaded(r.Account, body, new(), "pending");
        }
        ct.ThrowIfCancellationRequested();
        var doc = new MailDocument(loaded.Body, r.Dark, r.Width, r.Display, r.Size, r.Serif, r.Quotes, Known(r.Account).Address);
        // A view change must never weaken an earlier warning and enable automatic direct requests.
        if (doc.Sender.Flagged || doc.LinkAlerts != 0 || loaded.Body.Files.Any(file => AttachmentSafety.Warning(file) != ""))
            loaded = loaded with { Caution = true };
        var urls = doc.Remote;
        lock (gate)
        {
            ct.ThrowIfCancellationRequested();
            current = loaded = ChooseImages(loaded, r, urls);
        }
        if (loaded.Pictures.Count > 0) doc.Add(loaded.Pictures);
        bool need = urls.Length != 0 && loaded.State == "pending";
        string status = urls.Length == 0 ? "none" : loaded.State;
        // Always publish the body before starting any network request for images.
        deliver("read", View(loaded, doc, status));
        if (!need) return;
        ct.ThrowIfCancellationRequested();
        bool viaVpn = loaded.Route == "vpn";
        var source = viaVpn ? images : direct!;
        var session = source.Connection;
        var cached = viaVpn ? pictureMemory.Get(r.Account, r.Key, urls, session) : loaded.RefreshDirect ? new() :
            loaded.Pictures.Where(pair => urls.Contains(pair.Key)).ToDictionary();
        var missing = urls.Where(url => !cached.ContainsKey(url)).ToArray();
        if (cached.Count > 0 && missing.Length > 0)
        {
            var preview = loaded with { Pictures = cached, Tunnel = viaVpn ? session : null };
            lock (gate) { ct.ThrowIfCancellationRequested(); current = preview; }
            doc.Add(cached); deliver("progress", View(preview, doc, "pending"));
        }
        PictureBatch batch;
        try
        {
            batch = missing.Length == 0 ? new(cached, "ok") : await source.Retrieve(missing, ct, partial =>
            {
                ct.ThrowIfCancellationRequested();
                if (session == null || !session.Equals(source.Connection)) return;
                var shown = Images.Combine(cached, partial);
                if (loaded.RefreshDirect) shown = Images.Combine(shown, loaded.Pictures);
                var progressive = loaded with { Pictures = shown, Tunnel = viaVpn ? session : null };
                lock (gate) { ct.ThrowIfCancellationRequested(); current = progressive; }
                doc.Add(shown); deliver("progress", View(progressive, doc, "pending"));
            });
        }
        catch (Exception) when (!ct.IsCancellationRequested) { batch = new([], "error"); }
        ct.ThrowIfCancellationRequested();
        if (batch.State is "ok" or "partial")
        {
            var after = source.Connection;
            if (session == null || !session.Equals(after)) batch = new([], "offline");
            else
            {
                if (missing.Length > 0)
                {
                    var combined = Images.Combine(cached, batch.Images);
                    batch = new(combined, combined.Count == urls.Length ? "ok" : "partial");
                }
                if (viaVpn) pictureMemory.Put(r.Account, r.Key, session, batch.Images);
            }
        }
        else batch = !viaVpn && cached.Count != 0 ? new(cached, "partial") : new([], batch.State);
        // Keep the visible image if its explicitly requested replacement failed.
        // These pixels stay in this view and never go back into the VPN cache.
        if (loaded.RefreshDirect && batch.State != "ok")
            batch = new(Images.Combine(batch.Images, loaded.Pictures), "retained");
        // Do not leave a partial delivery in the scene after a disconnect.
        doc.Add(batch.Images);
        loaded = loaded with { Pictures = batch.Images, State = batch.State, Attempted = urls,
            RefreshDirect = batch.State == "retained", Tunnel = viaVpn && batch.Images.Count > 0 ? session : null };
        lock (gate) { ct.ThrowIfCancellationRequested(); current = loaded; }
        deliver("pictures", View(loaded, doc, batch.State));
    }

    static object FileDetails(StoredUpload file) => new { id = file.Id, name = Field(file.File.Name, 200), size = file.Size };
    StoredUpload[] SelectedFiles(Request request)
    {
        lock (gate)
        {
            string[] ids = request.Files ?? [];
            if (ids.Length > 10 || ids.Distinct().Count() != ids.Length) throw new LetterException("Select up to ten distinct files.");
            return ids.Select(id => staged.TryGetValue(id, out var entry) && entry.Owner == request.Account
               ? entry.Item : throw new LetterException("Reattach the selected files.")).ToArray();
        }
    }
    Draft FromEditor(Request request)
    {
        var draft = request.Draft ?? throw new LetterException("No draft to save.");
        return draft with { Attachments = SelectedFiles(request), ProtectedFiles = null };
    }
    void ForgetFiles(string account)
    {
        foreach (var pair in staged.Where(e => e.Value.Owner == account).ToArray()) staged.Remove(pair.Key);
    }
    void Persist(Request r, Draft? draft)
    {
        Known(r.Account);
        lock (gate)
        {
            if (r.N < saved) return;
            var key = draft ?? r.Draft;
            new DraftShelf(vault, r.Account).Store(key?.Mode ?? r.Mode, key?.Original ?? r.Key, draft);
            saved = r.N;
            if (draft == null)
            {
                new DraftShelf(vault,r.Account).Release(staged.Values.Where(e=>e.Owner==r.Account).Select(e=>e.Item));
                ForgetFiles(r.Account);
            }
        }
    }
    static string[] Addresses(string s)
    {
        if (s.Length > 16384 || s.Any(char.IsControl)) throw new LetterException("Check the recipient addresses.");
        var entries = s.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (entries.Length > 100) throw new LetterException("Use 100 recipients or fewer.");
        return entries;
    }
    static void LocalFile(string path)
    {
        if (!Path.IsPathFullyQualified(path) || path.Length > 2000 || path.StartsWith('\\') || path.StartsWith('/') || path[1] != ':' ||
           path[2..].Contains(':') || new DriveInfo(Path.GetPathRoot(path)!).DriveType is not (DriveType.Fixed or DriveType.Removable))
            throw new LetterException("Choose a file on this computer.");
    }
    async Task<StoredUpload> Attach(Request r, CancellationToken ct)
    {
        Known(r.Account);
        var selected = SelectedFiles(r);
        if (selected.Length >= 10) throw new LetterException("Use ten attachments or fewer.");
        LocalFile(r.Path);
        var path = Path.GetFullPath(r.Path);
        var name = Path.GetFileName(path);
        if (name != Field(name, 255) || name.Length == 0) throw new LetterException("Rename the file before attaching it.");
        using var stream = File.OpenRead(path);
        long budget = (Demo ? LocalAttachments.DirectLimit : LocalAttachments.Limit) - selected.Sum(f => f.Size);
        if (stream.Length <= 0 || stream.Length > budget) throw new LetterException(Demo ?
            "Sample mail allows up to 2.5 MiB. Connect Microsoft mail for larger files." :
            "Choose nonempty attachments totaling up to 150 MB.");
        var shelf = new DraftShelf(vault,r.Account);
        var item = await shelf.Payloads.Capture(stream,name,ct);
        lock (gate)
        {
            if (r.N < editing || ct.IsCancellationRequested)
            {
                shelf.Payloads.Remove(item);
                throw new LetterException("The editor has changed.");
            }
            shelf.Release(staged.Values.Where(e => e.Owner == r.Account && !selected.Any(f => f.Id == e.Item.Id)).Select(e=>e.Item));
            ForgetFiles(r.Account);
            foreach (var file in selected.Append(item)) staged[file.Id] = (r.Account, file);
        }
        return item;
    }
    async Task SaveAttachment(Request r, CancellationToken ct)
    {
        Loaded? mail;
        lock (gate) mail = current;
        if (mail == null || mail.Account != r.Account || mail.Body.Item.Id != r.Key || (uint)r.Index >= mail.Body.Files.Length)
            throw new LetterException("Select the email again to save this attachment.");
        var file = mail.Body.Files[r.Index];
        if (!file.CanSave || file.Size is < 0 or > AttachmentSafety.Limit) throw new LetterException("This attachment cannot be saved here.");
        LocalFile(r.Path);
        var box = await Box(r.Account, ct);
        await box.SaveFile(r.Key,file,r.Path,ct);
    }
    async Task Dispatch(Request r, CancellationToken ct, Action<string, object> ok)
    {
        switch (r.Op)
        {
            case "boot": ok(r.Op, Start()); return;
            case "checkUpdate":
            case "localUpdate":
            case "stageUpdate":
            case "installUpdate":
                {
                    if (auth is not MicrosoftAccounts || Demo && r.Key == "startup")
                    {
                        ok(r.Op, new UpdateInfo("Automatic checks are off for sample and test mail.")); return;
                    }
                    if (r.Op == "installUpdate" && (Volatile.Read(ref sending) != 0 || Volatile.Read(ref connecting) != 0))
                        throw new LetterException("Finish sending or signing in before restarting.", "update");
                    releases ??= HybridUpdates.ForInstalledApp();
                    ok(r.Op, await releases.Execute(r.Op, r.Key, ct)); return;
                }
            case "health":
                {
                    var session = images.Connection;
                    bool changed;
                    lock (gate) changed = current?.Tunnel is { } prior && !prior.Equals(session);
                    if (changed || session == null) pictureMemory.Clear();
                    ok(r.Op, new { vpn = session != null, tunnelChanged = changed, systemDark = Workspace.SystemDark() }); return;
                }
            case "imageRule":
                ok(r.Op, ChangeImageRule(r));
                return;
            case "syncSettings":
                {
                    if (Demo) throw new LetterException("Sample mail stays offline.","sync");
                    JsonObject snapshot;
                    lock (gate)
                    {
                        if (!DeviceSync.Enabled(settings.Options,r.Account)) throw new LetterException("Sync is off.","sync");
                        snapshot = (JsonObject)settings.Options!.DeepClone();
                    }
                    var box = (GraphMailbox)await Box(r.Account,ct);
                    var merged = await DeviceSync.Exchange(box,r.Account,snapshot,ct);
                    ct.ThrowIfCancellationRequested();
                    ok(r.Op,new { options=merged,time=DateTime.Now.ToString("t") });
                    return;
                }
            case "prefs":
                if (!string.IsNullOrEmpty(r.Account)) Known(r.Account);
                lock (gate)
                {
                    settings = settings with { Dark = r.Dark, Compact = r.Compact ?? settings.Compact, Preferred = r.Account, Options = r.Options ?? settings.Options };
                    if ((bool?)settings.Options?["privatePictures"] == false)
                    {
                        pictureMemory.Clear();
                        if (current != null) ResetImageAccess();
                    }
                    foreach (var (owner, operation) in preferenceSync)
                        if (!DeviceSync.Enabled(settings.Options,owner)) operation.Cancel();
                    vault.Save("preferences", settings);
                }
                return;
            case "connect":
                {
                    if (Interlocked.Exchange(ref connecting, 1) != 0) throw new LetterException("Sign-in is already open.");
                    try
                    {
                        if (r.Account != "") Known(r.Account);
                        bool wasDemo = Demo;
                        var a = await auth.Connect(r.Client, r.Account, ct);
                        lock (gate)
                        {
                            if (wasDemo && !Demo)
                            {
                                var live = (JsonObject)settings.Options!.DeepClone();
                                foreach (var sample in SampleMailbox.Identities) Workspace.Remove(live, sample.Id);
                                settings = settings with { Options = live };
                                examples.Clear();
                            }
                            settings = settings with { Preferred = a.Id }; vault.Save("preferences", settings);
                        }
                        ok(r.Op, Start());
                    }
                    finally { Volatile.Write(ref connecting, 0); }
                    return;
                }
            case "cancelLogin": auth.Cancel(); return;
            case "disconnect":
                {
                    if (Demo) throw new LetterException("Sample accounts stay offline.");
                    Known(r.Account);
                    if (Volatile.Read(ref sending) != 0 || Volatile.Read(ref connecting) != 0)
                        throw new LetterException("Finish signing in or sending before disconnecting.");
                    lock (gate) preferenceSync.GetValueOrDefault(r.Account)?.Cancel();
                    await auth.Disconnect(r.Account, ct);
                    cursors.Forget(r.Account); pictureMemory.Clear(r.Account);
                    lock (gate)
                    {
                        reader?.Cancel(); current = null; listing?.Cancel();
                        ForgetFiles(r.Account);
                        settings = WithImageSenders(r.Account, [], []);
                        if (settings.Preferred == r.Account) settings = settings with { Preferred = "" };
                    }
                    bool cleared = true;
                    try
                    {
                        lock (gate)
                        {
                            var clean = (JsonObject)settings.Options!.DeepClone();
                            Workspace.Remove(clean, r.Account); settings = settings with { Options = clean }; vault.Save("preferences", settings);
                        }
                        new DraftShelf(vault, r.Account).Clear();
                    }
                    catch { cleared = false; }
                    if (Demo) SampleMailbox.Prepare(settings.Options!);
                    ok(r.Op, new { profile = Start(), cleared }); return;
                }
            case "folders":
                {
                    var box = await Box(r.Account, ct);
                    var folders = await box.Folders();
                    ok(r.Op, new { folders = folders.Select(f => f with { Name = Field(f.Name, 250) }).ToArray(), vpn = images.Available });
                    return;
                }
            case "searchPreview":
                {
                    var query = MailQuery.From(r);
                    if (!query.Wide || query.Scope != "all") throw new LetterException("Enter a search first.");
                    var page = await (await Box(r.Account, ct)).Search(r.Folder, query, null);
                    ok(r.Op, new { count = page.Items.Length, more = !string.IsNullOrEmpty(page.Next) });
                    return;
                }
            case "list":
            case "more":
            case "poll":
                await LoadPages(r, ct, ok); return;
            case "pins":
                {
                    var box = await Box(r.Account, ct);
                    var page = await box.MessagePins(r.Folder, r.Ids ?? [], r.Discover);
                    ok(r.Op, new { saved = page.Saved.Select(m => Preview(m, r.Key)).ToArray(), outlook = page.Outlook?.Select(m => Preview(m, r.Key)).ToArray(), page.Missing, page.Partial }); return;
                }
            case "read": await Open(r, ct, ok); return;
            case "resetReader": return;
            case "update":
                {
                    var box = await Box(r.Account, ct);
                    await box.Update(r.Key, r.Read, r.Flag);
                    ok(r.Op, new { r.Key, r.Read, r.Flag }); return;
                }
            case "report":
                {
                    if (string.IsNullOrEmpty(r.Source) || string.IsNullOrEmpty(r.Destination) || r.Source == r.Destination ||
                        r.Mode is not ("junk" or "notJunk" or "restore"))
                        throw new LetterException("Choose a message and a valid junk action.");
                    var box = await Box(r.Account, ct);
                    var result = await box.Report(r.Key, r.Source, r.Destination, r.Mode);
                    ok(r.Op, new { r.Key, destination = result.Folder, id = result.Id });
                    return;
                }
            case "move":
                {
                    var source = r.Source == "" ? r.Folder : r.Source;
                    if (r.Destination == source) throw new LetterException("This message is already there.");
                    var box = await Box(r.Account, ct);
                    var dest = await box.Move(r.Key, source, r.Destination);
                    ok(r.Op, new { r.Key, destination = dest.Folder, id = dest.Id }); return;
                }
            case "download":
                await SaveAttachment(r, ct); ok(r.Op, new { }); return;
            case "attach":
                {
                    var file = await Attach(r, ct);
                    ok(r.Op, FileDetails(file)); return;
                }
            case "drafts": Known(r.Account); ok(r.Op, new { items = new DraftShelf(vault, r.Account).List() }); return;
            case "loadDraft":
                {
                    Known(r.Account);
                    var shelf = new DraftShelf(vault, r.Account);
                    var d = shelf.Load(r.Mode, r.Key);
                    if (d is { Mode: not "new" } && (d.Folder.Length == 0 || string.IsNullOrEmpty(d.ReplyAddress) && d.Mode != "forward"))
                    {
                        var original = await (await Box(r.Account, ct)).Read(d.Original);
                        var to = string.Join(", ", original.ReplyTo.Length > 0 ? original.ReplyTo.Select(a => a.Address) : [original.Item.From.Address]);
                        if (d.Mode == "replyAll")
                        {
                            var own = Known(r.Account).Address;
                            to = string.Join(", ", new[] { to }.Concat(original.Item.To.Concat(original.Cc).Select(c => c.Address)).Where(a => !a.Equals(own, StringComparison.OrdinalIgnoreCase)).Distinct(StringComparer.OrdinalIgnoreCase));
                        }
                        d = d with { Subject = (d.Mode == "forward" ? "Fw: " : "Re: ") + original.Item.Subject, Folder = original.Item.Folder, ReplyAddress = to, To = d.Mode == "forward" ? d.To : to };
                    }
                    lock (gate)
                    {
                        var files = d?.Attachments ?? [];
                        if (r.N > editing)
                        {
                            editing = r.N;
                            foreach (var group in staged.Values.GroupBy(e=>e.Owner))
                                new DraftShelf(vault,group.Key).Release(group.Select(e=>e.Item));
                            staged.Clear();
                            foreach (var file in files) staged[file.Id] = (r.Account, file);
                        }
                        ok(r.Op, new { draft = d == null ? null : d with { Attachments = null }, files = files.Select(FileDetails).ToArray() });
                    }
                    return;
                }
            case "draft":
            case "saveDraft":
            case "discard":
                {
                    Persist(r, r.Op == "discard" ? null : FromEditor(r));
                    ok(r.Op, new { }); return;
                }
            case "cancelUpload": CancelTransfer(r); return;
            case "send":
                {
                    Known(r.Account);
                    if (Interlocked.Exchange(ref sending, 1) != 0) throw new LetterException("A message is already being sent.");
                    try
                    {
                        lock (gate) if (r.N <= 0 || !submitted.Add(r.N)) throw new LetterException("This send request was already processed.");
                        var d = FromEditor(r);
                        if (d.Mode is not ("new" or "reply" or "replyAll" or "forward")) throw new LetterException("Choose a sending mode.");
                        if (d.Subject.Length > 998 || d.Subject.Any(char.IsControl)) throw new LetterException("Check the subject line.");
                        if (d.Text.Length > 500000) throw new LetterException("The message is too large to send.");
                        if (string.IsNullOrWhiteSpace(d.Text) && r.Files is not { Length: > 0 } && d.Mode != "forward") throw new LetterException("Write a message or attach a file.");
                        if (d.Mode != "new" && string.IsNullOrEmpty(d.Original)) throw new LetterException("Choose the original message.");
                        if (d.HadFiles && r.Files is not { Length: > 0 }) throw new LetterException("Reattach the missing files or choose to continue without them.");
                        bool replying = d.Mode is "reply" or "replyAll";
                        if (r.Archive && (!replying || string.IsNullOrEmpty(d.Folder) || string.IsNullOrEmpty(r.Destination) || r.Destination == d.Folder)) throw new LetterException("Archive is unavailable for this message.");
                        if (replying && (string.IsNullOrWhiteSpace(d.ReplyAddress) || d.To.Trim() != d.ReplyAddress))
                            throw new LetterException("Select the original reply address.");
                        Persist(r, d);
                        var sign = Workspace.Signature(settings.Options!, r.Account, d.Signature);
                        var text = sign.Length == 0 ? d.Text : string.Join("\n\n", new[] { d.Text.TrimEnd(), sign }.Where(v => v.Length > 0));
                        // Keep Graph's default reply addressing unless the user explicitly
                        // adds a recipient. Never replace the original reply-to address.
                        var recipients = replying && Addresses(d.ExtraTo).Length == 0
                            ? [] : Addresses(replying ? d.To + ", " + d.ExtraTo : d.To);
                        var outgoing = new Outgoing(d.Mode, d.Original, d.Subject, text, recipients, Addresses(d.Cc), Addresses(d.Bcc), [])
                        {
                            FormattedBody = ComposeHtml.Build(d.Text, d.Formatting, sign)
                        };
                        var box = await Submit(r,d,outgoing,ct,ok);
                        bool cleared = true;
                        try { Persist(r, null); } catch { cleared = false; }
                        // A successful submission is final even if filing the original then fails.
                        Moved? moved = null;
                        if (r.Archive) try { moved = await box.Move(d.Original, d.Folder, r.Destination); } catch (Exception) { }
                        ok(r.Op, new { cleared, archive = r.Archive, moved, original = d.Original, source = d.Folder });
                    }
                    finally { Interlocked.Exchange(ref sending, 0); }
                    return;
                }
            default: throw new LetterException("Unknown mailbox command.");
        }
    }

    static (string Code, string Text) Problem(Exception ex) => ex switch
    {
        LetterException l => (l.Code, l.Message),
        GraphError { Status: 401 } => ("auth", "Reconnect this Microsoft account from the account menu."),
        GraphError g when g.Status is 403 or 404 or 413 or 429 or >= 500 => ("mail", g.Message),
        GraphError g => ("mail", "Outlook could not complete the request (" + g.Status + ")."),
        MsalException => ("auth", "Microsoft sign-in needs attention. Reconnect this account."),
        HttpRequestException or OperationCanceledException => ("network", "Could not reach Microsoft. Check the connection and refresh."),
        IOException or UnauthorizedAccessException or CryptographicException => ("local", "Could not access a local file. Check the location and try again."),
        _ => ("error", "This operation could not finish. Please try again.")
    };
    // Scheduling is serialized by the native command queue. Cancellation
    // and publication share a lock, so a superseded view cannot repopulate.
    internal Task Post(Request r, Action<string> send)
    {
        var cts = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        cts.CancelAfter(r.Op switch
        {
            "send" or "download" => TimeSpan.FromMinutes(30),
            "connect" => TimeSpan.FromMinutes(6),
            "stageUpdate" => TimeSpan.FromSeconds(200),
            _ => TimeSpan.FromSeconds(105)
        });
        var ct = cts.Token;
        lock (gate)
        {
            if (r.Op is "read" or "resetReader")
            {
                reader?.Cancel(); reader = cts;
                if (!r.Cached || r.Op == "resetReader") current = null;
            }
            if (r.Op is "list" or "poll" or "more")
            {
                listing?.Cancel(); listing = cts;
                if (r.Op == "list")
                {
                    foreach (var active in previews.Values) active.Cancel();
                    previews.Clear();
                }
            }
            if (r.Op == "syncSettings")
            {
                preferenceSync.GetValueOrDefault(r.Account)?.Cancel();
                preferenceSync[r.Account] = cts;
            }
            if (r.Op == "searchPreview")
            {
                if (previews.TryGetValue(r.Account, out var prior)) prior.Cancel();
                previews[r.Account] = cts;
            }
        }
        bool Valid() => (r.Op != "searchPreview" || previews.GetValueOrDefault(r.Account) == cts) &&
            (r.Op is not ("read" or "resetReader") || reader == cts) && (r.Op is not ("list" or "poll" or "more") || listing == cts) && !lifetime.IsCancellationRequested;
        void Ok(string op, object value)
        {
            if (ct.IsCancellationRequested && r.Op is "read" or "list") return;
            var wire = JsonSerializer.Serialize(new { r.N, op, r.Account, r.Folder, r.Key, ok = true, value }, Json);
            lock (gate) if (Valid()) send(wire);
        }
        async Task Execute()
        {
            try { await Dispatch(r, ct, Ok); }
            catch (Exception ex)
            {
                var (code, message) = Problem(ex);
                lock (gate) if (Valid()) send(JsonSerializer.Serialize(new { r.N, r.Op, r.Account, r.Folder, r.Key, ok = false, code, message }, Json));
            }
            finally
            {
                lock (gate)
                {
                    if (reader == cts) reader = null;
                    if (listing == cts) listing = null;
                    if (r.Op == "searchPreview" && previews.GetValueOrDefault(r.Account) == cts) previews.Remove(r.Account);
                    if (r.Op == "syncSettings" && preferenceSync.GetValueOrDefault(r.Account) == cts) preferenceSync.Remove(r.Account);
                    cts.Dispose();
                }
            }
        }
        // Cheap persistence tasks keep their order even when the UI exits.
        if (r.Op is "prefs" or "imageRule" or "draft" or "saveDraft" or "discard" or "resetReader" or "cancelLogin" or "cancelUpload") return Execute();
        return Task.Run(Execute);
    }
    internal void Stop()
    {
        lock (gate) { lifetime.Cancel(); current = null; pictureMemory.Clear(); }
        auth.Cancel();
    }
}
