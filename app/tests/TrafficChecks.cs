using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Letter;

internal static partial class Checks
{
    sealed class TrafficHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> run)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
            => run(request, ct);
    }

    static async Task CheckTraffic()
    {
        static HttpResponseMessage Data(object value) => new(HttpStatusCode.OK) { Content = JsonContent.Create(value) };
        static HttpResponseMessage Busy(int seconds)
        {
            var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests) { Content = new StringContent("{}") };
            response.Headers.RetryAfter = new(TimeSpan.FromSeconds(seconds));
            return response;
        }
        var traffic = new GraphMailbox.Session();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int started = 0;
        using var limited = new HttpClient(new TrafficHandler(async (_, ct) =>
        {
            Interlocked.Increment(ref started);
            await release.Task.WaitAsync(ct);
            return Data(new { mail = "test@example.invalid" });
        }));
        Task<Contact> Read(GraphMailbox.Session limiter, CancellationToken token = default) =>
            new GraphMailbox(limited, "test", token, sharedSession: limiter).Profile();
        var reads = Enumerable.Range(0, 3).Select(_ => Read(traffic)).ToArray();
        Verify(started == 3);
        using var cancel = new CancellationTokenSource();
        var batch = new GraphMailbox(limited, "test", cancel.Token, sharedSession: traffic).Folders();
        // A pending batch must leave the fourth slot available to the reader.
        var foreground = Read(traffic);
        Verify(started == 4 && !batch.IsCompleted);
        var waiting = Read(traffic);
        var independent = Read(new());
        Verify(started == 5 && !waiting.IsCompleted);
        cancel.Cancel();
        try { await batch; Verify(false); } catch (OperationCanceledException) { }
        release.SetResult();
        await Task.WhenAll([.. reads, foreground, waiting, independent]).WaitAsync(TimeSpan.FromSeconds(3));
        Verify(started == 6);

        // Both a 429 on the entire batch and a 429 nested in a 200 response.
        var calls = new List<string[]>();
        using var mixed = new HttpClient(new TrafficHandler(async (request, ct) =>
        {
            if (request.Method == HttpMethod.Get) return Data(new { value = Array.Empty<object>() });
            var doc = await request.Content!.ReadFromJsonAsync<JsonElement>(ct);
            var rows = doc.GetProperty("requests").EnumerateArray().ToArray();
            Verify(rows.All(r => r.GetProperty("method").GetString() == "GET"));
            calls.Add(rows.Select(r => r.GetProperty("id").GetString()!).ToArray());
            return calls.Count switch
            {
                1 => Busy(0),
                2 => Data(new { responses = new object[] {
                    new { id = "inbox", status = 200, body = new { id = "in", displayName = "Inbox" } },
                    new { id = "archive", status = 429, headers = new Dictionary<string,string> { ["retry-after"] = "0" } }
                }}),
                _ => Data(new { responses = new[] { new { id = "archive", status = 200,
                    body = new { id = "arc", displayName = "Archive" } } } })
            };
        }));
        var folders = await new GraphMailbox(mixed, "test", default).Folders();
        Verify(calls.Count == 3 && calls[0].SequenceEqual(calls[1]) && calls[2].SequenceEqual(["archive"]));
        Verify(folders.Select(f => f.Id).SequenceEqual(["in","arc"]));

        // A rejected write is never replayed. Its cooldown also applies to
        // other operations, with immediate cancellation of an obsolete read.
        int requests = 0;
        using var throttled = new HttpClient(new TrafficHandler((request, _) =>
        {
            requests++;
            return Task.FromResult(request.Method == HttpMethod.Patch ? Busy(1) : Data(new { mail = "test@example.invalid" }));
        }));
        var clock = Stopwatch.StartNew();
        var box = new GraphMailbox(throttled, "test", default, sharedSession: traffic);
        try { await box.Update("id", true, null); Verify(false); }
        catch (GraphError e) { Verify(e.Status == 429 && requests == 1); }
        using var obsolete = new CancellationTokenSource();
        var prior = new GraphMailbox(throttled, "test", obsolete.Token, sharedSession: traffic).Profile();
        obsolete.Cancel();
        try { await prior; Verify(false); } catch (OperationCanceledException) { }
        Verify(requests == 1);
        await box.Profile();
        Verify(clock.ElapsedMilliseconds >= 950 && requests == 2);

        int retries = 0;
        using var retry = new HttpClient(new TrafficHandler((_, _) => Task.FromResult(++retries == 1
            ? Busy(0) : Data(new { mail = "test@example.invalid" }))));
        await new GraphMailbox(retry, "test", default).Profile();
        Verify(retries == 2);
        using var denied = new HttpClient(new TrafficHandler((_, _) => Task.FromResult(Busy(0))));
        try { await new GraphMailbox(denied, "test", default).Folders(); Verify(false); }
        catch (GraphError e) { Verify(e.Status == 429); }
        traffic.Traffic.Throttle(new(DateTimeOffset.UtcNow.AddMinutes(2)), 0);
        try { await box.Profile(); Verify(false); }
        catch (GraphError e) { Verify(e.Status == 429 && requests == 2); }
    }

    static async Task CheckFolderChanges()
    {
        const string root = "https://graph.microsoft.com/v1.0/me/mailFolders/delta";
        static HttpResponseMessage Json(object data) => new(HttpStatusCode.OK) { Content = JsonContent.Create(data) };
        static HttpResponseMessage Page(string token, params object[] rows) => Json(new Dictionary<string, object>
        {
            ["value"] = rows,
            [token.StartsWith("page") ? "@odata.nextLink" : "@odata.deltaLink"] = root + "?" + token
        });
        var inbox = new { id = "in", displayName = "Boîte de réception", parentFolderId = "root", unreadItemCount = 3 };
        var batch = new { responses = new[] { new { id = "inbox", status = 200, body = inbox } } };
        var requests = new List<string>();
        var state = new GraphMailbox.Session();
        int tries = 0, updates = 0;
        using var http = new HttpClient(new TrafficHandler((request, _) =>
        {
            var uri = request.RequestUri!;
            requests.Add(uri.PathAndQuery);
            if (uri.AbsolutePath.EndsWith("/$batch")) return Task.FromResult(Json(batch));
            Verify(uri.GetLeftPart(UriPartial.Path) == root);
            return Task.FromResult(uri.Query switch
            {
                "?page1" => Page("v1", new { id = "box", displayName = "Travel", parentFolderId = "root" },
                    new { id = "hide", displayName = "Hidden", parentFolderId = "root", isHidden = true }),
                "?v1" => Page("page2", new { id = "in", unreadItemCount = 1 },
                    new { id = "kid", displayName = "Renamed" }),
                "?page2" when ++tries == 1 => throw new HttpRequestException("Simulated interrupted sync"),
                "?page2" => Page("v2", new { id = "kid", parentFolderId = "root" },
                    new Dictionary<string, object> { ["id"] = "box", ["@removed"] = new { reason = "deleted" } }),
                "?v2" => new HttpResponseMessage(HttpStatusCode.Gone) { Content = new StringContent("{}") },
                _ when uri.Query.Contains("$select=") && ++updates == 1 =>
                    Page("page1", inbox, new { id = "kid", displayName = "Tickets", parentFolderId = "box" }),
                _ when uri.Query.Contains("$select=") => Page("new", inbox),
                _ => throw new InvalidOperationException("Unexpected folder request")
            });
        }));
        Task<Folder[]> Sync() => new GraphMailbox(http, "test", default, sharedSession: state).Folders();
        var first = await Sync();
        Verify(requests.Count == 3 && first.Length == 3 && first[0].Role == "inbox" && first[0].Unread == 3);
        Verify(first[2] is { Id: "kid", Depth: 1 } && first.All(f => f.Id != "hide"));
        try { await Sync(); Verify(false); } catch (HttpRequestException) { }
        Verify(state.Index!.Link.EndsWith("?v1") && state.Index.Nodes["in"].Unread == 3);
        var changed = await Sync();
        Verify(requests.Count == 7 && requests[3] == requests[5]);
        Verify(changed.Length == 2 && changed[0].Unread == 1 && changed[1] is { Name: "Renamed", Depth: 0 });
        var fresh = await Sync();
        Verify(requests.Count == 10 && fresh.Length == 1 && state.Index.Link.EndsWith("?new"));

        // An unsupported endpoint or an untrusted cursor must not be
        // followed, and must not prevent ordinary folder reads.
        foreach (bool unsupported in new[] { true, false })
        {
            var session = new GraphMailbox.Session();
            int deltaCalls = 0, walks = 0;
            using var fallback = new HttpClient(new TrafficHandler((request, _) =>
            {
                var uri = request.RequestUri!;
                Verify(uri.Host == "graph.microsoft.com");
                if (uri.AbsolutePath.EndsWith("/$batch")) return Task.FromResult(Json(batch));
                if (uri.AbsolutePath.EndsWith("/delta"))
                {
                    deltaCalls++;
                    return Task.FromResult(unsupported ? new HttpResponseMessage(HttpStatusCode.Forbidden) { Content = new StringContent("{}") }
                        : Json(new Dictionary<string, object> { ["value"] = new[] { inbox }, ["@odata.nextLink"] = "https://example.invalid/mail" }));
                }
                Verify(uri.AbsolutePath.EndsWith("/me/mailFolders"));
                walks++;
                return Task.FromResult(Json(new { value = new[] { inbox } }));
            }));
            var box = new GraphMailbox(fallback,"test",default,sharedSession:session);
            Verify((await box.Folders()).Single().Id == "in");
            Verify((await box.Folders()).Single().Id == "in");
            Verify(deltaCalls == 1 && walks == 2 && session.Index == null);
        }
    }
}
