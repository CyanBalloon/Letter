using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Letter;

internal static partial class Checks
{
    static async Task ImageChecks(string temp)
    {
        const string a = MockUsers.One, b = MockUsers.Two;
        const string sender = "person0@example.invalid";
        var graph = new FakeGraph();
        using var http = Local.MailHttp(graph);
        var users = new MockUsers();
        var vault = new Vault(Path.Combine(temp, "image-access"));
        var vpn = new MockPictures { Available = false, delay = 1 };
        var direct = new MockPictures { delay = 1 };
        MailEngine Create() => new(http, users, vault, vpn, direct: direct);
        var engine = Create();
        long n = 0;
        var open = new Request(0, "read", a, "inbox", "A-0");
        var next = open with { Key = "A-8" };
        var once = open with { Cached = true, ImageAction = "once" };
        var allow = new Request(0, "imageRule", a, "inbox", "A-0", Query: sender, Mode: "allow");
        var remove = allow with { Mode = "remove", Key = "", Folder = "" };
        async Task<JsonElement> Run(Request request, bool success = true)
        {
            var events = new List<JsonElement>();
            await engine.Post(request with { N = ++n }, wire => events.Add(JsonSerializer.Deserialize<JsonElement>(wire)));
            if (request.Op is "prefs" or "resetReader") { Verify(events.Count == 0); return default; }
            var last = events.Last();
            Verify(last.GetProperty("ok").GetBoolean() == success);
            if (!success) return last;
            if (request.Op == "read") Verify(events.First().GetProperty("op").GetString() == "read");
            return last.GetProperty("value");
        }
        async Task Check(Request request, string route, string state)
        {
            var value = await Run(request);
            Verify(value.GetProperty("imageRoute").GetString() == route);
            Verify(value.GetProperty("status").GetString() == state);
            if (state is "offline" or "disabled") Verify(value.GetProperty("received").GetInt32() == 0);
            if (state == "ok") Verify(value.GetProperty("received").GetInt32() > 0);
        }

        try
        {
            await Run(once, false);
            await Run(allow, false);
            await Check(open, "vpn", "offline");
            await Check(open with { Cached = true, ImageAction = "retry" }, "vpn", "offline");
            Verify(vpn.count == 2 && direct.count == 0);
            await Run(allow with { Account = b }, false);
            await Run(allow with { Key = "A-8" }, false);
            await Run(allow with { Query = "person1@example.invalid" }, false);
            await Run(once with { Folder = "archive" }, false);
            await Run(once with { Key = "A-8" }, false);
            await Check(once, "once", "ok");
            await Check(open with { Cached = true, Width = 400, Dark = false }, "once", "ok");
            Verify(direct.count == 1 && vpn.count == 2);
            Verify(!(await Run(new(0, "health"))).GetProperty("vpn").GetBoolean());
            Verify(vault.Load<Prefs>("preferences")?.ImageSenders == null);
            await Check(next, "vpn", "offline"); // Same address, different message
            await Check(open, "vpn", "offline");
            Verify(direct.count == 1);
            await Check(once, "once", "ok");
            await Run(new(0, "resetReader"));
            await Check(open with { Cached = true }, "vpn", "offline");
            Verify(direct.count == 2);

            vpn.Available = true;
            vpn.partial = true;
            await Check(open, "vpn", "partial");
            Verify(direct.count == 2);
            await Check(once, "once", "ok");
            vpn.partial = false;
            await Check(open, "vpn", "ok");
            Verify(direct.count == 3 && vpn.count == 7);
            vpn.Available = false;
            await Check(open with { Cached = true }, "vpn", "offline");
            await Run(allow with { Query = sender.ToUpperInvariant() });
            await Check(open with { Cached = true }, "sender", "ok");
            await Check(next, "sender", "ok");
            await Check(open with { Account = b, Key = "B-0" }, "vpn", "offline");
            await Check(open with { Key = "A-4" }, "vpn", "offline");
            Verify(direct.count == 5);
            await Run(new(0, "prefs", a, Dark: false));
            engine.Stop();
            engine = Create();
            var accounts = (await Run(new(0, "boot"))).GetProperty("accounts");
            Verify(accounts[0].GetProperty("imageSenders")[0].GetString() == sender);
            Verify(accounts[1].GetProperty("imageSenders").GetArrayLength() == 0);
            await Check(next, "sender", "ok");
            await Check(open with { Images = false }, "vpn", "disabled");
            await Run(new(0, "prefs", a, Options: new JsonObject { ["privatePictures"] = false }));
            await Check(open, "vpn", "disabled");
            await Check(once, "vpn", "disabled");
            await Run(allow, false);
            Verify(direct.count == 6);
            await Run(new(0, "prefs", a, Options: new JsonObject { ["privatePictures"] = true }));
            await Check(open, "sender", "ok");
            await Run(remove);
            await Check(open with { Cached = true }, "vpn", "offline");
            Verify(direct.count == 7 && vault.Load<Prefs>("preferences")?.ImageSenders == null);

            // Cancellation must suppress stale completion after navigation or revocation.
            direct.delay = 5000;
            async Task Cancel(Request request, Request interrupt)
            {
                direct.began = new(TaskCreationOptions.RunContinuationsAsynchronously);
                var events = new List<string>();
                var pending = engine.Post(request with { N = ++n }, events.Add);
                await direct.began.Task.WaitAsync(TimeSpan.FromSeconds(3));
                Verify(events.Count == 1 && events[0].Contains(@"""status"":""pending"""));
                await Run(interrupt);
                await pending.WaitAsync(TimeSpan.FromSeconds(2));
                Verify(!events.Any(wire => wire.Contains(@"""op"":""pictures""")));
            }
            await Cancel(once, next);
            await Run(allow with { Key = "A-8" });
            await Cancel(next with { Cached = true }, remove);
            await Check(next with { Cached = true }, "vpn", "offline");
            await Run(allow with { Key = "A-8" });
            await Run(remove);
            direct.delay = 1;
            vpn.Available = true;
            vpn.partial = true;
            graph.pictureBody = """<p>Story</p><img src="https://site.invalid/logo"><img src="https://site.invalid/video">""";
            var partial = await Run(open);
            Verify(partial.GetProperty("received").GetInt32() == 1 && partial.GetProperty("remote").GetInt32() == 2);
            int requests = direct.count;
            var completed = await Run(once);
            Verify(completed.GetProperty("received").GetInt32() == 2 && direct.count == requests + 1);
            Verify(direct.seen is ["https://site.invalid/video"]);
            var reopened = await Run(open);
            Verify(reopened.GetProperty("received").GetInt32() == 1 && direct.count == requests + 1);
            Verify(reopened.GetProperty("imageRoute").GetString() == "vpn");
            await Run(allow);
            await Run(new(0, "disconnect", a));
            Verify(vault.Load<Prefs>("preferences")?.ImageSenders == null);
            Verify(vault.Load<Prefs>("preferences")?.DirectImageSenders == null);

            // Old "Always show" entries survive as VPN-only, even on a fresh
            // start. The explicit direct grant is per account and per address.
            engine.Stop();
            users = new MockUsers();
            vault.Save("preferences", new Prefs(Options: Workspace.Defaults(new()),
                ImageSenders: new() { [a] = [sender] }));
            engine = Create();
            vpn.partial = false;
            vpn.Available = false;
            requests = direct.count;
            graph.pictureBody = """
                <img src="https://site.invalid/cover.jpg">
                <img src="https://site.invalid/one" width="1" height="1">
                <img src="https://site.invalid/open.gif?delivery=123">
                """;
            var prior = (await Run(new(0, "boot"))).GetProperty("accounts")[0];
            Verify(prior.GetProperty("imageSenders")[0].GetString() == sender &&
                prior.GetProperty("directSenders").GetArrayLength() == 0);
            var blocked = await Run(open);
            Verify(blocked.GetProperty("imageRoute").GetString() == "vpn" && direct.count == requests);
            Verify(blocked.GetProperty("blockedTrackers").GetInt32() == 2 && !blocked.GetProperty("caution").GetBoolean());
            Verify(vpn.seen is ["https://site.invalid/cover.jpg"]);
            await Check(once, "once", "ok");
            Verify(direct.seen is ["https://site.invalid/cover.jpg"]);
            await Run(allow);
            await Check(next, "sender", "ok");
            Verify(direct.count == requests + 2 && direct.seen is ["https://site.invalid/cover.jpg"]);
            graph.pictureBody += """<a href="https://other.invalid">site.invalid</a>""";
            var suspicious = await Run(open);
            Verify(suspicious.GetProperty("caution").GetBoolean() && suspicious.GetProperty("linkAlerts").GetInt32() == 1);
            Verify(suspicious.GetProperty("imageRoute").GetString() == "vpn" && direct.count == requests + 2);
            await Run(allow, false);
            await Check(open with { Cached = true, ImageAction = "retry" }, "vpn", "offline");
            Verify(direct.count == requests + 2);
            graph.pictureBody = """<p>Only a tracker</p><img src="https://site.invalid/pixel.gif">""";
            int before = vpn.count;
            var only = await Run(next);
            Verify(only.GetProperty("blockedTrackers").GetInt32() == 1 && only.GetProperty("remote").GetInt32() == 0);
            Verify(!only.GetProperty("canLoadDirect").GetBoolean() && before == vpn.count && direct.count == requests + 2);
            await Run(remove);
            Verify(vault.Load<Prefs>("preferences") is { ImageSenders: null, DirectImageSenders: null });

            // The buttons are available even after a successful VPN fetch.
            // Distinct image bytes reveal any cross-route cache reuse.
            graph.pictureBody = """<img src="https://site.invalid/photo.jpg">""";
            vpn.Available = true;
            const string directPixels = "R0lGODlhAQABAIAAAAAAAP///ywAAAAAAQABAAACAUwAOw==";
            direct.picture = "data:image/gif;base64," + directPixels;
            bool HasDirect(JsonElement view) => view.GetProperty("scene").GetString()!.Contains(directPixels);
            await Check(open, "vpn", "ok");
            int viaVpn = vpn.count, viaDirect = direct.count;
            var refreshed = await Run(once);
            Verify(HasDirect(refreshed) && refreshed.GetProperty("imageRoute").GetString() == "once");
            Verify(direct.count == viaDirect + 1 && vpn.count == viaVpn);
            Verify(HasDirect(await Run(open with { Cached = true, Width = 502 })));
            Verify(!HasDirect(await Run(next)) && !HasDirect(await Run(open)));
            Verify(vpn.count == viaVpn + 1 && direct.count == viaDirect + 1);
            await Run(allow);
            Verify(HasDirect(await Run(open with { Cached = true })));
            Verify(HasDirect(await Run(next)));
            Verify(direct.count == viaDirect + 3 && vpn.count == viaVpn + 1);
            await Run(remove);
            Verify(!HasDirect(await Run(next with { Cached = true })));

            // A direct error never starts another VPN fetch. Keep what was
            // already visible until the user asks to try the direct route again.
            await Check(open, "vpn", "ok");
            viaVpn = vpn.count;
            direct.partial = true;
            var kept = await Run(once);
            Verify(!HasDirect(kept) && kept.GetProperty("received").GetInt32() == 1);
            Verify(kept.GetProperty("status").GetString() == "retained" && vpn.count == viaVpn);
            direct.partial = false;
            Verify(HasDirect(await Run(once with { ImageAction = "retry" })));
            viaDirect = direct.count;
            await Run(allow);
            await Check(open with { Cached = true }, "sender", "ok");
            Verify(direct.count == viaDirect && vpn.count == viaVpn);
            await Run(remove);

            // Both inline choices can interrupt an in-flight VPN download. No
            // cancelled read may publish a later error or replace the new view.
            graph.pictureBody = """<img src="https://site.invalid/slow.jpg">""";
            vpn.delay = 5000;
            async Task SwitchDuringLoad(bool remember)
            {
                vpn.began = new(TaskCreationOptions.RunContinuationsAsynchronously);
                var events = new List<JsonElement>();
                var pending = engine.Post(open with { N = ++n }, w => events.Add(JsonSerializer.Deserialize<JsonElement>(w)));
                await vpn.began.Task.WaitAsync(TimeSpan.FromSeconds(3));
                Verify(events.Count == 1 && events[0].GetProperty("value").GetProperty("canLoadDirect").GetBoolean());
                if (remember) await Run(allow);
                var result = await Run(remember ? open with { Cached = true } : once);
                Verify(HasDirect(result) && result.GetProperty("imageRoute").GetString() == (remember ? "sender" : "once"));
                await pending.WaitAsync(TimeSpan.FromSeconds(2));
                Verify(events.Count == 1);
            }
            await SwitchDuringLoad(false);
            await SwitchDuringLoad(true);
            await Run(remove);
            vpn.delay = 1;
            await Check(next, "vpn", "ok");
        }
        finally { engine.Stop(); }
        await DirectTransportChecks();
    }

    sealed class PictureServer : HttpMessageHandler
    {
        internal readonly System.Collections.Concurrent.ConcurrentBag<HttpRequestMessage> calls = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            calls.Add(request);
            var response = request.RequestUri!.AbsolutePath switch
            {
                "/redirect" => new HttpResponseMessage(HttpStatusCode.Redirect)
                    { Headers = { Location = new Uri("https://other.invalid/target") } },
                "/html" => new HttpResponseMessage { Content = new StringContent("<html>Challenge</html>") },
                "/huge" => new HttpResponseMessage { Content = new ByteArrayContent(new byte[2097153]) },
                _ => new HttpResponseMessage { Content = new ByteArrayContent("GIF89a-test"u8.ToArray()) }
            };
            return Task.FromResult(response);
        }
    }
    static async Task DirectTransportChecks()
    {
        // Match the x64 Windows SDK MIB_IF_ROW2 layout before making any native call.
        Verify(Marshal.SizeOf<DirectInterface.InterfaceRow>() == 1352);
        Verify(Marshal.OffsetOf<DirectInterface.InterfaceRow>("Flags").ToInt32() == 1152);
        var hardware = new DirectInterface.InterfaceRow { Flags = 1, Status = 1, Type = 71 };
        Verify(DirectInterface.Hardware(hardware));
        Verify(!DirectInterface.Hardware(hardware with { Flags = 0 }));
        Verify(!DirectInterface.Hardware(hardware with { Flags = 3 }));
        Verify(!DirectInterface.Hardware(hardware with { Type = 131 }));
        Verify(!DirectInterface.Hardware(hardware with { TunnelType = 2 }));
        Verify(!DirectInterface.Hardware(hardware with { Status = 2 }));

        // Exercise real Windows socket selection locally. Bind does not send
        // packets, issue DNS queries or retrieve email.
        var routes = DirectInterface.Available();
        foreach (var route in routes)
        {
            using var socket = new Socket(route.Source.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
            route.Bind(socket);
            Verify(route.Matches(socket) && !socket.Connected);
            Verify(!(route with { Id = Guid.NewGuid() }).Active());
            Verify(ExpressVpn.Active()?.Index != route.Index);
        }
        Console.WriteLine($"Direct image socket bindings checked without sending traffic: {routes.Length}.");
        foreach (var addr in new[] { "10.0.0.4", "127.0.0.1", "169.254.169.254", "172.31.42.1", "100.64.33.1",
            "192.168.0.1", "0.0.0.0", "198.18.0.1", "::1", "fc00::1", "fe80::1", "::ffff:10.0.0.1", "2001:db8::1", "2002::1" })
            Verify(!DirectImages.Public(IPAddress.Parse(addr)));
        Verify(DirectImages.Public(IPAddress.Parse("1.1.1.1")));
        Verify(DirectImages.Public(IPAddress.Parse("2606:4700:4700::1111")));
        using var handler = DirectImages.Transport();
        Verify(!handler.UseCookies && !handler.UseProxy && !handler.AllowAutoRedirect && handler.ConnectCallback != null &&
               handler.ActivityHeadersPropagator == null && handler.Credentials == null);
        foreach (var address in new[] { "", "John <j@example.invalid>", "a@example.invalid,b@example.invalid", "@example.invalid",
            "someone@example.invalid\r\n", "a\u202e@example.invalid", "bad", "*", "a@localhost" })
            Verify(MailEngine.ImageAddress(address) == "");
        Verify(MailEngine.ImageAddress("Me+news@Example.invalid") == "me+news@example.invalid");
        var server = new PictureServer();
        var direct = new DirectImages(() => server);
        foreach (string url in new[] { "http://site.invalid/a", "https://127.0.0.1/a", "https://local.home.arpa/a",
            "https://a.local/a", "https://user:pass@site.invalid/a", "file:///a", "https://site.invalid:444/a", "https://site.invalid/\ra" })
            Verify((await direct.Retrieve([url], default)).State == "invalid");
        Verify((await direct.Retrieve(Enumerable.Repeat("https://site.invalid/a", 21).ToArray(), default)).State == "invalid");
        Verify(server.calls.IsEmpty);
        var urls = new[] { "one", "two", "redirect", "html", "huge" }.Select(path => "https://site.invalid/" + path).ToArray();
        var seen = new List<int>();
        var batch = await direct.Retrieve(urls, default, step => seen.Add(step.Count));
        Verify(batch.State == "partial" && batch.Images.Count == 2 && seen.Count > 0 && seen[0] == 1);
        Verify(server.calls.Count == 5 && server.calls.All(r => r.Method == HttpMethod.Get && r.RequestUri!.Host == "site.invalid"
            && r.Headers.Authorization == null && r.Headers.Referrer == null && !r.Headers.Contains("Cookie")
            && r.Headers.Accept.Any(a => a.MediaType == "image/webp")));
        string large = "data:image/png;base64," + Convert.ToBase64String(new byte[2 * 1024 * 1024]);
        var combined = Images.Combine(new() { ["1"] = large, ["2"] = large, ["3"] = large },
            new() { ["4"] = large, ["5"] = large });
        Verify(combined.Count == 4 && combined.ContainsKey("4"));
    }
}
