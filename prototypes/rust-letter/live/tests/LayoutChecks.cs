using System.Text.Json;

namespace Letter;

internal static partial class Checks
{
    static void LayoutChecks(LetterBody letter)
    {
        MailDocument Render(string html) => new(letter with { Html = html }, true, 559);
        const string avatar = "https://pictures.invalid/avatar.jpg";
        const string icon = "https://pictures.invalid/follow.png";
        const string box = """
            <div style="height:44px;width:44px;border-radius:50%;background:url(https://pictures.invalid/avatar.jpg) no-repeat center /cover"></div>
            """;
        const string profile = $$"""
            <table><tr><td></td><td rowspan="2">{{box}}
            </td></tr><tr><td colspan="2"><div style="float:right;width:8px;height:8px"></div></td></tr></table>
            <div style="width:26px;height:26px;line-height:0;font-size:0">
              <div style="max-height:0;max-width:0">
                <img width="24" height="24" src="https://pictures.invalid/follow.png">
              </div>
            </div>
            <img width="44" height="44" src="https://pictures.invalid/avatar.jpg">
            <img width="1" height="1" src="https://pictures.invalid/track.gif">
            """;
        var doc = Render(profile);
        Verify(doc.Remote is [icon, avatar] && doc.BlockedTrackers == 1);
        var scene = doc.Scene();
        Verify(!scene.Contains("pictures.invalid") && scene.Contains("\"rowspan\":\"2\""));
        Verify(scene.Contains("\"float\":\"right\"") && scene.Contains("\"object-fit\":\"cover\""));
        using var json = JsonDocument.Parse(scene);
        var images = json.RootElement.GetProperty("root").GetProperty("c");
        static IEnumerable<int> Slots(JsonElement node)
        {
            if (node.ValueKind != JsonValueKind.Object) yield break;
            if (node.TryGetProperty("ref", out var index)) yield return index.GetInt32();
            if (node.TryGetProperty("c", out var children))
                foreach (var child in children.EnumerateArray())
                    foreach (var slot in Slots(child)) yield return slot;
        }
        Verify(images.EnumerateArray().SelectMany(Slots).SequenceEqual([1, 0, 1]));
        // CSS cannot cause a download, including through a hidden or blocked alias.
        foreach (string extra in new[] {
            "", $"<img src='{avatar}' hidden>", $"<img src='{avatar}' style='display:none'>",
            $"<img src='{avatar}' width='1'><img src='{avatar}' width='44'>"
        })
        {
            var hidden = Render(box + extra);
            Verify(hidden.Remote.Length == 0 && !hidden.Scene().Contains("object-fit"));
        }
        const string wrapper = "<div style='max-height:0;max-width:0;{0}'><img src='https://pictures.invalid/icon' width='24' height='24'></div>";
        foreach (string style in new[] { "overflow:hidden", "overflow-y:clip", "display:none", "opacity:0", "visibility:hidden" })
            Verify(Render("<div style='width:26px;height:26px'>" + string.Format(wrapper, style) + "</div>").Remote.Length == 0);
        string wrapped = string.Format(wrapper, "");
        Verify(Render(wrapped).Remote.Length == 0);
        Verify(Render("<div style='width:26px;height:1px'>" + wrapped + "</div>").Remote.Length == 0);
        Verify(Render("<div style='width:26px;height:26px'>" + wrapped.Replace("24", "1") + "</div>").Remote.Length == 0);
        Verify(Render("<div style='width:26px;height:26px'>" + wrapped.Replace("/icon", "/pixel") + "</div>").Remote.Length == 0);
    }
}
