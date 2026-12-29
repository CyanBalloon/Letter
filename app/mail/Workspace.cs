using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Win32;

namespace Letter;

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
        ["palette"] = "letter",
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
    internal static void Remove(JsonObject settings, string account)
    {
        settings["accounts"]?.AsObject().Remove("id:" + account);
        if ((string?)settings["syncAppearanceWith"]==account) settings.Remove("syncAppearanceWith");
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
    internal LocalAttachments Payloads { get; } = new(Path.Combine(vault.Root,"Drafts",Hash(account),"Files"));
    static string Key(string mode, string original) => Hash(mode + "\u0000" + (mode == "new" ? "" : original));
    Draft? Read(string name)
    {
        var draft = data.Load<Draft>(name);
        return draft?.ProtectedFiles is { Length: >0 } files
            ? draft with { Attachments=files,ProtectedFiles=null,HadFiles=false } : draft;
    }
    public Draft? Load(string mode, string original) => Read(Key(mode, original));
    public void Store(string mode, string original, Draft? draft)
    {
        if (mode is not ("new" or "reply" or "replyAll" or "forward")) throw new LetterException("Invalid draft mode.");
        if (mode != "new" && string.IsNullOrEmpty(original)) throw new LetterException("The original message is missing.");
        var name = Key(mode, original);
        var previous = Read(name)?.Attachments ?? [];
        if (draft == null)
        {
            if (Directory.Exists(data.Root)) File.Delete(Path.Combine(data.Root, name + ".bin"));
        }
        // Mark a draft as incomplete if its protected file references are unavailable.
        else if (draft.Attachments?.Any(file=>file.Local)==true)
            data.Save(name,draft with { Attachments=null,ProtectedFiles=draft.Attachments,HadFiles=true });
        else data.Save(name, draft);
        // Retire the previous bytes only after the new metadata is durable.
        Release(previous.Where(f => f.Local && !(draft?.Attachments ?? []).Any(a => a.Id == f.Id)));
    }
    public void Release(IEnumerable<StoredUpload> candidates)
    {
        var local = candidates.Where(f=>f.Local).ToArray();
        if (local.Length == 0) return;
        try
        {
            var used = References();
            foreach (var file in local) if (!used.Contains(file.Id)) Payloads.Remove(file);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or CryptographicException or JsonException) { }
    }
    HashSet<string> References() => Files()
        .SelectMany(path => Read(Path.GetFileNameWithoutExtension(path))?.Attachments ?? [])
        .Where(file => file.Local).Select(file => file.Id).ToHashSet(StringComparer.Ordinal);
    public void Sweep()
    {
        if (!Directory.Exists(Path.Combine(data.Root,"Files"))) return;
        try { Payloads.Prune(References()); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or CryptographicException or JsonException) { }
    }
    IEnumerable<string> Files() => Directory.Exists(data.Root) ?
        Directory.EnumerateFiles(data.Root, "*.bin", SearchOption.TopDirectoryOnly)
            .Where(f => Path.GetFileNameWithoutExtension(f).Length == 64) : [];
    public object[] List()
    {
        var result = new List<object>();
        foreach (var path in Files().OrderByDescending(File.GetLastWriteTimeUtc))
        {
            var draft = Read(Path.GetFileNameWithoutExtension(path));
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
    public void Clear()
    {
        foreach (var path in Files()) File.Delete(path);
        Payloads.Prune([],all:true);
    }
}
