using System.Globalization;
using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Letter;

// Each mailbox owns one named property. The wire format is an allowlist, never
// a dump of the profile. Even a mailbox modified by another client must not be
// able to enable consent, remote images, automatic reads or outgoing content.
internal static class DeviceSync
{
    internal const string Property = "String {a49a3414-877d-4f45-a98d-a279041d5897} Name LetterHybridPreferences";
    const int MaxText = 28_000, MaxJson = 524_288;
    const string Prefix = "LH1.";
    internal sealed record Cell(long At, string? Data);
    internal sealed record Document(int Version, SortedDictionary<string, Cell> Values);
    // Older Hybrid versions validate every key in Values. Carry optional
    // palette information beside it so those clients can still sync pins.
    sealed record Envelope(int Version, SortedDictionary<string, Cell> Values, Cell? Palette = null);
    static Document Empty() => new(1, new(StringComparer.Ordinal));
    static LetterException Invalid() => new("The saved sync data is incompatible or damaged. No settings were overwritten.", "sync");
    static LetterException Capacity() => new("These pins and preferences exceed the sync limit. They’re still available locally.", "sync");
    internal static bool Enabled(JsonObject? options, string account) =>
        (bool?)options?["accounts"]?["id:" + account]?["syncEnabled"] == true;
    static bool Appearance(JsonObject options, string account) => (string?)options["syncAppearanceWith"] == account;
    static bool Id(string part) => part.Length is > 0 and <= 2048 &&
        part.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '+' or '/' or '=');
    static bool Label(string value) => value.Length <= 120 && !value.Any(c => char.IsControl(c) || MailSafety.Disguised(c));
    static bool Valid(string key, string? data)
    {
        var k = key.Split(':');
        if (k.Length == 1) return k[0] == "alias" && (data == null || Label(data));
        if (k.Length == 3) return k[0] == "pin" && Id(k[1]) && Id(k[2]) && data is null or "1" or "0";
        if (k.Length != 2 || !Id(k[1])) return false;
        if (k[0] == "name") return data == null || Label(data);
        if (k[0] == "favorite") return data == null || int.TryParse(data, NumberStyles.None, CultureInfo.InvariantCulture, out int n) && n is >= 0 and <= 4096;
        if (k[0] != "view") return false;
        return k[1] switch
        {
            "theme" => data is "system" or "dark" or "light",
            "palette" => data is "letter" or "harbor" or "iris" or "lagoon" or "rose" or "ember" or "dune" or "olive" or "glacier" or "berry" or "slate",
            "layout" => data is "full" or "side" or "auto",
            "serif" or "singleLine" or "showCounts" => data is "1" or "0",
            "size" => int.TryParse(data, NumberStyles.None, CultureInfo.InvariantCulture, out int size) && size is >= 16 and <= 29,
            _ => false
        };
    }
    static void Check(Document doc)
    {
        long max = DateTimeOffset.UtcNow.AddDays(2).ToUnixTimeMilliseconds();
        if (doc.Version != 1 || doc.Values == null || doc.Values.Count > 4096 ||
            doc.Values.Any(p => p.Value == null || p.Value.At <= 0 || p.Value.At > max || !Valid(p.Key, p.Value.Data))) throw Invalid();
    }
    internal static string Encode(Document doc)
    {
        Check(doc);
        var values = new SortedDictionary<string, Cell>(doc.Values, StringComparer.Ordinal);
        values.Remove("view:palette", out var palette);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new Envelope(doc.Version, values, palette), Wire.Json);
        if (bytes.Length > MaxJson) throw Capacity();
        using var output = new MemoryStream();
        using (var zip = new BrotliStream(output, CompressionLevel.Fastest, true)) zip.Write(bytes);
        string text = Prefix + Convert.ToBase64String(output.ToArray());
        if (text.Length > MaxText) throw Capacity();
        return text;
    }
    internal static Document Decode(string text)
    {
        if (text.Length > MaxText || !text.StartsWith(Prefix, StringComparison.Ordinal)) throw Invalid();
        try
        {
            byte[] compressed = Convert.FromBase64String(text[Prefix.Length..]);
            byte[] buffer = new byte[MaxJson];
            if (!BrotliDecoder.TryDecompress(compressed, buffer, out int length)) throw Invalid();
            var wire = JsonSerializer.Deserialize<Envelope>(buffer.AsSpan(0, length), Wire.Json) ?? throw Invalid();
            var doc = new Document(wire.Version, wire.Values ?? throw Invalid());
            if (wire.Palette != null && !doc.Values.TryAdd("view:palette", wire.Palette)) throw Invalid();
            Check(doc);
            // Rebuild with ordinal comparisons even on installations with
            // different system languages. Graph IDs are case sensitive.
            return doc with { Values = new(doc.Values, StringComparer.Ordinal) };
        }
        catch (Exception e) when (e is FormatException or JsonException or ArgumentException or InvalidOperationException)
        { throw Invalid(); }
    }

    internal static Dictionary<string, string> Project(JsonObject options, string account)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        var owner = options["accounts"]?["id:" + account] as JsonObject ?? throw Invalid();
        if ((string?)owner["alias"] is { Length: > 0 } alias) result["alias"] = alias;
        if (owner["folderNames"] is JsonObject names)
            foreach (var (folder, name) in names)
                if (folder.StartsWith("id:", StringComparison.Ordinal) && (string?)name is { Length: > 0 } title)
                    result["name:" + folder[3..]] = title;
        if (owner["messagePins"] is JsonObject pins)
            foreach (var (folder, entry) in pins)
                if (folder.StartsWith("id:", StringComparison.Ordinal) && entry is JsonObject messages)
                    foreach (var (key, value) in messages)
                        if (key.StartsWith("id:", StringComparison.Ordinal) && (bool?)value is bool pin)
                            result["pin:" + folder[3..] + ":" + key[3..]] = pin ? "1" : "0";
        int position = 0;
        if (options["pins"] is JsonArray favorites)
            foreach (var item in favorites.OfType<JsonObject>())
                if ((string?)item["account"] == account && (string?)item["folder"] is { Length: > 0 } folder)
                    result["favorite:" + folder] = (position++).ToString(CultureInfo.InvariantCulture);
        if (Appearance(options, account))
        {
            foreach (string key in new[] { "theme", "palette", "layout", "size", "serif", "singleLine", "showCounts" })
                if (options[key] is JsonValue value)
                    result["view:" + key] = value.TryGetValue<bool>(out var toggle) ? (toggle ? "1" : "0") : value.ToString();
        }
        if (result.Any(p => !Valid(p.Key, p.Value))) throw Invalid();
        return result;
    }

    // Keep tombstones for removals. A laptop that missed a deletion should
    // never recreate a pin merely because its local copy still contains it.
    static Document LocalChanges(JsonObject options, string account, Document remote)
    {
        var owner = options["accounts"]!["id:" + account]!;
        var current = Project(options, account);
        Document? previous = owner["syncBase"] is JsonValue saved ? Decode(saved.GetValue<string>()) : null;
        Document doc = previous ?? Empty();
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        foreach (var key in current.Keys.Union(doc.Values.Keys).ToArray())
        {
            bool view = key.StartsWith("view:", StringComparison.Ordinal);
            if (view && !Appearance(options, account)) continue;
            string? value = current.GetValueOrDefault(key);
            if (view && value == null) continue;
            var before = doc.Values.GetValueOrDefault(key);
            bool first = previous == null || view && (bool?)owner["syncedAppearance"] != true;
            if (first && remote.Values.ContainsKey(key)) continue;
            if (value == before?.Data) continue;
            doc.Values[key] = new(Math.Max(now, (before?.At ?? 0) + 1), value);
        }
        return doc;
    }

    static Document Merge(Document a, Document b)
    {
        var result = Empty();
        foreach (var (key, cell) in a.Values.Concat(b.Values))
        {
            // Equal timestamps converge deterministically. A removal wins a tie.
            if (!result.Values.TryGetValue(key, out var prior) || cell.At > prior.At ||
                cell.At == prior.At && string.CompareOrdinal(cell.Data, prior.Data) < 0)
                result.Values[key] = cell;
        }
        return result;
    }
    static bool Same(Document a, Document b) => a.Values.Count == b.Values.Count &&
        a.Values.All(p => b.Values.TryGetValue(p.Key, out var v) && v == p.Value);

    static void Apply(JsonObject options, string account, Document doc)
    {
        var owner = options["accounts"]!["id:" + account]!.AsObject();
        var names = new JsonObject();
        var pins = new JsonObject();
        var favorites = new List<(int Rank, string Folder)>();
        owner.Remove("alias");
        foreach (var (key, cell) in doc.Values)
        {
            if (cell.Data is not string value) continue;
            var k = key.Split(':');
            switch (k[0])
            {
                case "alias": owner["alias"] = value; break;
                case "name": names["id:" + k[1]] = value; break;
                case "pin":
                    (pins["id:" + k[1]] ??= new JsonObject())["id:" + k[2]] = value == "1"; break;
                case "favorite": favorites.Add((int.Parse(value, CultureInfo.InvariantCulture), k[1])); break;
                case "view" when Appearance(options, account):
                    options[k[1]] = k[1] switch
                    {
                        "theme" or "palette" or "layout" => JsonValue.Create(value),
                        "size" => JsonValue.Create(int.Parse(value, CultureInfo.InvariantCulture)),
                        _ => JsonValue.Create(value == "1")
                    };
                    break;
            }
        }
        owner["folderNames"] = names;
        owner["messagePins"] = pins;
        // Preserve interleaving with favorites from unrelated accounts.
        var remaining = new Queue<string>(favorites.OrderBy(f => f.Rank).ThenBy(f => f.Folder, StringComparer.Ordinal).Select(f => f.Folder));
        var all = new JsonArray();
        JsonObject Next() => new() { ["account"] = account, ["folder"] = remaining.Dequeue() };
        if (options["pins"] is JsonArray existing)
            foreach (var pin in existing.OfType<JsonObject>())
                if ((string?)pin["account"] != account) all.Add(pin.DeepClone());
                else if (remaining.Count != 0) all.Add(Next());
        while (remaining.Count != 0) all.Add(Next());
        options["pins"] = all;
        owner["syncBase"] = Encode(doc);
        owner["syncedAppearance"] = Appearance(options, account);
    }

    internal static async Task<JsonObject> Exchange(GraphMailbox mailbox, string account, JsonObject local, CancellationToken ct)
    {
        if (!Enabled(local, account)) throw new LetterException("Sync is off on this computer.", "sync");
        var read = await mailbox.ReadPreferences();
        var remote = read.Text == null ? Empty() : Decode(read.Text);
        var merged = LocalChanges(local, account, remote);
        for (int attempt = 0; attempt < 3; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            merged = Merge(merged, remote);
            if (Same(merged, remote))
            {
                Apply(local, account, merged);
                return local;
            }
            try { await mailbox.WritePreferences(Encode(merged), read.Tag); }
            catch (GraphError e) when (e.Status is 409 or 412) { }
            // Re-read also covers mailboxes where the folder has no ETag.
            read = await mailbox.ReadPreferences();
            remote = read.Text == null ? Empty() : Decode(read.Text);
            if (Same(merged, remote))
            {
                Apply(local, account, merged);
                return local;
            }
        }
        throw new LetterException("Sync couldn’t confirm the saved preferences. Letter will retry.", "sync");
    }
}

internal sealed partial class GraphMailbox
{
    const string PreferencesPath = "me/mailFolders/inbox";

    internal async Task<(string? Text, string? Tag)> ReadPreferences()
    {
        string filter = Uri.EscapeDataString("id eq '" + DeviceSync.Property + "'");
        using var response = await Request(HttpMethod.Get, PreferencesPath +
            "?$select=id&$expand=singleValueExtendedProperties($filter=" + filter + ")");
        if (JsonNode.Parse(await response.Content.ReadAsStringAsync(ct)) is not JsonObject data || Str(data, "id") == "")
            throw new LetterException("Outlook did not return a folder for sync.", "sync");
        string? tag = response.Headers.ETag?.ToString() ?? (string?)data["@odata.etag"];
        // A missing property or an empty collection is normal on first use.
        // Never treat an unexpected expansion as permission to replace it.
        if (!data.TryGetPropertyValue("singleValueExtendedProperties", out var raw) || raw is JsonArray { Count: 0 })
            return (null, tag);
        if (raw is not JsonArray { Count: 1 } fields || fields[0] is not JsonObject field ||
            field["id"] is not JsonValue key || !key.TryGetValue<string>(out var id) ||
            !string.Equals(id, DeviceSync.Property, StringComparison.OrdinalIgnoreCase) ||
            field["value"] is not JsonValue value || !value.TryGetValue<string>(out var text))
            throw new LetterException("Outlook returned unexpected sync data. No settings were overwritten.", "sync");
        return (text, tag);
    }

    internal async Task WritePreferences(string text, string? tag)
    {
        using var request = new HttpRequestMessage(HttpMethod.Patch, Endpoint(PreferencesPath));
        request.Headers.Authorization = new("Bearer", token);
        if (System.Net.Http.Headers.EntityTagHeaderValue.TryParse(tag, out var etag)) request.Headers.IfMatch.Add(etag);
        request.Content = System.Net.Http.Json.JsonContent.Create(new
        {
            singleValueExtendedProperties = new[] { new { id = DeviceSync.Property, value = text } }
        }, options: Wire.Json);
        using var response = await http.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode) throw Error((int)response.StatusCode, "");
    }
}
