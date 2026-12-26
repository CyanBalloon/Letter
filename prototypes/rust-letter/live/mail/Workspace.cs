using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Win32;

namespace Letter;

// The hybrid owns an independent protected profile. Import from Letter only
// once, only for linked accounts, and never replace a newer hybrid draft.
internal static class Workspace
{
    internal static bool SystemDark()
    {
        try { return Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1) is int n && n == 0; }
        catch { return false; }
    }
    internal static JsonObject Defaults(Prefs p) => new()
    {
        ["theme"] = p.Dark ? "dark" : "light",
        ["size"] = 18,
        ["serif"] = false,
        ["markRead"] = false,
        ["showCounts"] = true,
        ["privatePictures"] = true,
        ["singleLine"] = p.Compact,
        ["addresses"] = false,
        ["layout"] = "side",
        ["accounts"] = new JsonObject(),
        ["pins"] = new JsonArray()
    };
    internal static JsonObject? Original(Vault from)
    {
        try { return from.Load<JsonObject>("settings"); }
        catch (Exception e) when (e is IOException or CryptographicException or UnauthorizedAccessException or JsonException) { return null; }
    }
    internal static JsonObject Import(Prefs p, Profiles accounts, JsonObject? source, bool hybridChoices)
    {
        var options = Defaults(p);
        if (source == null) return options;
        var ids = accounts.Accounts.Select(a => a.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var k in new[] { "theme", "size", "serif", "markRead", "showCounts", "privatePictures", "singleLine", "addresses", "layout", "listFraction" })
        {
            if (hybridChoices && k is "theme" or "singleLine") continue;
            if (source[k] is JsonValue v) options[k] = v.DeepClone();
        }
        foreach (var key in ids)
        {
            var account = source["accounts"]?["id:" + key] ?? source["accounts"]?[key];
            if (account is not JsonObject old) continue;
            var prefs = new JsonObject();
            foreach (var name in new[] { "alias", "folderNames", "signatures", "defaultSignature", "customOpen", "expanded", "messagePins" })
                if (old[name] is { } entry) prefs[name] = entry.DeepClone();
            prefs["seeded"] = true;
            options["accounts"]!["id:" + key] = prefs;
        }
        if (source["pins"] is JsonArray pins)
            foreach (var item in pins.OfType<JsonObject>())
                if (ids.Contains((string?)item["account"] ?? "") && item["folder"] is JsonValue)
                    options["pins"]!.AsArray().Add(item.DeepClone());
        if (source["last"] is JsonObject last && ids.Contains((string?)last["account"] ?? "")) options["last"] = last.DeepClone();
        return options;
    }
    internal static void Remove(JsonObject settings, string account)
    {
        settings["accounts"]?.AsObject().Remove("id:" + account);
        if ((string?)settings["last"]?["account"] == account) settings.Remove("last");
        if (settings["pins"] is JsonArray pins) for (int i = pins.Count - 1; i >= 0; i--) if ((string?)pins[i]?["account"] == account) pins.RemoveAt(i);
    }
    internal static string Signature(JsonObject options, string account, string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return "";
        if (options["accounts"]?["id:" + account]?["signatures"] is JsonArray all)
            foreach (var item in all.OfType<JsonObject>())
                if ((string?)item["id"] == id) return ((string?)item["text"] ?? "").TrimEnd();
        throw new LetterException("This signature has changed. Choose a signature before sending.");
    }
}

internal sealed class DraftShelf(Vault vault, string account)
{
    static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    readonly Vault data = new(Path.Combine(vault.Root, "Drafts", Hash(account)));
    static string Key(string mode, string original) => Hash(mode + "\u0000" + (mode == "new" ? "" : original));
    string Legacy => "draft-" + Hash(account);
    public Draft? Load(string mode, string original) => data.Load<Draft>(Key(mode, original));
    public void Store(string mode, string original, Draft? draft)
    {
        if (mode is not ("new" or "reply" or "replyAll" or "forward")) throw new LetterException("Invalid draft mode.");
        if (mode != "new" && string.IsNullOrEmpty(original)) throw new LetterException("The original message is missing.");
        var name = Key(mode, original);
        if (draft == null) File.Delete(Path.Combine(data.Root, name + ".bin"));
        else data.Save(name, draft);
    }
    IEnumerable<string> Files() => Directory.Exists(data.Root) ?
        Directory.EnumerateFiles(data.Root, "*.bin", SearchOption.TopDirectoryOnly)
            .Where(f => Path.GetFileNameWithoutExtension(f).Length == 64) : [];
    public object[] List()
    {
        var result = new List<object>();
        foreach (var path in Files().OrderByDescending(File.GetLastWriteTimeUtc))
        {
            var draft = data.Load<Draft>(Path.GetFileNameWithoutExtension(path));
            if (draft == null) continue;
            result.Add(new
            {
                draft.Mode,
                draft.Original,
                subject = MailDocument.Clean(draft.Subject, 250),
                preview = MailDocument.Clean(draft.Text.TrimStart(), 140),
                to = MailDocument.Clean(draft.To, 180),
                files = draft.Attachments?.Length ?? 0,
                draft.HadFiles
            });
        }
        return result.ToArray();
    }
    public void Import(JsonObject? settings)
    {
        if (vault.Load<Draft>(Legacy) is Draft saved && Load(saved.Mode, saved.Original) == null) Store(saved.Mode, saved.Original, saved);
        if (settings?["drafts"] is JsonObject drafts)
        {
            foreach (var (_, item) in drafts)
            {
                if (item is not JsonObject d || (string?)d["account"] != account) continue;
                string Get(string name) => (string?)d[name] ?? "";
                string mode = Get("mode"), original = Get("original");
                if (mode is not ("new" or "reply" or "replyAll" or "forward") || mode != "new" && original == "") continue;
                if (Load(mode, original) != null) continue;
                Store(mode, original, new Draft(mode, original, Get("to"), Get("cc"), Get("bcc"), Get("subject"), Get("text"),
                    Signature: Get("signature"), HadFiles: (bool?)d["hadFiles"] == true));
            }
        }
    }
    public void RetireLegacy()
    {
        var path = Path.Combine(vault.Root, Legacy + ".bin");
        if (File.Exists(path)) File.Delete(path);
    }
    public void Clear()
    {
        foreach (var path in Files()) File.Delete(path);
        RetireLegacy();
    }
}
