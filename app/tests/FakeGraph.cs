using System.Text.Json;
using System.Net;
using System.Net.Http.Json;
using System.Runtime.InteropServices;
using System.Runtime.CompilerServices;

namespace Letter;

internal sealed class MockUsers : IAccounts
{
    internal const string One = "account-A", Two = "account-B";
    public Profiles Profiles { get; private set; } = new(Guid.Empty.ToString(), [new(One, "alex@example.invalid", "Alex Reed"), new(Two, "studio@example.invalid", "Design Studio")]);
    public string Alias(Account a) => a.Id == One ? "Personal" : "Studio";
    public Task<string> Access(string id, CancellationToken ct) => Task.FromResult("sim-" + id);
    public Task<Account> Connect(string expected, CancellationToken ct) => Task.FromResult(Profiles.Accounts[0]);
    public Task Disconnect(string id, CancellationToken ct)
    {
        Profiles = Profiles with { Accounts = Profiles.Accounts.Where(a => a.Id != id).ToArray() };
        return Task.CompletedTask;
    }
    public void Cancel() { }
}
internal sealed class MockPictures : IImageSource
{
    internal Func<bool>? connected;
    private bool enabled = true;
    public bool Available { get => enabled && (connected?.Invoke() ?? true); set => enabled = value; }
    internal TaskCompletionSource? began;
    internal Func<CancellationToken, Task>? beforeDownload;
    internal string? picture;
    internal bool partial;
    internal int count;
    internal string[]? seen;
    internal int delay = 60;
    public async Task<PictureBatch> Retrieve(string[] urls, CancellationToken ct, Action<Dictionary<string, string>>? progress = null)
    {
        Interlocked.Increment(ref count); seen = urls;
        began?.TrySetResult();
        if (beforeDownload != null) await beforeDownload(ct);
        await Task.Delay(delay, ct);
        if (!Available) return new([], "offline");
        var file = Path.Combine(Path.GetDirectoryName(typeof(TestHost).Assembly.Location)!, "fixture.jpg");
        if (!File.Exists(file)) return new([], "partial");
        var result = new Dictionary<string, string>();
        string data = picture ?? "data:image/jpeg;base64," + Convert.ToBase64String(await File.ReadAllBytesAsync(file, ct));
        foreach (string url in urls.Take(urls.Length - (partial ? 1 : 0))) result[url] = data;
        return new(result, partial ? "partial" : "ok");
    }
}

internal sealed class FakeGraph : HttpMessageHandler
{
    internal int sends = 0, updates = 0, moves = 0, reads = 0;
    internal bool injectStudioArrival, echoSend, readingPane;
    internal string? failMoveFor;
    internal int reports;
    internal bool reportDenied, reportLost, reportSnapshot;
    internal string? loseReportFor;
    internal string? activity;
    int folderLookups;
    internal async Task Hold(string marker, CancellationToken ct)
    {
        var path = Path.Combine(activity!, marker);
        await File.WriteAllTextAsync(path, "waiting", ct);
        while (!File.Exists(path + ".release")) await Task.Delay(15, ct);
    }
    internal string? lastReport;
    readonly UploadGraph upload = new() { Mode="ui" };
    readonly SettingsGraph synced = new();
    internal string? pictureBody;
    int studioVisits;
    internal string? lastAction, principal, lastSend;
    internal bool fail = false, lost = false, failMove = false, outlookPin = false;
    internal const string PageHtml = """
    <html><head><style>.spacer{display:none} .title{font-size:28px;font-weight:600;line-height:34px}
    @media (max-width:600px){ .feature { width:100%; } }</style></head><body>
    <div class="spacer"><img src="https://tracker.invalid/hidden">not visible</div>
    <table width="100%"><tr><td style="padding:0 0 16px;color:#296343;font-size:12px;font-weight:600;letter-spacing:1px">FIELD NOTES &nbsp; / &nbsp; WINTER ISSUE</td></tr>
    <tr><td style="padding:0 0 16px"><div class="title">A quiet evening in the valley</div></td></tr>
    <tr><td><a href="https://example.invalid/story"><img class="feature" src="https://pictures.invalid/valley.jpg" alt="Evening in the valley" style="border-radius:10px;max-width:560px" width="560"></a></td></tr>
    <tr><td style="padding-top:20px;font-size:17px;line-height:26px">The last light of the day settled over the mountains. We spent the evening following the river as it wound through the valley.</td></tr>
    <tr><td style="padding-top:20px"><a href="https://example.invalid/story">Read the field notes</a></td></tr>
    </table><img src="https://tracker.invalid/pixel" width="1" height="1">
    <img src="http://insecure.invalid/file"><img src="file:///C:/tmp.png">
    <svg><image href="https://tracker.invalid/bad"/></svg><script>alert("bad")</script>
    </body></html>
    """;
    const string WideReport = """
    <p>Weekly overview</p>
    <table style="min-width:2600px;background-color:#dcefe4"><tr><td style="padding:14px;text-align:right"><a href="https://example.invalid/totals">Report totals</a></td></tr></table><p>End of report</p>
    """;
    const string Weekly = """
    <style>.badge{color:rgba(8,88,49,.95);background:rgba(5,90,62,.16);border-radius:12px;padding:10px;}
    .days td{font-weight:600;text-align:center;padding:10px 4px;}</style>
    <table width="658" align="center"><tr><td><img src="https://pictures.invalid/valley.jpg" height="26"></td>
    <td align="right">WEEK IN REVIEW</td></tr><tr><td style="font-size:26px;font-weight:600;padding:18px 0">Stride Weekly</td></tr>
    <tr><td><table width="100%" class="days">
    <tr><td>Mon</td><td>Tue</td><td>Wed</td><td>Thu</td><td>Fri</td><td>Sat</td><td>Sun</td></tr>
    <tr><td>2.1 km</td><td>2.4 km</td><td>3.8 km</td><td>3.1 km</td><td>1.5 km</td><td>5.4 km</td><td>6.2 km</td></tr>
    </table></td></tr><tr><td class="badge">A new personal best on Sunday.</td></tr></table>
    """;
    internal int Delay { get; set; }
    static HttpResponseMessage Json(object data) => new(HttpStatusCode.OK) { Content = JsonContent.Create(data, options: Wire.Json) };
    static object ContactFor(string who, string address) => new { emailAddress = new { name = who, address } };
    readonly System.Collections.Concurrent.ConcurrentDictionary<string, (bool read, bool flag)> states = new();
    readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> moved = new();
    static readonly string[] Names = ["Field Notes", "Maya Chen", "Stride Weekly", "Noah Martin", "Studio North", "Harbor Rail", "Elena Brooks", "The Garden"];
    static readonly string[] Subjects = ["December on film", "Saturday plans", "Your weekly activity", "A few more photos", "The winter collection, new prints and a little something from Studio North for the holidays", "Your trip is confirmed", "Book club this month", "A guide to winter herbs"];
    object Message(int n, string prefix, string folder)
    {
        int p = n % Names.Length;
        var id = prefix + "-" + n + (folder == "inbox" ? "" : "-" + folder);
        var state = states.GetValueOrDefault(id, (n % 3 != 1, n == 2));
        // The compose fixture reopens the exact submitted body. This is a
        // loopback transport, with no simulated server reformatting.
        string? submitted = null;
        if (echoSend && n == 0 && prefix == principal && folder == "sentitems" && lastSend != null)
        {
            var body = JsonSerializer.Deserialize<JsonElement>(lastSend).GetProperty("message").GetProperty("body");
            if (body.GetProperty("contentType").GetString() != "HTML") throw new InvalidOperationException("Expected HTML");
            submitted = body.GetProperty("content").GetString();
        }
        bool letter = readingPane && n == 1 && prefix == "A";
        string sender = letter ? "Maya Reed" : prefix == "B" ? "Studio " + (n + 1) : Names[p];
        var contact = submitted != null ? ContactFor("Alex Reed", "alex@example.invalid") : ContactFor(sender, $"person{p}@example.invalid");
        bool warning = injectStudioArrival && prefix == "B" && n == 7;
        return new
        {
            id,
            parentFolderId = moved.GetValueOrDefault(id, folder),
            subject = letter ? "Re: New Message From Maya Reed, Harpiste – Formulaire de contact" :
                submitted != null ? "Re: " + Subjects[p] : prefix == "B" ? "Studio brief " + n : Subjects[p],
            from = contact,
            sender = contact,
            replyTo = warning ? new[] { ContactFor("Billing", "payments@outside.invalid") } : Array.Empty<object>(),
            toRecipients = new[] { submitted != null ? ContactFor(sender, $"person{p}@example.invalid") : ContactFor("Alex", "alex@example.invalid") },
            receivedDateTime = DateTimeOffset.Now.AddHours(n == 13 ? 0 : -n * 3 - 1).ToString("O"),
            bodyPreview = activity != null && n == 1 ? "Are you still free on Saturday? We could meet at the café."
                : "A message in your mailbox. Open to read the details.",
            body = letter ? new { contentType = "text", content = "Rebonjour Alex,\n\nVoici l’entente pour le concert du mois de mai.\n\nVous pouvez vérifier les informations, signer le document et me le retourner par courriel.\n\nJe vous confirmerai la réception.\n\nOn pourra se reparler pour préciser les détails et le déroulement.\n\nAu plaisir,\nMaya" } :
                submitted != null ? new { contentType = "html", content = submitted } :
                warning ? new { contentType = "html", content = """<p>View the statement at <a href="https://outside.invalid/billing">https://example.invalid</a>.</p><img src="https://outside.invalid/open.gif">""" } :
                n % 2 == 0 ? new { contentType = "html", content = n == 6 ? WideReport : n == 2 ? Weekly : pictureBody ?? PageHtml } : new { contentType = "text", content = n == 3 ? "Review the photos<https://example.invalid/photos?item=123>\n\nOn Sunday Noah wrote:\nDid you see the album?" : "Hi Alex,\n\nAre you still free on Saturday? We could meet at the café near the park, then walk over to the exhibition.\n\nMaya" },
            isRead = state.Item1,
            flag = new { flagStatus = state.Item2 ? "flagged" : "notFlagged" },
            hasAttachments = n == 1 || warning || (injectStudioArrival && prefix == "A" && n == 4),
            isDraft = folder == "drafts",
            webLink = "https://outlook.live.com/mail/0/inbox/id/" + id,
            ccRecipients = n == 1 ? new[] { ContactFor("Bo", "bo@example.invalid") } : Array.Empty<object>(),
            singleValueExtendedProperties = outlookPin && n == 10 ? new[] { new { id = "SystemTime 0x0F02", value = "4500-09-01T00:00:00Z" } } : null
        };
    }
    static readonly Dictionary<string, string> Roles = new()
    {
        { "inbox", "Inbox" }, { "archive", "Archive" }, { "sentitems", "Sent Items" }, { "drafts", "Drafts" },
        { "junkemail", "Junk Email" }, { "deleteditems", "Deleted Items" }, { "conversationhistory", "Conversation History" }
    };
    static object FolderFor(string role, string name, int kids = 0) => new { id = role, displayName = name,
        parentFolderId = role == "summer" ? "travel" : "root", unreadItemCount = role == "inbox" ? 3 : 0, childFolderCount = kids };
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        if (UploadGraph.Handles(request)) return await upload.Respond(request,ct);
        if (SettingsGraph.Handles(request)) return await synced.Respond(request,ct);
        if (Delay > 0) await Task.Delay(Delay, ct);
        var url = request.RequestUri!;
        if (url.Host != "graph.microsoft.com" || url.Scheme != "https") throw new InvalidOperationException();
        var token = request.Headers.Authorization!.Parameter!;
        var prefix = token == "sim-" + MockUsers.One ? "A" : token == "sim-" + MockUsers.Two ? "B" : throw new InvalidOperationException();
        string path = url.AbsolutePath[6..];
        string[] parts = path.Split('/');
        if (path == "$batch")
        {
            var batch = await request.Content!.ReadFromJsonAsync<JsonElement>(ct);
            var entries = batch.GetProperty("requests").EnumerateArray().ToList();
            if (entries.Count > 0 && entries[0].GetProperty("url").GetString()!.Contains("/messages/"))
            {
                var responses = entries.Select(e =>
                {
                    var id = e.GetProperty("id").GetString();
                    var source = e.GetProperty("url").GetString()!.Split('?')[0].Split('/')[^1].Split('-', 3);
                    if (source.Length < 2 || source[0] != prefix || !int.TryParse(source[1], out int item) || item >= 12) return (object)new { id, status = 404 };
                    return new { id, status = 200, body = Message(item, prefix, source.Length == 3 ? source[2] : "inbox") };
                });
                return Json(new { responses });
            }
            if (activity != null && prefix == "A")
                File.WriteAllText(Path.Combine(activity, "folders-" + Interlocked.Increment(ref folderLookups)), "requested");
            return Json(new { responses = Roles.Select(kv => new { id = kv.Key, status = 200, body = FolderFor(kv.Key, kv.Value) }) });
        }
        if (path == "me/mailFolders/delta")
        {
            bool first = url.Query.Contains("$select=");
            if (!first && url.Query != "?$deltatoken=" + prefix) throw new InvalidOperationException("Wrong account delta");
            return Json(new Dictionary<string, object>
            {
                ["value"] = first ? Roles.Select(kv => FolderFor(kv.Key,kv.Value)).Concat([
                    FolderFor("travel","Travel",1), FolderFor("summer","Summer plans"), FolderFor("receipts","Receipts")
                ]).ToArray() : Array.Empty<object>(),
                ["@odata.deltaLink"] = url.GetLeftPart(UriPartial.Path) + "?$deltatoken=" + prefix
            });
        }
        if (path == "me/mailFolders") return Json(new { value = new[] { FolderFor("inbox", "Inbox"), FolderFor("conversationhistory", "Conversation History"), FolderFor("travel", "Travel", 1), FolderFor("receipts", "Receipts") } });
        if (path.EndsWith("/childFolders")) return Json(new { value = new[] { FolderFor("summer", "Summer plans") } });
        if (path == "me/messages" && request.Method == HttpMethod.Get)
        {
            var query = Uri.UnescapeDataString(url.Query);
            if (query.Contains("brief")) return Json(new { value = new[] { Message(0, prefix, "travel") } });
            if (query.Contains("skiptoken"))
                return Json(new { value = new[] { Message(1, prefix, "travel"), Message(1, prefix, "sentitems") } });
            return Json(new Dictionary<string, object?>
            {
                ["value"] = new[] { Message(0, prefix, "inbox"), Message(1, prefix, "archive"), Message(1, prefix, "travel") },
                ["@odata.nextLink"] = url.GetLeftPart(UriPartial.Path) + "?$skiptoken=wide"
            });
        }
        if (path.StartsWith("me/mailFolders/") && path.EndsWith("/messages"))
        {
            if (url.Query.Contains("singleValueExtendedProperties")) return Json(new { value = outlookPin ? new[] { Message(10, prefix, parts[2]) } : Array.Empty<object>() });
            bool later = url.Query.Contains("skiptoken");
            int num = parts[2] == "inbox" ? (later ? 4 : 8) : 2;
            if (url.Query.Contains("search")) num = 1;
            var entries = Enumerable.Range(later ? 8 : 0, num).Select(n => Message(n, prefix, parts[2]));
            if (injectStudioArrival && prefix == "B" && num == 8 && Interlocked.Increment(ref studioVisits) >= 3)
                entries = entries.Prepend(Message(13, prefix, "inbox"));
            return Json(new Dictionary<string, object?>
            {
                ["value"] = entries,
                ["@odata.nextLink"] = later || num < 8 ? null : url.GetLeftPart(UriPartial.Path) + "?$skiptoken=next"
            });
        }
        if (injectStudioArrival && path == "me/messages/A-4/attachments")
        {
            string[] names = ["Winter lookbook.pdf", "Studio notes.txt", "Print sizes.pdf", "Order sheet.pdf"];
            return Json(new { value = names.Select((name, i) => new Dictionary<string, object>
            {
                ["id"] = "file" + i, ["name"] = name, ["size"] = 4,
                ["contentType"] = i == 1 ? "text/plain" : "application/pdf", ["isInline"] = false,
                ["@odata.type"] = "#microsoft.graph.fileAttachment"
            }) });
        }
        if (readingPane && path == "me/messages/A-1/attachments")
            return Json(new { value = new[] { new Dictionary<string, object> {
                ["id"]="pdf",["name"]="Entente.pdf",["size"]=354000,["contentType"]="application/pdf",
                ["isInline"]=false,["@odata.type"]="#microsoft.graph.fileAttachment"
            }}});
        if (path.EndsWith("/attachments")) return Json(new
        {
            value = new[]{new Dictionary<string,object>{
            ["id"]="doc1",["name"]=injectStudioArrival && parts[2] == "B-7" ? "Statement.pdf.cmd" : "notes.txt",
            ["size"]=4,["contentType"]="text/plain",["isInline"]=false,["@odata.type"]="#microsoft.graph.fileAttachment"
        }}
        });
        if (readingPane && path == "me/messages/A-1/attachments/pdf/$value")
            return new(HttpStatusCode.OK) { Content = new ByteArrayContent(new byte[354000]) };
        if (path.EndsWith("/$value")) return new(HttpStatusCode.OK) { Content = new ByteArrayContent("demo"u8.ToArray()) };
        if (path.StartsWith("me/messages/") && request.Method == HttpMethod.Get)
        {
            reads++;
            if (activity != null && parts[2] == "A-1" && url.Query.Contains("bodyPreview"))
            {
                await Hold("read", ct);
                if (File.Exists(Path.Combine(activity, "reject-read")))
                    return new(HttpStatusCode.Forbidden) { Content = new StringContent("{}") };
            }
            var keys = parts[2].Split('-', 3);
            return Json(Message(int.Parse(keys[1]), prefix, keys.Length == 3 ? keys[2] : "inbox"));
        }
        if (request.Method == HttpMethod.Post && parts is ["me", "messages", var messageId, "reportMessage"])
        {
            if (!messageId.StartsWith(prefix + "-", StringComparison.Ordinal)) throw new InvalidOperationException("Wrong reporting account");
            var payload = await request.Content!.ReadFromJsonAsync<JsonElement>(ct);
            string action = payload.GetProperty("ReportAction").GetString()!;
            bool move = payload.GetProperty("IsMessageMoveRequested").GetBoolean();
            if (payload.EnumerateObject().Count() != 2 || action is not ("junk" or "notJunk"))
                throw new InvalidOperationException("Invalid junk submission");
            reports++;
            lastReport = action;
            if (activity != null)
            {
                if (messageId is "A-0" or "A-5") await Hold(messageId, ct);
                if (messageId == "A-3") return new(HttpStatusCode.Forbidden) { Content = new StringContent("{}") };
                File.WriteAllText(Path.Combine(activity, "posted-" + messageId), "submitted");
            }
            if (reportDenied) return new(HttpStatusCode.Forbidden) { Content = new StringContent("{}") };
            string previous = moved.GetValueOrDefault(messageId, messageId.Split('-', 3).ElementAtOrDefault(2) ?? "inbox");
            if (move) moved[messageId] = action == "junk" ? "junkemail" : "inbox";
            if (reportLost || messageId == loseReportFor) throw new HttpRequestException("Lost report confirmation");
            return Json(new { id = messageId, parentFolderId = reportSnapshot ? previous : moved.GetValueOrDefault(messageId, previous) });
        }
        if (request.Method == HttpMethod.Patch)
        {
            updates++;
            var p = await request.Content!.ReadFromJsonAsync<JsonElement>(ct);
            int i = int.Parse(parts[2].Split('-')[1]);
            var old = states.GetValueOrDefault(parts[2], (read: i % 3 != 1, flag: i == 2));
            states[parts[2]] = (p.TryGetProperty("isRead", out var read) ? read.GetBoolean() : old.read,
                    p.TryGetProperty("flag", out var f) ? f.GetProperty("flagStatus").GetString() == "flagged" : old.flag);
            return Json(new { });
        }
        if (path.EndsWith("/move"))
        {
            var d = await request.Content!.ReadFromJsonAsync<JsonElement>(ct);
            moves++;
            if (failMove || parts[4] == failMoveFor) return new(HttpStatusCode.Forbidden) { Content = new StringContent("{}") };
            var folder = d.GetProperty("destinationId").GetString()!;
            moved[parts[4]] = folder;
            return Json(new { id = parts[4], parentFolderId = folder });
        }
        if (request.Method == HttpMethod.Post && (path == "me/sendMail" || parts[^1] is "reply" or "replyAll" or "forward"))
        {
            sends++; principal = prefix; lastAction = path;
            lastSend = await request.Content!.ReadAsStringAsync(ct);
            if (lost) throw new HttpRequestException("Simulated connection failure");
            return new(fail ? HttpStatusCode.Forbidden : HttpStatusCode.Accepted) { Content = new StringContent("{}") };
        }
        throw new InvalidOperationException("Unexpected fake mail request");
    }
}
