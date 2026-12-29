using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text;
namespace Letter;

public static class TestHost
{
    static MailEngine? engine;
    internal static MailEngine Mock()
    {
        if (Environment.GetEnvironmentVariable("LETTER_READONLY_UI") == "1") return Probe.ReadOnlyUi();
        var path = Path.Combine(Path.GetDirectoryName(typeof(TestHost).Assembly.Location)!, "test-store", Guid.NewGuid().ToString("N"));
        string paused = Path.Combine(Environment.GetEnvironmentVariable("LETTER_TEST_DIR")!, "pause-vpn");
        var vpn = new MockPictures { connected = () => !File.Exists(paused) };
        var graph = new FakeGraph
        {
            injectStudioArrival = true,
            reportSnapshot = true,
            loseReportFor = "A-1-junkemail",
            echoSend = Environment.GetEnvironmentVariable("LETTER_FORMAT_CHECK") == "1"
        };
        return new MailEngine(Local.MailHttp(graph), new MockUsers(), new Vault(path), vpn, direct: new MockPictures());
    }
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    public static int Post(nint pointer, int length, nint output) => MailHost.Bridge(pointer, length, output, ref engine, Mock);
}
internal static partial class Checks
{
    static int total = 0;
    static void Verify(bool valid, [CallerLineNumber] int at = 0)
    {
        if (!valid) throw new Exception("Assertion " + at);
        total++;
    }
    internal static async Task<int> Run()
    {
        CheckFormatting();
        try { await Suites(); Console.WriteLine($"Passed {total} assertions. All mailbox writes ran in memory."); return 0; }
        catch (Exception e) { Console.Error.WriteLine(e.GetType().Name + " " + e.Message + " " + e.StackTrace?.Split('\n').FirstOrDefault()); return 1; }
    }
    static void RegistrationChecks(string temp, HttpClient http)
    {
        var personal = new Vault(Path.Combine(temp, "registration"));
        var original = new Vault(Path.Combine(temp, "original"));
        Profiles Open() => new MicrosoftAccounts(personal, original, http).Profiles;
        var previous = Environment.GetEnvironmentVariable("LETTER_CLIENT_ID");
        try
        {
            Environment.SetEnvironmentVariable("LETTER_CLIENT_ID", null);
            Verify(Guid.TryParse(MicrosoftAccounts.DefaultClientId, out var id) && id != Guid.Empty);
            Verify(Open() is { ClientId: MicrosoftAccounts.DefaultClientId, Accounts.Length: 0 });
            Verify(personal.Read("profiles") == null);
            Environment.SetEnvironmentVariable("LETTER_CLIENT_ID", "invalid");
            Verify(Open().ClientId == MicrosoftAccounts.DefaultClientId);
            var custom = Guid.NewGuid().ToString();
            Environment.SetEnvironmentVariable("LETTER_CLIENT_ID", custom);
            Verify(Open().ClientId == custom);
            var saved = new MockUsers().Profiles with { ClientId = Guid.NewGuid().ToString() };
            original.Save("profiles", saved);
            Verify(Open().ClientId == saved.ClientId);
            Environment.SetEnvironmentVariable("LETTER_CLIENT_ID", null);
            var reopened = Open();
            Verify(reopened.ClientId == saved.ClientId && reopened.Accounts.SequenceEqual(saved.Accounts));
        }
        finally { Environment.SetEnvironmentVariable("LETTER_CLIENT_ID", previous); }
    }
    static async Task Suites()
    {
        const string a = MockUsers.One, b = MockUsers.Two;
        string temp = Directory.CreateTempSubdirectory("LetterHybridQA-").FullName;
        var graph = new FakeGraph(); var pics = new MockPictures();
        using var http = Local.MailHttp(graph);
        var accounts = new MockUsers();
        var vault = new Vault(temp);
        var engine = new MailEngine(http, accounts, vault, pics);
        var sent = new List<JsonElement>(); long n = 0;
        void Push(string wire) { lock (sent) sent.Add(JsonSerializer.Deserialize<JsonElement>(wire)); }
        async Task<JsonElement> Run(Request r, bool success = true)
        {
            await engine.Post(r, Push);
            var reply = sent.Last(v => v.GetProperty("n").GetInt64() == r.N);
            if (reply.GetProperty("ok").GetBoolean() != success)
                throw new Exception(r.Op + " response " + (success ? reply.GetProperty("code").GetString() : "unexpected success"));
            Verify(true);
            return success ? reply.GetProperty("value") : reply;
        }
        try
        {
            Verify(JsonSerializer.Deserialize<Request>("""{"op":"boot","n":1}""", MailEngine.Json) is { Folder: "", Key: "", Dark: true, Next: "" });
            Verify(Images.Accept("data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAAEAAAAB", out _));
            Verify(!Images.Accept("data:image/svg+xml;base64,iVBORw0KGgoAAAANSUhEUgAAAAEAAAAB", out _));
            var start = await Run(new(++n, "boot"));
            Verify(start.GetProperty("accounts").GetArrayLength() == 2);
            var folders = (await Run(new(++n, "folders", a))).GetProperty("folders");
            Verify(folders.EnumerateArray().Any(f => f.GetProperty("depth").GetInt32() == 1));
            Verify(folders.EnumerateArray().Any(f => f.GetProperty("role").GetString() == "system"));
            var inbox = await Run(new(++n, "list", a, "inbox", "inbox"));
            Verify(inbox.GetProperty("items").GetArrayLength() == 8);
            var next = inbox.GetProperty("next").GetString()!;
            Verify(!next.StartsWith("http") && next != "");
            var more = await Run(new(++n, "more", a, "inbox", "inbox", Next: next));
            Verify(more.GetProperty("items").GetArrayLength() == 4);
            await Run(new(++n, "more", b, "inbox", "inbox", Next: next), false);
            await Run(new(++n, "more", a, "archive", "folder", Next: next), false);
            await Run(new(++n, "more", a, "inbox", "inbox", Query: "terms", Next: next), false);
            var filtered = await Run(new(++n, "list", a, "inbox", "inbox", Query: "field notes"));
            Verify(filtered.GetProperty("items").GetArrayLength() == 1);
            var wide = new Request(++n, "list", a, "inbox", "inbox", Query: "winter", Criteria: new("account", Sender: "Maya Chen", HasFiles:true), SentFolder:"sentitems");
            var hits = await Run(wide);
            Verify(hits.GetProperty("items").GetArrayLength() == 2);
            Verify(hits.GetProperty("items")[0].GetProperty("folder").GetString() == "archive");
            var handle = hits.GetProperty("next").GetString()!;
            var nextHits = wide with { N=++n, Op="more", Next=handle };
            var nextPage = await Run(nextHits);
            Verify(nextPage.GetProperty("items")[1].GetProperty("sender").GetString() == "Alex");
            await Run(nextHits with { N=++n, Account=b },false);
            await Run(nextHits with { N=++n, Criteria=new("folder") },false);
            await Run(nextHits with { N=++n, Criteria=new("account", Sender:"Other", HasFiles:true) },false);
            await Run(nextHits with { N=++n, Criteria=new("account", Sender:"Maya Chen", HasFiles:false) },false);
            await Run(wide with { N=++n, Criteria=new("all",Since:"2026-02-29") },false);
            await Run(wide with { N=++n, Criteria=new("account",Since:"2026-03-12",Until:"2026-03-01") },false);
            await Run(wide with { N=++n, Criteria=new("invalid") },false);
            var future = await Run(wide with { N=++n, Criteria=new("account",Since:"2090-01-01") });
            Verify(future.GetProperty("items").GetArrayLength()==0 && future.GetProperty("next").GetString()=="");
            var all = wide with { N=++n, Op="searchPreview", Account=b, Folder="", Criteria=new("all", HasFiles:true) };
            var preview = await Run(all);
            Verify(preview.GetProperty("count").GetInt32()==2 && !preview.TryGetProperty("items",out _));
            await Run(all with { N=++n, Criteria=new("account", HasFiles:true) },false);
            await Run(all with { N=++n, Query="", Criteria=new("all") },false);
            string q = Uri.UnescapeDataString(MailQuery.From(wide).Parameters());
            Verify(q.Contains("from:\\\"Maya Chen\\\"") && q.Contains(" AND hasAttachments:true"));
            var when = new DateOnly(2026, 4, 15);
            var range = new MailQuery("", "folder", "", "", when, when, true);
            Verify(range.Parameters().Contains("$filter=") && !range.Parameters().Contains("$search"));
            Item InDay(int offset) => new("x","archive","subject",new("A","a@example.invalid"),[],
                when.AddDays(offset).ToDateTime(new(23,59,59),DateTimeKind.Local).ToString("O"),"",true,false,true,false);
            Verify(!range.Accept(InDay(-1)) && range.Accept(InDay(0)) && !range.Accept(InDay(1)));
            Verify(pics.count == 0 && graph.reads == 0);
            var open = new Request(++n, "read", a, "inbox", "A-0");
            var d = await Run(open);
            var events = sent.Where(v => v.GetProperty("n").GetInt64() == open.N).ToArray();
            Verify(events.Length == 2 && events[0].GetProperty("op").GetString() == "read" && events[1].GetProperty("op").GetString() == "pictures");
            var content = d.GetProperty("scene").GetString()!;
            Verify(content.Contains("valley") && !content.Contains("not visible") && !content.Contains("script") && !content.Contains("://"));
            Verify(d.GetProperty("links").GetArrayLength() == 2);
            Verify(pics.seen is ["https://pictures.invalid/valley.jpg"]);
            Verify(graph.sends + graph.moves + graph.updates == 0);
            await Run(open with { N = ++n, Dark = false, Cached = true });
            Verify(pics.count == 1 && graph.reads == 1);
            var text = await Run(open with { N = ++n, Key = "A-1" });
            Verify(text.GetProperty("scene").GetString()!.Contains("Saturday") && text.GetProperty("files").GetArrayLength() == 1);
            Verify(pics.count == 1);
            string target = Path.Combine(temp, "notes.txt");
            await AttachmentChecks(temp);
            var saveFile = new Request(++n, "download", a, Key: "A-1", Index: 0, Path: target);
            await Run(saveFile);
            Verify(File.ReadAllText(target) == "demo");
            Verify(File.ReadLines(target + ":Zone.Identifier").Any(line => line is "ZoneId=3" or "ZoneId=4"));
            await Run(saveFile with { N = ++n }, false);
            await Run(saveFile with { N = ++n, Account = b }, false);
            await Run(saveFile with { N = ++n, Path = @"\\invalid.invalid\file" }, false);
            var inactive = new PrivateImages(() => null, (pid, s) => throw new Exception("No helper expected"));
            Verify((await inactive.Retrieve(["https://test.invalid/image"], default)) is { State: "offline", Images.Count: 0 });
            Verify((await inactive.Retrieve(["http://test.invalid/image"], default)).State == "invalid");
            Verify((await inactive.Retrieve(["https://localhost/a"], default)).State == "invalid");
            Verify((await inactive.Retrieve(["https://test.invalid/a\nhttps://second.invalid"], default)).State == "invalid");
            using (var invalid = new MemoryStream(new byte[64])) Verify(!PrivateImages.ReleaseMatches(invalid));
            var tunnel = new ExpressVpn("test-only", 2421, System.Net.IPAddress.Parse("10.0.0.220"), System.Net.IPAddress.Parse("10.0.0.1"));
            var switched = tunnel with { Index = 2422 };
            var altered = tunnel with { Resolver = System.Net.IPAddress.Parse("10.0.0.2") };
            var batch = new Dictionary<string, string> { { "https://test.invalid/image", "simulated raster" } };
            Verify(PrivateImages.Complete(tunnel, null, 0, batch, 1) is { State: "offline", Images.Count: 0 });
            Verify(PrivateImages.Complete(tunnel, switched, 0, batch, 1) is { State: "offline", Images.Count: 0 });
            Verify(PrivateImages.Complete(tunnel, altered, 0, batch, 1) is { State: "offline", Images.Count: 0 });
            Verify(PrivateImages.Complete(tunnel, tunnel, 2, batch, 1) is { State: "offline", Images.Count: 0 });
            Verify(PrivateImages.Complete(tunnel, tunnel, 1, batch, 1) is { State: "error", Images.Count: 0 });
            int launch = 0, reads = 0;
            if (File.Exists(@"C:\Letter\Letter.Images.exe"))
            {
                var interrupted = new PrivateImages(() => ++reads == 1 ? tunnel : null, (id, vpn) => launch++);
                var stopped = await interrupted.Retrieve(["https://test.invalid/image"], default);
                Verify(stopped is { State: "offline" or "helper", Images.Count: 0 } && launch == 0);
            }
            using (var monitor = new CancellationTokenSource())
            {
                await tunnel.MonitorTunnel(monitor).WaitAsync(TimeSpan.FromSeconds(3));
                Verify(monitor.IsCancellationRequested);
            }
            Verify(!MailPictures.Allowed("http://test.invalid/example.png"));
            Verify(!MailPictures.Allowed("file:///C:/example.png"));
            Verify(!MailPictures.Allowed("https://192.168.1.13/secret"));
            Verify(!MailPictures.Allowed("https://name:pass@test.invalid/video.png"));
            Verify(!MailPictures.Allowed("https://test.invalid:83/"));
            Verify(!MailPictures.Allowed("https://printer.local/photo"));
            Verify(!MailPictures.Allowed("https://[::1]/foo"));
            await Run(open with { N = ++n });
            int countBeforeOffline = graph.reads;
            pics.Available = false;
            var health = await Run(new(++n, "health"));
            Verify(!health.GetProperty("vpn").GetBoolean());
            Verify(health.GetProperty("tunnelChanged").GetBoolean());
            var offlineReflow = await Run(open with { N = ++n, Cached = true, Width = 462 });
            Verify(offlineReflow.GetProperty("status").GetString() == "offline" && offlineReflow.GetProperty("received").GetInt32() == 0 && graph.reads == countBeforeOffline);
            var denied = await Run(open with { N = ++n });
            Verify(denied.GetProperty("status").GetString() == "offline" && denied.GetProperty("received").GetInt32() == 0);
            pics.delay = 450;
            long cancelled = ++n;
            var old = engine.Post(open with { N = cancelled }, Push);
            await Task.Delay(80);
            await Run(open with { N = ++n, Account = b, Key = "B-1" });
            await old;
            Verify(!sent.Any(m => m.GetProperty("n").GetInt64() == cancelled && m.GetProperty("op").GetString() == "pictures"));
            var outgoing = new Draft("new", "", "person@example.invalid", "editor@example.invalid", "private@example.invalid", "Test note", "Local sample text",
                Formatting: new([new(0, 5, 1)], null));
            await Run(new(++n, "saveDraft", a, Draft: outgoing));
            Verify((await Run(new(++n, "loadDraft", b))).GetProperty("draft").ValueKind == JsonValueKind.Null);
            Verify((await Run(new(++n, "loadDraft", a))).GetProperty("draft").GetProperty("text").GetString() == outgoing.Text);
            Verify(Directory.GetFiles(temp, "*.bin").All(f => !Encoding.UTF8.GetString(File.ReadAllBytes(f)).Contains(outgoing.Text)));
            await Run(new(++n, "attach", a, Path: @"\\invalid.invalid\secret"), false);
            var limit = Path.Combine(temp, "exact-limit.jpg");
            File.WriteAllBytes(limit, new byte[5 * 1024 * 1024 / 2]);
            var exact = await Run(new(++n, "attach", a, Path: limit));
            Verify(exact.GetProperty("size").GetInt32() == 2621440);
            await Run(new(++n, "attach", a, Path: target, Files: [exact.GetProperty("id").GetString()!]));
            using (var tooBig = File.OpenWrite(limit)) tooBig.SetLength(LocalAttachments.Limit+1);
            await Run(new(++n, "attach", a, Path: limit), false);
            var selected = await Run(new(++n, "attach", a, Path: target));
            string key = selected.GetProperty("id").GetString()!;
            Verify(!selected.TryGetProperty("data", out _) && selected.GetProperty("size").GetInt32() == 4);
            await Run(new(++n, "saveDraft", b, Draft: outgoing, Files: [key]), false);
            await Run(new(++n, "saveDraft", a, Draft: outgoing, Files: [key]));
            File.WriteAllText(target, "different data after selection");
            var restored = await Run(new(++n, "loadDraft", a));
            Verify(restored.GetProperty("files")[0].GetProperty("id").GetString() == key);
            Verify(restored.GetProperty("draft").GetProperty("formatting").GetProperty("runs")[0].GetProperty("style").GetInt32() == 1);
            Verify(!restored.ToString().Contains("ZGVtbw=="));
            var post = new Request(++n, "send", a, Draft: outgoing);
            await Run(post with { Files = [key] });
            Verify(graph.sends == 1 && graph.principal == "A" && graph.lastAction == "me/sendMail");
            var mail = JsonSerializer.Deserialize<JsonElement>(graph.lastSend!);
            var msg = mail.GetProperty("message");
            Verify(SentHtml(mail).Contains("<strong>Local</strong> sample text"));
            Verify(msg.GetProperty("subject").GetString() == "Test note" && mail.GetProperty("saveToSentItems").GetBoolean());
            Verify(msg.GetProperty("attachments")[0].GetProperty("name").GetString() == "notes.txt");
            Verify(msg.GetProperty("attachments")[0].GetProperty("contentBytes").GetString() == "ZGVtbw==");
            Verify(msg.GetProperty("ccRecipients").GetArrayLength() == 1 && msg.GetProperty("bccRecipients").GetArrayLength() == 1);
            await Run(post, false); Verify(graph.sends == 1);
            Verify((await Run(new(++n, "loadDraft", a))).GetProperty("draft").ValueKind == JsonValueKind.Null);
            await Run(post with { N = ++n, Draft = outgoing with { To = "a@example.invalid\nX: fake" } }, false);
            await Run(post with { N = ++n, Draft = outgoing with { To = "bad" } }, false);
            await Run(post with { N = ++n, Draft = outgoing with { To = "" } }, false);
            await Run(post with { N = ++n, Account = "invalid" }, false);
            Verify(graph.sends == 1);
            var reply = outgoing with { Mode = "reply", Original = "B-1", ReplyAddress = outgoing.To,
                Text = "Hi there,\r\n\r\nA & B\n\nThanks,\nName\nCompany", Formatting = new([new(0, 9, 2)], null) };
            await Run(post with { N = ++n, Account = b, Draft = reply });
            Verify(graph.principal == "B" && graph.lastAction == "me/messages/B-1/reply");
            Verify(!graph.lastSend!.Contains("toRecipients"));
            Verify(SentHtml(JsonSerializer.Deserialize<JsonElement>(graph.lastSend!))
                .Contains("<em>Hi there,</em><br><br>A &amp; B<br><br>Thanks,<br>Name<br>Company"));
            await Run(post with { N = ++n, Account = b, Draft = outgoing with { Mode = "forward", Original = "B-1" } });
            Verify(graph.lastAction == "me/messages/B-1/forward" && graph.lastSend!.Contains("toRecipients"));
            Verify(SentHtml(JsonSerializer.Deserialize<JsonElement>(graph.lastSend!)).Contains("<strong>Local</strong>"));
            await Run(post with { N = ++n, Account = b, Draft = reply with { ExtraTo = ", alex@example.invalid" } });
            var recipients = JsonSerializer.Deserialize<JsonElement>(graph.lastSend!).GetProperty("message").GetProperty("toRecipients");
            Verify(recipients.GetArrayLength() == 2 && recipients[0].GetProperty("emailAddress").GetProperty("address").GetString() == reply.To);
            Verify(recipients[1].GetProperty("emailAddress").GetProperty("address").GetString() == "alex@example.invalid");
            await Run(post with { N = ++n, Account = b, Draft = reply with { ExtraTo = "invalid" } }, false);
            Verify((await Run(new(++n, "loadDraft", b, Mode: "reply", Key: reply.Original)))
                .GetProperty("draft").GetProperty("extraTo").GetString() == "invalid");
            await Run(new(++n, "discard", b, Mode: "reply", Key: reply.Original));
            graph.fail = true;
            await Run(post with { N = ++n }, false);
            Verify((await Run(new(++n, "loadDraft", a))).GetProperty("draft").GetProperty("subject").GetString() == "Test note");
            graph.fail = false; graph.lost = true;
            Verify((await Run(post with { N = ++n }, false)).GetProperty("code").GetString() == "uncertain");
            Verify(graph.sends == 6);
            graph.lost = false;
            await Run(new(++n, "discard", a));
            Verify((await Run(new(++n, "loadDraft", a))).GetProperty("draft").ValueKind == JsonValueKind.Null);
            await Run(new(++n, "update", a, "inbox", "A-0", Read: false));
            await Run(new(++n, "update", a, "inbox", "A-0", Flag: true));
            await Run(new(++n, "move", a, "inbox", "A-0", "archive"));
            Verify(graph.updates == 2 && graph.moves == 1);
            await Run(new(++n, "move", a, "inbox", "A-0", "inbox"), false);

            // Refreshes replay the active page depth, old continuations can be rebuilt,
            // and pin lookups do not open bodies or write changes to Outlook.
            // A-0 moved to Archive, leaving eleven inbox messages across two pages.
            var loaded = (await Run(new(++n, "list", a, "inbox", "inbox", Depth: 2)));
            Verify(loaded.GetProperty("items").GetArrayLength() == 11 && loaded.GetProperty("depth").GetInt32() == 2);
            var displaced = await Run(new(++n, "poll", a, "inbox", "inbox", Anchor: "A-10"));
            Verify(displaced.GetProperty("items").GetArrayLength() == 11 && displaced.GetProperty("depth").GetInt32() == 2);
            var shifted = await Run(new(++n, "poll", a, "inbox", "inbox", Anchor: "A-0"));
            Verify(shifted.GetProperty("relocated").GetString() == "archive");
            var oldFolder = await Run(new(++n, "read", a, "inbox", "A-0"));
            Verify(oldFolder.GetProperty("moved").GetBoolean() && oldFolder.GetProperty("destination").GetString() == "archive");
            var broken = await Run(new(++n, "more", a, "inbox", "inbox", Next: "expired-page", Ids: ["A-1"]));
            Verify(broken.GetProperty("rebuilt").GetBoolean() && broken.GetProperty("items").GetArrayLength() == 11);
            graph.outlookPin = true;
            var beforePin = (graph.sends, graph.updates, graph.moves, graph.reads);
            var pins = await Run(new(++n, "pins", a, "inbox", "inbox", Ids: ["A-9", "A-300"]));
            Verify(pins.GetProperty("saved")[0].GetProperty("id").GetString() == "A-9");
            Verify(pins.GetProperty("outlook")[0].GetProperty("id").GetString() == "A-10");
            Verify(pins.GetProperty("missing")[0].GetString() == "A-300" && !pins.GetProperty("partial").GetBoolean());
            Verify(beforePin == (graph.sends, graph.updates, graph.moves, graph.reads));
            graph.outlookPin = false;
            var pinCheck = await Run(new(++n, "pins", b, "inbox", "inbox", Ids: ["A-9"], Discover: false));
            Verify(pinCheck.GetProperty("saved").GetArrayLength() == 0 && pinCheck.GetProperty("outlook").ValueKind == JsonValueKind.Null);

            // The report API posts only feedback and the filing instruction.
            // Failed, stale, and cross-account requests must never replay it.
            var report = new Request(++n, "report", a, "inbox", "A-2", "junkemail", Mode: "junk", Source: "inbox");
            Verify((await Run(report)).GetProperty("destination").GetString() == "junkemail");
            Verify(graph.reports == 1 && graph.lastReport == "junk");
            await Run(report with { N = ++n }, false);
            await Run(report with { N = ++n, Account = b }, false);
            await Run(report with { N = ++n, Key = "A-1-drafts", Source = "drafts" }, false);
            await Run(report with { N = ++n, Mode = "invalid" }, false);
            Verify(graph.reports == 1);
            // A successful report may still describe the previous folder.
            graph.reportSnapshot = true;
            var correction = report with { N = ++n, Source = "junkemail", Destination = "inbox", Mode = "notJunk" };
            Verify((await Run(correction)).GetProperty("destination").GetString() == "inbox");
            Verify(graph.lastReport == "notJunk" && graph.reports == 2);
            var fromSearch = report with { N = ++n, Key = "A-1-travel", Source = "travel" };
            await Run(fromSearch);
            var restoredReport = await Run(correction with { N = ++n, Key = fromSearch.Key, Destination = "travel", Mode = "restore" });
            Verify(restoredReport.GetProperty("destination").GetString() == "travel" && graph.lastReport == "notJunk" && graph.reports == 4);
            graph.reportSnapshot = false;
            graph.reportDenied = true;
            await Run(report with { N = ++n }, false);
            graph.reportDenied = false;
            graph.reportLost = true;
            Verify((await Run(report with { N = ++n }, false)).GetProperty("code").GetString() == "report");
            graph.reportLost = false;
            Verify(graph.reports == 6 && graph.sends == 6 && graph.moves == 2);
            await CheckReportFolders();

            // Protected draft storage is scoped to sender, mode and immutable source.
            var imported = System.Text.Json.Nodes.JsonNode.Parse("""
            {"theme":"system","addresses":true,"showCounts":false,"singleLine":false,"layout":"auto","size":22,"listFraction":0.4,
             "accounts":{"id:account-A":{"alias":"Local desk","signatures":[{"id":"one","name":"Main","text":"Signed by studio"}],
               "defaultSignature":"one","folderNames":{"id:archive":"Filed"},"expanded":true,"customOpen":true,
               "messagePins":{"id:inbox":{"id:A-1":true}}},"id:other":{"alias":"Unrelated account"}},
             "drafts":{"one":{"account":"account-A","mode":"reply","original":"A-1","text":"Keep this draft","hadFiles":true}},
             "pins":[{"account":"account-A","folder":"archive"},{"account":"other","folder":"inbox"}],
             "last":{"account":"account-A","folder":"archive"}}
            """)!.AsObject();
            var prefs = Workspace.Import(new(), accounts.Profiles, imported, false);
            Verify((string?)prefs["accounts"]!["id:" + a]!["alias"] == "Local desk" && prefs["accounts"]!["id:other"] == null);
            Verify(prefs["pins"]!.AsArray().Count == 1 && (string?)prefs["last"]!["folder"] == "archive");
            Verify((string?)prefs["layout"] == "auto" && (bool?)prefs["addresses"] == true && (bool?)prefs["showCounts"] == false);
            Verify(Workspace.Signature(prefs, a, "one") == "Signed by studio");
            Verify((bool?)Workspace.Import(new(), accounts.Profiles, imported, true)["singleLine"] == true);
            Verify(!prefs.ContainsKey("drafts"));
            await engine.Post(new(++n, "prefs", a, Options: prefs), Push);
            var shelf = new DraftShelf(vault, a);
            shelf.Import(imported);
            var oldReply = await Run(new(++n, "loadDraft", a, Key: "A-1", Mode: "reply"));
            var restore = oldReply.GetProperty("draft").Deserialize<Draft>(Wire.Json)!;
            Verify(restore.Text == "Keep this draft" && restore.HadFiles && restore.Folder == "inbox" && restore.To == "person1@example.invalid");
            await Run(new(++n, "send", a, Draft: restore), false);
            var liveReply = restore with { Text = "A protected reply", HadFiles = false, Signature = "one" };
            await Run(new(++n, "saveDraft", a, Draft: liveReply));
            var fileId = (await Run(new(++n, "attach", a, Path: target))).GetProperty("id").GetString()!;
            await Run(new(++n, "saveDraft", a, Draft: outgoing, Files: [fileId]));
            var otherMode = liveReply with { Mode = "replyAll", To = "person1@example.invalid, bo@example.invalid", ReplyAddress = "person1@example.invalid, bo@example.invalid" };
            await Run(new(++n, "saveDraft", a, Draft: otherMode));
            Verify((await Run(new(++n, "drafts", a))).GetProperty("items").GetArrayLength() == 3);
            Verify((await Run(new(++n, "drafts", b))).GetProperty("items").GetArrayLength() == 0);
            Verify(!Directory.EnumerateFiles(Path.Combine(vault.Root, "Drafts"), "*.bin", SearchOption.AllDirectories)
                .Any(path => Encoding.UTF8.GetString(File.ReadAllBytes(path)).Contains(liveReply.Text)));
            var persisted = new DraftShelf(new Vault(vault.Root), a);
            Verify(persisted.Load("new", "")?.Attachments?.Length == 1);
            Verify(persisted.Load("reply", "A-1")!.Text == liveReply.Text && persisted.Load("replyAll", "A-1")!.To.Contains("bo@"));
            Verify(persisted.Load("replyAll", "A-2") == null);
            shelf.Import(imported); Verify(shelf.Load("reply", "A-1")!.Text == liveReply.Text);

            int atSend = graph.sends;
            graph.failMove = true;
            var submitted = new Request(++n, "send", a, "inbox", Draft: otherMode, Archive: true, Destination: "archive");
            var filed = await Run(submitted);
            Verify(filed.GetProperty("archive").GetBoolean() && filed.GetProperty("moved").ValueKind == JsonValueKind.Null);
            Verify(graph.sends == atSend + 1 && graph.lastAction == "me/messages/A-1/replyAll" && graph.lastSend!.Contains("Signed by studio"));
            Verify(SentHtml(JsonSerializer.Deserialize<JsonElement>(graph.lastSend!)).Contains("<br><br>Signed by studio"));
            Verify(shelf.Load("replyAll", "A-1") == null && shelf.Load("reply", "A-1") != null);
            await Run(submitted, false); Verify(graph.sends == atSend + 1);
            graph.failMove = false;
            var good = await Run(submitted with { N = ++n, Draft = liveReply });
            Verify(good.GetProperty("moved").GetProperty("folder").GetString() == "archive" && graph.sends == atSend + 2);
            var back = await Run(new(++n, "move", a, "inbox", "A-1", "inbox", Source: "archive"));
            Verify(back.GetProperty("id").GetString() == "A-1" && back.GetProperty("destination").GetString() == "inbox");
            await Run(new(++n, "send", b, Draft: outgoing with { Signature = "one" }), false);
            Verify(graph.sends == atSend + 2);

            // Both sample accounts persist locally with zero Graph or image traffic.
            var users = new MockUsers(); await users.Disconnect(a, default); await users.Disconnect(b, default);
            int traffic = graph.sends + graph.updates + graph.moves + graph.reads + pics.count;
            var offlineVault = new Vault(Path.Combine(temp, "offline"));
            var activeEngine = engine;
            engine = new MailEngine(http, users, offlineVault, pics, true);
            var demo = await Run(new(++n, "boot"));
            Verify(demo.GetProperty("demo").GetBoolean() && demo.GetProperty("accounts").GetArrayLength() == 2);
            const string work = "sample-work", personal = "sample-personal";
            var demoList = (await Run(new(++n, "list", work, "inbox", "inbox"))).GetProperty("items");
            Verify(demoList.GetArrayLength() == 6);
            var demoKey = demoList[0].GetProperty("id").GetString()!;
            await Run(new(++n, "move", work, "inbox", demoKey, "archive"));
            await Run(new(++n, "update", work, "archive", demoKey, Read: false, Flag: true));
            await Run(new(++n, "send", work, Draft: outgoing with { Signature = "main" }));
            Verify((await Run(new(++n, "list", personal, "sentitems", "sentitems"))).GetProperty("items").GetArrayLength() == 0);
            await Run(new(++n, "folders", a), false);
            engine.Stop();
            engine = new MailEngine(http, users, offlineVault, pics, true);
            Verify((await Run(new(++n, "list", work, "sentitems", "sentitems"))).GetProperty("items").GetArrayLength() == 2);
            var movedDemo = await Run(new(++n, "read", work, "archive", demoKey));
            Verify(movedDemo.GetProperty("item").GetProperty("flagged").GetBoolean());
            Verify(traffic == graph.sends + graph.updates + graph.moves + graph.reads + pics.count);
            engine.Stop();
            engine = activeEngine;

            var cache = new PictureMemory(); var first = new object(); var second = new object();
            string url = "https://pictures.invalid/story.png";
            cache.Put(a, "A-1", first, new() { [url] = "one" });
            Verify(cache.Get(a, "A-1", [url], first)[url] == "one");
            Verify(cache.Get(b, "A-1", [url], first).Count == 0 && cache.Get(a, "A-2", [url], first).Count == 0);
            Verify(cache.Get(a, "A-1", [url], second).Count == 0);
            Verify(cache.Get(a, "A-1", [url], first).Count == 0);
            cache.Put(a, "A-1", first, new() { [url] = "one" });
            Verify(cache.Get(a, "A-1", [url], null).Count == 0 && cache.Get(a, "A-1", [url], first).Count == 0);
            Verify(Tone.Over("rgba(0,100,200,0.5)", new(100, 100, 100)) == new Tone(50, 100, 150));
            Verify(Tone.Over("#FF000000", new(100, 100, 100)) == null);
            var sample = new SampleMailbox(SampleMailbox.Identities[0], offlineVault);
            var letter = await sample.Read("mail-1");
            SafetyChecks(letter);
            LayoutChecks(letter);
            var doc = new MailDocument(letter with { Text = "Open the report<https://example.invalid/report>\n\nOn Thursday Alex wrote:\nOld body" }, false, 520);
            Verify(doc.HasQuotes && doc.Links is ["https://example.invalid/report"]);
            Verify(doc.Scene().Contains("Open the report") && !doc.Scene().Contains("https://") && !doc.Scene().Contains("Old body"));
            var view = new MailDocument(letter with { Html = """<style>.only-night{display:none}@media(prefers-color-scheme:dark){.only-night{display:block}} @media (max-width:520px){.narrow{display:none}}</style><div class="only-night">Night logo</div><div class="narrow">Wide logo</div><p>Readable</p>""" }, true, 480);
            Verify(view.Text.Contains("Night logo") && !view.Text.Contains("Wide logo"));
            const string responsive = """
                <style>
                .mast.brand { color:#40763c !important; width:640px; }
                .mast { color:#b94f4f!important }
                @media only screen and (max-width:540px),screen and (min-width:900px) {
                    table.mast.brand { width:100% ! important; padding:12px 18px!important }
                    .desktop { display:none !important; }
                }
                @media (prefers-color-scheme:dark) { .light { display:none!important } }
                @media (prefers-color-scheme:light) { .dark { display:none!important } }
                </style>
                <style media="print">.mast { display:none!important }</style>
                <table class="mast brand" style="width:720px;color:#aa9900;padding-left:55px; font:italic 600 18px/24px Georgia, serif"><tr><td>
                <img src="https://pictures.invalid/desktop" class="desktop" style="display:block">
                <img src="https://pictures.invalid/light" class="light" style="display:block">
                <img src="https://pictures.invalid/dark" class="dark" style="display:block">
                </td></tr></table>
                """;
            using (var dom = new AngleSharp.Html.Parser.HtmlParser().ParseDocument(responsive))
            {
                var mast = dom.QuerySelector(".mast")!;
                var small = new Presentation(dom, 421, true).Style(mast);
                Verify(!Presentation.Hidden(small) && small["width"] == "100%" && small["padding-left"] == "18px");
                Verify(small["color"] == "#40763c" && small["font-size"] == "18px" && small["line-height"] == "24px" &&
                    small["font-style"] == "italic" && small["font-weight"] == "600" && small["font-family"] == "Georgia, serif");
                Verify(new Presentation(dom, 700).Style(mast)["width"] == "720px");
                Verify(new Presentation(dom, 960).Style(mast)["width"] == "100%");
                mast.SetAttribute("style", "width:380px!important;width:600px");
                Verify(new Presentation(dom, 420).Style(mast)["width"] == "380px");
            }
            var smallDark = new MailDocument(letter with { Html = responsive }, true, 421);
            Verify(smallDark.Remote is ["https://pictures.invalid/dark"]);
            var bigLight = new MailDocument(letter with { Html = responsive }, false, 710);
            Verify(bigLight.Remote is ["https://pictures.invalid/desktop", "https://pictures.invalid/light"]);
            var checkImages = new MailDocument(letter with { Html = FakeGraph.PageHtml }, true, 500);
            checkImages.Add(new() { [checkImages.Remote[0]] = "data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAAEAAAAB" });
            Verify(checkImages.Count == 1);
            checkImages.Add([]); Verify(checkImages.Count == 0 && !checkImages.Scene().Contains("iVBORw0K"));
            await SyncChecks(temp);
            await UploadChecks(temp);
            await ImageChecks(temp);
            await UpdateChecks(temp);
            RegistrationChecks(temp, http);
            var app = Guid.NewGuid();
            var src = new Vault(Path.Combine(temp, "source"));
            var dst = new Vault(Path.Combine(temp, "dest"));
            var store = "msal-" + app.ToString("N");
            var sourceProfile = accounts.Profiles with { ClientId = app.ToString() };
            src.Save("profiles", sourceProfile); src.Write(store, [1, 2, 3, 4, 5]);
            MicrosoftAccounts.Bootstrap(dst, src);
            Verify(dst.Load<Profiles>("profiles")!.Accounts.Length == 2);
            Verify(dst.Read(store)!.SequenceEqual(new byte[] { 1, 2, 3, 4, 5 }));
            dst.Write(store, [6, 7]); MicrosoftAccounts.Bootstrap(dst, src);
            Verify(dst.Read(store)![0] == 6 && src.Read(store)![0] == 1);
            var remaining = await Run(new(++n, "disconnect", b));
            Verify(remaining.GetProperty("profile").GetProperty("accounts").GetArrayLength() == 1);
            await Run(new(++n, "folders", b), false);
            Verify(Tone.Ink(true).Contrast(Tone.Paper(true)) > 7);
            Verify(Tone.Ink(false).Contrast(Tone.Paper(false)) > 7);
        }
        finally
        {
            engine.Stop();
            var dir = Path.GetFullPath(temp);
            if (Path.GetDirectoryName(dir) == Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath()))
              && Path.GetFileName(dir).StartsWith("LetterHybridQA-") && (File.GetAttributes(dir) & FileAttributes.ReparsePoint) == 0)
                Directory.Delete(dir, true);
        }
    }
}
