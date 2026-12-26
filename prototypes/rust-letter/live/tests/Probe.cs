using System.Text.Json;
namespace Letter;

// This gate is present even if the application accidentally tries to submit
// a mutation. Only folder discovery's read-only batch and GET may reach Graph.
internal sealed class ReadOnlyHttp : HttpClientHandler
{
    public int reads = 0, batches = 0, blocked = 0;
    internal ReadOnlyHttp() { AllowAutoRedirect = false; UseCookies = false; }
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var url = request.RequestUri!;
        bool safe = url.Scheme == "https" && url.Host == "graph.microsoft.com" && url.Port == 443 && url.AbsolutePath.StartsWith("/v1.0/");
        if (request.Method == HttpMethod.Get) reads++;
        else if (request.Method == HttpMethod.Post && url.AbsolutePath == "/v1.0/$batch")
        {
            using var doc = JsonDocument.Parse(await request.Content!.ReadAsByteArrayAsync(ct));
            foreach (var row in doc.RootElement.GetProperty("requests").EnumerateArray())
                safe &= row.GetProperty("method").GetString() == "GET" && row.GetProperty("url").GetString()!.StartsWith("/me/mailFolders/");
            batches++;
        }
        else safe = false;
        if (!safe) { blocked++; throw new InvalidOperationException(); }
        return await base.SendAsync(request, ct);
    }
}

internal sealed class ExistingOnly(MicrosoftAccounts accounts) : IAccounts
{
    public Profiles Profiles => accounts.Profiles;
    public string Alias(Account account) => accounts.Alias(account);
    public string Preferred => accounts.Preferred;
    public Task<string> Access(string id, CancellationToken token) => accounts.Access(id, token);
    public Task<Account> Connect(string id, string expected, CancellationToken token) => throw new InvalidOperationException();
    public Task Disconnect(string id, CancellationToken token) => throw new InvalidOperationException();
    public void Cancel() { }
}
internal static class Probe
{
    internal static MailEngine ReadOnlyUi()
    {
        var http = Local.MailHttp(new ReadOnlyHttp());
        var accounts = new ExistingOnly(new MicrosoftAccounts(Local.Hybrid, Local.Original, http));
        // Test the reader with no external network requests for pictures.
        return new MailEngine(http, accounts, new Vault(Path.Combine(Path.GetTempPath(), "Letter-readonly-" + Guid.NewGuid().ToString("N"))), new PrivateImages(() => null));
    }
    internal static async Task<int> Run(bool pictures)
    {
        string? subject = Environment.GetEnvironmentVariable("LETTER_TEST_SUBJECT")?.Trim();
        if (pictures && string.IsNullOrEmpty(subject))
        {
            Console.Error.WriteLine("Set LETTER_TEST_SUBJECT to the subject of an already-read test message.");
            return 2;
        }
        var gate = new ReadOnlyHttp();
        using var http = Local.MailHttp(gate);
        var auth = new MicrosoftAccounts(Local.Hybrid, Local.Original, http);
        Observe.Sample? sample = null; Task? task = null;
        using var end = new CancellationTokenSource();
        var images = new PrivateImages(observe: (id, session) =>
        {
            sample = new Observe.Sample([id], session);
            task = Task.Run(() => sample.Track(end.Token));
        });
        var service = new MailEngine(http, auth, Local.Hybrid, images);
        long num = 0;
        async Task<List<JsonElement>> Query(Request r)
        {
            var replies = new List<JsonElement>();
            await service.Post(r, wire =>
            {
                using var d = JsonDocument.Parse(wire);
                replies.Add(d.RootElement.Clone());
            });
            if (replies.Count == 0 || replies.Any(v => !v.GetProperty("ok").GetBoolean()))
            {
                Console.WriteLine(r.Op + " failed " + (replies.LastOrDefault().TryGetProperty("code", out var c) ? c.GetString() : "missing"));
                throw new InvalidOperationException();
            }
            return replies.Select(v => v.GetProperty("value")).ToList();
        }
        try
        {
            var boot = (await Query(new Request(++num, "boot")))[0];
            Console.WriteLine("Linked Microsoft profiles " + boot.GetProperty("accounts").GetArrayLength() + ", protected tunnel " + images.Available);
            int n = 0, count = 0, failed = 0;
            foreach (var a in auth.Profiles.Accounts)
            {
                n++;
                try
                {
                    var folders = (await Query(new Request(++num, "folders", a.Id)))[0].GetProperty("folders");
                    string folder = folders.EnumerateArray().First(x => x.GetProperty("role").GetString() == "inbox").GetProperty("id").GetString()!;
                    var page = (await Query(new Request(++num, "list", a.Id, folder, "inbox")))[0];
                    var rows = page.GetProperty("items");
                    var next = page.GetProperty("next").GetString()!;
                    Console.WriteLine("Profile " + n + " folders " + folders.GetArrayLength() + " messages " + rows.GetArrayLength() + " additional page " + (next.Length > 0));
                    if (next.Length > 0)
                    {
                        var more = (await Query(new Request(++num, "more", a.Id, folder, "inbox", Next: next)))[0];
                        Console.WriteLine("Next page " + more.GetProperty("items").GetArrayLength());
                    }
                    if (pictures && count == 0)
                    {
                        foreach (var item in rows.EnumerateArray())
                        {
                            if (!item.GetProperty("read").GetBoolean() || !string.Equals(item.GetProperty("subject").GetString(), subject, StringComparison.Ordinal)) continue;
                            count++;
                            var result = await Query(new Request(++num, "read", a.Id, folder, item.GetProperty("id").GetString()!));
                            var first = result[0]; var last = result[^1];
                            bool usable = last.GetProperty("scene").GetString()!.Length > 400;
                            Console.WriteLine("Requested video email rendered=" + usable + " first response " + first.GetProperty("status") + " remote " + last.GetProperty("remote") + " loaded " + last.GetProperty("received") + " links " + last.GetProperty("links").GetArrayLength() + " status " + last.GetProperty("status"));
                            if (!usable) failed++;
                            break;
                        }
                    }
                }
                catch (Exception e) { failed++; Console.WriteLine("Profile " + n + " error " + e.GetType().Name); }
            }
            end.Cancel();
            if (task != null) await task;
            var seen = sample?.Categories(null, false) ?? [];
            Console.WriteLine("Graph reads " + gate.reads + ", read-only batches " + gate.batches + ", rejected mutations " + gate.blocked + ", helper interfaces " + string.Join(",", seen));
            return n == 0 || failed != 0 || gate.blocked > 0 || seen.Any(s => s != "vpn") || pictures && count == 0 ? 1 : 0;
        }
        finally { service.Stop(); end.Cancel(); }
    }
}
