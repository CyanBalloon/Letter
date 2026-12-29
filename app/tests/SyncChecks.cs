using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Letter;

internal sealed class SettingsGraph : HttpMessageHandler
{
    internal readonly Dictionary<string, string> Properties = new();
    internal int Writes, Reads, Revision;
    internal string? Newer;
    internal JsonNode? UnexpectedFields;
    internal bool Offline, Denied, NoETag;
    internal static bool Handles(HttpRequestMessage request) => request.RequestUri!.AbsolutePath == "/v1.0/me/mailFolders/inbox";
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => Respond(request, ct);
    internal async Task<HttpResponseMessage> Respond(HttpRequestMessage request, CancellationToken ct)
    {
        if (!Handles(request) || request.RequestUri!.Host != "graph.microsoft.com") throw new InvalidOperationException("Only mailbox settings may sync.");
        var token = request.Headers.Authorization!.Parameter!;
        if (Offline) throw new HttpRequestException();
        if (Denied) return new(HttpStatusCode.Forbidden);
        if (request.Method == HttpMethod.Get)
        {
            Reads++;
            if (!Uri.UnescapeDataString(request.RequestUri.Query).Contains("singleValueExtendedProperties($filter=id eq '" + DeviceSync.Property + "')"))
                throw new InvalidOperationException("Unexpected property");
            var body = new JsonObject { ["id"] = "inbox" };
            if (!NoETag) body["@odata.etag"] = $"W/\"{Revision}\"";
            if (Properties.TryGetValue(token, out var text))
                body["singleValueExtendedProperties"] = new JsonArray(new JsonObject { ["id"] = DeviceSync.Property, ["value"] = text });
            if (UnexpectedFields != null) body["singleValueExtendedProperties"] = UnexpectedFields.DeepClone();
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(body) };
        }
        if (request.Method != HttpMethod.Patch) throw new InvalidOperationException();
        if (Newer != null) { Properties[token] = Newer; Newer = null; Revision++; }
        if (!NoETag && request.Headers.IfMatch.Single().ToString() != $"W/\"{Revision}\"") return new(HttpStatusCode.PreconditionFailed);
        var patch = JsonNode.Parse(await request.Content!.ReadAsStringAsync(ct))!.AsObject();
        if (patch.Count != 1 || patch["singleValueExtendedProperties"] is not JsonArray all || all.Count != 1 ||
            (string?)all[0]?["id"] != DeviceSync.Property) throw new InvalidOperationException("Unexpected payload");
        Properties[token] = all[0]!["value"]!.GetValue<string>();
        Revision++; Writes++;
        return new(HttpStatusCode.OK) { Content = JsonContent.Create(new { id = "inbox" }) };
    }
}

internal static partial class Checks
{
    static async Task SyncChecks(string temp)
    {
        const string a = MockUsers.One, b = MockUsers.Two;
        var profile = Workspace.Defaults(new());
        profile["accounts"]!["id:" + a] = new JsonObject
        {
            ["syncEnabled"] = true,
            ["alias"] = "Personal",
            ["folderNames"] = new JsonObject { ["id:archive"] = "Filed" },
            ["messagePins"] = new JsonObject { ["id:inbox"] = new JsonObject { ["id:one"] = true, ["id:hidden"] = false } },
            ["signatures"] = new JsonArray(new JsonObject { ["text"] = "excluded-signature" }),
            ["directSenders"] = new JsonArray("excluded-sender"),
            ["defaultSignature"] = "private",
            ["drafts"] = new JsonObject { ["text"] = "excluded-draft" }
        };
        profile["accounts"]!["id:" + b] = new JsonObject { ["alias"] = "unrelated-work" };
        profile["pins"] = new JsonArray(new JsonObject { ["account"] = b, ["folder"] = "unrelated-folder" },
            new JsonObject { ["account"] = a, ["folder"] = "travel" }, new JsonObject { ["account"] = a, ["folder"] = "inbox" });
        profile["syncAppearanceWith"] = a;
        profile["theme"] = "light";
        profile["palette"] = "harbor";
        profile["size"] = 22;
        profile["privatePictures"] = false;
        profile["markRead"] = true;
        var service = new SettingsGraph();
        using var http = Local.MailHttp(service);
        var box = new GraphMailbox(http, "one", default);
        var remote = new GraphMailbox(http, "two", default);
        JsonObject Copy(JsonObject data) => (JsonObject)data.DeepClone();
        JsonObject Owner(JsonObject data) => data["accounts"]!["id:" + a]!.AsObject();
        JsonObject Pins(JsonObject data) => Owner(data)["messagePins"]!["id:inbox"]!.AsObject();
        Task<JsonObject> Exchange(JsonObject local) => DeviceSync.Exchange(box, a, Copy(local), default);
        try { await DeviceSync.Exchange(remote, b, profile, default); Verify(false); }
        catch (LetterException e) { Verify(e.Code == "sync"); }
        Verify(service.Reads == 0 && service.Writes == 0);
        var desktop = await Exchange(profile);
        Verify(service.Writes == 1 && service.Reads == 2);
        Verify(!service.Properties.ContainsKey("two"));
        var doc = DeviceSync.Decode(service.Properties["one"]);
        string wire = JsonSerializer.Serialize(doc);
        foreach (string excluded in new[]{"excluded-","unrelated-","privatePictures","markRead","signatures","directSenders",
            "account-A","account-B","syncEnabled","defaultSignature","syncAppearanceWith","drafts","accessToken"})
            Verify(!wire.Contains(excluded));
        var second = Workspace.Defaults(new());
        second["syncAppearanceWith"] = a;
        second["accounts"]!["id:" + a] = new JsonObject { ["syncEnabled"] = true };
        second["accounts"]!["id:" + b] = new JsonObject { ["alias"] = "Business" };
        second["pins"] = new JsonArray(new JsonObject { ["account"] = b, ["folder"] = "elsewhere" });
        var laptop = await Exchange(second);
        Verify(service.Writes == 1 && (string?)Owner(laptop)["alias"] == "Personal");
        Verify((bool?)Pins(laptop)["id:one"] == true && (bool?)Pins(laptop)["id:hidden"] == false);
        Verify((string?)Owner(laptop)["folderNames"]?["id:archive"] == "Filed" && (string?)laptop["theme"] == "light");
        Verify((string?)laptop["palette"] == "harbor");
        Verify((int?)laptop["size"] == 22 && (bool?)laptop["privatePictures"] == true && (bool?)laptop["markRead"] == false);
        Verify((string?)laptop["accounts"]?["id:" + b]?["alias"] == "Business" && (string?)laptop["pins"]?[0]?["folder"] == "elsewhere");
        Verify((string?)laptop["pins"]?[1]?["folder"] == "travel" && (string?)laptop["pins"]?[2]?["folder"] == "inbox");
        Pins(laptop).Remove("id:one");
        Pins(laptop)["id:local"] = true;
        laptop["pins"]!.AsArray().RemoveAt(1);
        laptop["layout"] = "full";
        laptop = await Exchange(laptop);
        Owner(desktop)["alias"] = "Home";
        Pins(desktop)["id:other"] = true;
        desktop = await Exchange(desktop);
        Verify(Pins(desktop)["id:one"] == null && (bool?)Pins(desktop)["id:local"] == true && (bool?)Pins(desktop)["id:other"] == true);
        Verify((string?)desktop["layout"] == "full" && desktop["pins"]!.AsArray().Count == 2);
        Verify((string?)Owner(desktop)["signatures"]?[0]?["text"] == "excluded-signature");
        laptop = await Exchange(laptop);
        Verify((string?)Owner(laptop)["alias"] == "Home" && (bool?)Pins(laptop)["id:other"] == true);
        service.Offline = true;
        Owner(laptop)["alias"] = "Offline";
        try { await Exchange(laptop); Verify(false); } catch (HttpRequestException) { Verify(true); }
        service.Offline = false;
        laptop = await Exchange(laptop);
        Verify((string?)Owner(await Exchange(desktop))["alias"] == "Offline");
        var racing = DeviceSync.Decode(service.Properties["one"]);
        racing.Values["name:inbox"] = new(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), "Urgent");
        service.Newer = DeviceSync.Encode(racing);
        Pins(laptop)["id:fast"] = true;
        laptop = await Exchange(laptop);
        Verify((string?)Owner(laptop)["folderNames"]?["id:inbox"] == "Urgent" && (bool?)Pins(laptop)["id:fast"] == true);
        service.NoETag = true;
        Owner(laptop)["folderNames"]!["id:inbox"] = "New Inbox";
        laptop = await Exchange(laptop);
        Verify((string?)Owner(await Exchange(desktop))["folderNames"]?["id:inbox"] == "New Inbox");
        var unrelated = Copy(laptop);
        unrelated["syncAppearanceWith"] = b;
        unrelated["theme"] = "system";
        unrelated = await Exchange(unrelated);
        Verify((string?)unrelated["theme"] == "system" && DeviceSync.Decode(service.Properties["one"]).Values["view:theme"].Data == "light");
        unrelated["accounts"]!["id:" + b]!["syncEnabled"] = true;
        var business = await DeviceSync.Exchange(remote, b, unrelated, default);
        Verify(DeviceSync.Decode(service.Properties["two"]).Values["view:theme"].Data == "system");
        Verify(!JsonSerializer.Serialize(DeviceSync.Decode(service.Properties["two"])).Contains("New Inbox"));
        Verify((string?)Owner(business)["alias"] == "Offline");
        int writes = service.Writes;
        string before = service.Properties["one"];
        var field = new JsonObject { ["id"] = DeviceSync.Property, ["value"] = before };
        foreach (JsonNode invalid in new JsonNode[] { new JsonObject(), new JsonArray(new JsonObject { ["id"] = "Other" }),
            new JsonArray(field.DeepClone(), field.DeepClone()), new JsonArray(new JsonObject { ["id"] = DeviceSync.Property }) })
        {
            service.UnexpectedFields = invalid;
            try { await Exchange(laptop); Verify(false); } catch (LetterException e) { Verify(e.Code == "sync"); }
            Verify(service.Writes == writes && service.Properties["one"] == before);
        }
        service.UnexpectedFields = null;
        service.Properties["one"] = "incompatible";
        try { await Exchange(laptop); Verify(false); } catch (LetterException e) { Verify(e.Code == "sync"); }
        Verify(service.Writes == writes && service.Properties["one"] == "incompatible");
        doc.Values["view:privatePictures"] = new(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), "1");
        try { DeviceSync.Encode(doc); Verify(false); } catch (LetterException e) { Verify(e.Code == "sync"); }
        service.Denied = true;
        try { await Exchange(laptop); Verify(false); } catch (GraphError e) { Verify(e.Status == 403); }
        Verify(service.Writes == writes);
        var blank = new SettingsGraph();
        using var offlineHttp = Local.MailHttp(blank);
        var engine = new MailEngine(offlineHttp, new MockUsers(), new Vault(Path.Combine(temp, "sync-tests")), new MockPictures());
        JsonElement result = default;
        void Answer(string text) => result = JsonSerializer.Deserialize<JsonElement>(text);
        await engine.Post(new(1, "syncSettings", a), Answer);
        Verify(!result.GetProperty("ok").GetBoolean() && blank.Reads == 0);
        await engine.Post(new(2, "prefs", a, Options: profile), Answer);
        await engine.Post(new(3, "syncSettings", a), Answer);
        Verify(result.GetProperty("ok").GetBoolean() && blank.Writes == 1 && blank.Properties.ContainsKey("sim-" + a));
        await engine.Post(new(4, "syncSettings", b), Answer);
        Verify(!result.GetProperty("ok").GetBoolean() && blank.Writes == 1);
        engine.Stop();
    }
}
