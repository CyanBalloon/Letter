using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text;

namespace Letter;

// No inner handler. An unexpected request fails this test immediately.
internal sealed class UploadGraph : HttpMessageHandler
{
    internal int Creates, Sends, Small, Deletes, Probes, Moves, Puts, Sessions;
    internal long ExpectedSize, Counted;
    long Length => Mode == "limit" ? Counted : Received.Length;
    internal string CreatePath = "", Payload = "", Mode = "";
    internal bool CredentialsLeaked, BrokenRange;
    internal readonly MemoryStream Received = new();
    internal readonly TaskCompletionSource Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
    const string Session = "https://outlook.office.com/api/v2.0/AttachmentSessions('test')?authtoken=fixture";
    static HttpResponseMessage Json(object data, HttpStatusCode status = HttpStatusCode.OK) => new(status) { Content = JsonContent.Create(data) };
    internal static bool Handles(HttpRequestMessage request) =>
        request.RequestUri!.Host != "graph.microsoft.com" ||
        request.RequestUri.AbsolutePath.StartsWith("/v1.0/me/messages/temporary") ||
        request.RequestUri.AbsolutePath == "/v1.0/me/messages" && request.Method == HttpMethod.Post;
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => Respond(request, ct);
    internal async Task<HttpResponseMessage> Respond(HttpRequestMessage request, CancellationToken ct)
    {
        var uri = request.RequestUri!;
        if (uri.Host != "graph.microsoft.com")
        {
            if (uri.AbsoluteUri != Session || request.Headers.Authorization != null) CredentialsLeaked = true;
            if (request.Method == HttpMethod.Get) { Probes++; return Json(new { nextExpectedRanges = new[] { Length.ToString() } }); }
            if (request.Method != HttpMethod.Put) throw new InvalidOperationException("Not PUT");
            Puts++;
            var bytes = await request.Content!.ReadAsByteArrayAsync(ct);
            var range = request.Content.Headers.ContentRange!;
            if (range.From != Length || range.To != range.From + bytes.Length - 1 || range.Length != ExpectedSize ||
                bytes.Length >= 4_000_000 || request.Content.Headers.ContentType!.MediaType != "application/octet-stream") BrokenRange = true;
            if (Mode == "drop" && Puts == 1)
            {
                Received.Write(bytes, 0, 400000);
                throw new HttpRequestException("Interrupted");
            }
            if (Mode is "wait" or "ui" && Puts == 2)
            {
                Started.TrySetResult();
                await Task.Delay(Mode == "wait" ? 5000 : 1600, ct);
            }
            if (Mode == "tooBig") return new(HttpStatusCode.RequestEntityTooLarge);
            if (Mode == "repeat") return Json(new { nextExpectedRanges = new[] { "0" } });
            if (Mode == "redirect") return new(HttpStatusCode.TemporaryRedirect);
            if (Mode == "limit")
            {
                if (bytes[0] != (byte)Puts || range.To == ExpectedSize - 1 && bytes[^1] != 255) BrokenRange = true;
                Counted += bytes.Length;
            }
            else Received.Write(bytes, 0, bytes.Length);
            return Length == ExpectedSize ? new(HttpStatusCode.Created) : Json(new { nextExpectedRanges = new[] { Length.ToString() } });
        }
        if (request.Headers.Authorization?.Scheme != "Bearer" || uri.Scheme != "https") throw new InvalidOperationException("Graph auth");
        var path = uri.AbsolutePath[6..];
        if (request.Method == HttpMethod.Post && (path == "me/messages" || path.Split('/').Last().StartsWith("create") && !path.EndsWith("Session")))
        {
            Creates++; CreatePath = path; Payload = await request.Content!.ReadAsStringAsync(ct);
            return Json(new { id = "temporary", isDraft = true }, HttpStatusCode.Created);
        }
        if (path == "me/messages/temporary/attachments/createUploadSession")
        {
            Sessions++;
            var data = JsonNode.Parse(await request.Content!.ReadAsStringAsync(ct))!["AttachmentItem"]!;
            ExpectedSize = (long)data["size"]!;
            return Json(new
            {
                uploadUrl = Mode is "unsafe" or "alreadySent" or "retained" ?
                "https://outlook.office.com.untrusted.invalid/api/test" : Session,
                nextExpectedRanges = new[] { "0" }
            }, HttpStatusCode.Created);
        }
        if (path == "me/messages/temporary/attachments")
        {
            var data = JsonNode.Parse(await request.Content!.ReadAsStringAsync(ct))!;
            if (data["contentBytes"]!.ToString() == "bWVtbw==" && data["@odata.type"]!.ToString() == "#microsoft.graph.fileAttachment") Small++;
            return Json(new { id = "small" }, HttpStatusCode.Created);
        }
        if (path == "me/messages/temporary/send")
        {
            Sends++;
            if (Mode == "uncertain") throw new HttpRequestException("Lost receipt");
            if (Mode == "reject") return new(HttpStatusCode.Forbidden);
            return new(HttpStatusCode.Accepted);
        }
        if (path == "me/messages/temporary" && request.Method == HttpMethod.Get)
            return Json(new { id = "temporary", isDraft = Mode != "alreadySent" });
        if (path == "me/messages/temporary" && request.Method == HttpMethod.Delete)
        {
            Deletes++;
            return new(Mode == "retained" ? HttpStatusCode.Conflict : HttpStatusCode.NoContent);
        }
        if (path == "me/messages/original" && request.Method == HttpMethod.Get) return Json(new { id = "original", parentFolderId = "inbox" });
        if (path == "me/mailFolders/inbox/messages/original/move") { Moves++; return Json(new { id = "original", parentFolderId = "archive" }); }
        throw new InvalidOperationException("Unexpected upload operation");
    }
}

internal static partial class Checks
{
    // Opt-in boundary run. The service counts and verifies ranges without
    // accumulating a second 150 MB copy of the user's attachment in memory.
    public static async Task<int> CheckAttachmentLimit()
    {
        var root = Directory.CreateTempSubdirectory("LetterHybridMax-").FullName;
        const string owner = MockUsers.One;
        const int cap = LocalAttachments.Limit;
        var service = new UploadGraph { Mode = "limit" };
        using var http = Local.MailHttp(service);
        var vault = new Vault(root);
        var engine = new MailEngine(http, new MockUsers(), vault, new MockPictures());
        var answers = new List<JsonElement>();
        void Capture(string data) { lock (answers) answers.Add(JsonSerializer.Deserialize<JsonElement>(data)); }
        try
        {
            string path = Path.Combine(root, "test.dat");
            int chunks = 0;
            using (var stream = File.OpenWrite(path))
            {
                stream.SetLength(cap);
                for (long i = 0; i < cap; i += LocalAttachments.ChunkSize)
                {
                    stream.Position = i;
                    stream.WriteByte((byte)++chunks);
                }
                stream.Position = cap - 1; stream.WriteByte(255);
            }
            await engine.Post(new Request(1, "attach", owner, Path: path), Capture);
            string id = answers.Last().GetProperty("value").GetProperty("id").GetString()!;
            var draft = new Draft("new", "", "friend@example.invalid", "", "", "Boundary test", "Local only");
            await engine.Post(new Request(2, "saveDraft", owner, Files: [id], Draft: draft), Capture);
            Verify(answers.Last().GetProperty("ok").GetBoolean() && service.Creates == 0 && service.Puts == 0);
            File.WriteAllBytes(path, [1]);
            await engine.Post(new Request(3, "attach", owner, Files: [id], Path: path), Capture);
            Verify(!answers.Last().GetProperty("ok").GetBoolean());
            await engine.Post(new Request(4, "send", owner, Files: [id], Draft: draft), Capture);
            Verify(answers.Last().GetProperty("ok").GetBoolean());
            Verify(service.Counted == cap && service.Sends == 1 && service.Creates == 1 && service.Puts == chunks);
            Verify(!service.BrokenRange && !service.CredentialsLeaked && service.Received.Length == 0);
            Verify(!Directory.EnumerateFiles(root, "*.payload", SearchOption.AllDirectories).Any());
            Console.WriteLine($"Verified {service.Counted} bytes across {service.Puts} upload ranges. All traffic simulated.");
            return 0;
        }
        finally
        {
            engine.Stop();
            var dir = Path.GetFullPath(root);
            if (Path.GetDirectoryName(dir) == Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath()))
                && Path.GetFileName(dir).StartsWith("LetterHybridMax-", StringComparison.Ordinal)
                && (File.GetAttributes(dir) & FileAttributes.ReparsePoint) == 0) Directory.Delete(dir, true);
        }
    }

    static async Task UploadChecks(string temp)
    {
        string root = Path.Combine(temp, "transfer");
        Directory.CreateDirectory(root);
        var bytes = new byte[LocalAttachments.ChunkSize * 2 + 159];
        new Random(135).NextBytes(bytes);
        string original = Path.Combine(root, "large.pdf"), note = Path.Combine(root, "memo.txt");
        File.WriteAllText(note, "memo");
        const string owner = MockUsers.One;
        var draft = new Draft("new", "", "test@example.invalid", "cc@example.invalid", "hidden@example.invalid", "Report", "Private message", Formatting: new([new(0, 15, 4)], null));
        var id = 0;
        foreach (var mode in new[] { "drop", "wait", "unsafe", "alreadySent", "retained", "tooBig", "repeat", "redirect", "uncertain", "reject", "reply", "replyAll", "forward" })
        {
            var service = new UploadGraph { Mode = mode };
            using var http = Local.MailHttp(service);
            var vault = new Vault(Path.Combine(root, mode));
            var shelf = new DraftShelf(vault, owner);
            MailEngine Boot() => new(http, new MockUsers(), vault, new MockPictures());
            var engine = Boot();
            var replies = new List<JsonElement>();
            void Capture(string data) { lock (replies) replies.Add(JsonSerializer.Deserialize<JsonElement>(data)); }
            async Task<JsonElement> Call(Request job)
            {
                await engine.Post(job, Capture);
                var envelope = replies.Last(v => v.GetProperty("n").GetInt64() == job.N);
                if (!envelope.GetProperty("ok").GetBoolean()) throw new Exception(job.Op + " " + envelope.GetProperty("code"));
                return envelope.GetProperty("value");
            }
            File.WriteAllBytes(original, bytes);
            var file = await Call(new(++id, "attach", owner, Path: original));
            var one = file.GetProperty("id").GetString()!;
            var small = await Call(new(++id, "attach", owner, Path: note, Files: [one]));
            string[] ids = [one, small.GetProperty("id").GetString()!];
            bool thread = mode is "reply" or "replyAll" or "forward";
            bool reply = thread && mode != "forward";
            var letter = thread ? draft with { Mode = mode, Original = "original", Folder = "inbox", ReplyAddress = draft.To } : draft;
            await Call(new(++id, "draft", owner, Draft: letter, Files: ids));
            await Call(new(++id, "saveDraft", owner, Draft: letter, Files: ids));
            Verify(service.Creates == 0 && service.Sessions == 0 && service.Puts == 0);
            Verify(!file.TryGetProperty("data", out _) && !file.TryGetProperty("path", out _));
            if (mode == "drop")
            {
                string meta = Directory.EnumerateFiles(vault.Root, "*.bin", SearchOption.AllDirectories).Single(f => Path.GetFileNameWithoutExtension(f).Length == 64);
                var raw = new Vault(Path.GetDirectoryName(meta)!).Load<Draft>(Path.GetFileNameWithoutExtension(meta));
                Verify(raw is { HadFiles: true, Attachments: null, ProtectedFiles.Length: 2 });
                Verify(!Encoding.UTF8.GetString(File.ReadAllBytes(meta)).Contains("Private message"));
            }
            File.Delete(original);
            engine.Stop();
            engine = Boot();
            var restored = await Call(new(++id, "loadDraft", owner, Mode: letter.Mode, Key: letter.Original));
            Verify(restored.GetProperty("files")[0].GetProperty("size").GetInt64() == bytes.Length);
            Verify(!restored.ToString().Contains("bWVtbw==") && !restored.ToString().Contains("contentBytes"));
            Verify(Directory.GetFiles(vault.Root, "*.payload", SearchOption.AllDirectories).Length == 1);
            Verify(Directory.GetFiles(vault.Root, "*.bin", SearchOption.AllDirectories).All(p => new FileInfo(p).Length < 100000));
            var job = new Request(++id, "send", owner, Draft: letter, Files: ids, Archive: reply, Destination: reply ? "archive" : "");
            var send = engine.Post(job, Capture);
            if (mode == "wait")
            {
                await service.Started.Task.WaitAsync(TimeSpan.FromSeconds(3));
                await engine.Post(new(++id, "cancelUpload", MockUsers.Two, Key: job.N.ToString()), Capture);
                await engine.Post(new(++id, "cancelUpload", owner, Key: "99999"), Capture);
                Verify(!send.IsCompleted);
                await engine.Post(new(++id, "cancelUpload", owner, Key: job.N.ToString()), Capture);
            }
            await send;
            var result = replies.Last(v => v.GetProperty("n").GetInt64() == job.N);
            var success = mode == "drop" || thread;
            Verify(result.GetProperty("ok").GetBoolean() == success);
            Verify(service.Creates == 1 && !service.CredentialsLeaked && !service.BrokenRange);
            Verify(service.Moves == (reply ? 1 : 0));
            Verify(!replies.Any(v => v.ToString().Contains("authtoken=")));
            if (success)
            {
                Verify(service.Received.ToArray().SequenceEqual(bytes) && service.Sends == 1 && service.Small == 1);
                Verify(service.Probes == (mode == "drop" ? 1 : 0));
                Verify(shelf.Load(letter.Mode, letter.Original) == null && !Directory.EnumerateFiles(vault.Root, "*.payload", SearchOption.AllDirectories).Any());
                Verify(service.CreatePath == (mode switch
                {
                    "reply" => "me/messages/original/createReply",
                    "replyAll" => "me/messages/original/createReplyAll",
                    "forward" => "me/messages/original/createForward",
                    _ => "me/messages"
                }));
                Verify(SentHtml(JsonSerializer.Deserialize<JsonElement>(service.Payload)).Contains("<u>Private message</u>"));
                Verify(service.Payload.Contains("hidden@example.invalid"));
                Verify(replies.Any(v => v.GetProperty("op").GetString() == "uploadProgress" && !v.GetProperty("value").GetProperty("canCancel").GetBoolean()));
                await engine.Post(job, Capture);
                Verify(service.Sends == 1 && service.Creates == 1);
            }
            else
            {
                Verify(service.Deletes == (mode is "uncertain" or "alreadySent" ? 0 : 1));
                Verify(service.Sends == (mode is "uncertain" or "reject" ? 1 : 0));
                if (mode == "wait") Verify(result.GetProperty("code").GetString() == "cancelled");
                if (mode == "uncertain") Verify(result.GetProperty("code").GetString() == "uncertain");
                if (mode is "unsafe" or "alreadySent" or "retained") Verify(service.Puts == 0);
                if (mode is "alreadySent" or "retained") Verify(result.GetProperty("message").GetString()!.Contains("temporary draft"));
                Verify(shelf.Load(letter.Mode, letter.Original)?.Attachments?.Length == 2);
                await Call(new(++id, "discard", owner, Draft: letter));
                Verify(!Directory.EnumerateFiles(vault.Root, "*.payload", SearchOption.AllDirectories).Any());
            }
            engine.Stop();
        }
    }
}
