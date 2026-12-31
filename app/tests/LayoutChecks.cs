using System.Text.Json;

namespace Letter;

internal static partial class Checks
{
    static void LayoutChecks(LetterBody letter)
    {
        MailDocument Render(string html) => new(letter with { Html = html }, true, 559);
        var harbor = new ReaderColors(0xff18273b, 0xffe6f0ff, 0xff9ecbff);
        var iris = new ReaderColors(0xfffdfbff, 0xff2b2144, 0xff614295);
        var themed = letter with { Html = "<body bgcolor='#ffffff'>Hello <a href='https://example.invalid/'>world</a></body>" };
        string night = new MailDocument(themed, true, 559, colors: harbor).Scene();
        Verify(night.Contains("#18273b") && night.Contains("#e6f0ff") && night.Contains("#9ecbff"));
        string day = new MailDocument(themed, false, 559, colors: iris).Scene();
        Verify(day.Contains("#fdfbff") && day.Contains("#2b2144") && day.Contains("#614295"));
        string source = new MailDocument(themed, true, 559, "original", colors: harbor).Scene();
        Verify(source.Contains("#ffffff") && !source.Contains("#18273b") && !source.Contains("#9ecbff"));
        string plain = new MailDocument(themed, true, 559, "simple", serif: true, colors: harbor).Scene();
        Verify(plain.Contains("Letter Serif") && plain.Contains("#e6f0ff"));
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

        // A receipt can legitimately have many nested tables. Each HTML
        // table also has an implicit tbody in the parsed DOM.
        static string Repeat(string s, int times) => string.Concat(Enumerable.Repeat(s, times));
        var receipt = Render(Repeat("<table><tr><td>", 23) +
            "<a href='https://shop.invalid/receipt'>Receipt total</a>" +
            Repeat("</td></tr></table>", 23) + "<footer>After tables</footer>");
        Verify(!receipt.Truncated && receipt.Links.Length == 1);
        Verify(receipt.Text.Contains("Receipt total") && receipt.Scene().Contains("After tables"));
        using var nested = JsonDocument.Parse(receipt.Scene(), new JsonDocumentOptions { MaxDepth = 300 });
        var thread = Render(Repeat("<div><span>", 260) +
            "<div hidden><a href='https://hidden.invalid'>Secret</a><img src='https://hidden.invalid/photo.jpg'></div>" +
            "<a href='https://shop.invalid/first'>First reply</a>" + Repeat("</span></div>", 260) + "<div>Last reply</div>");
        Verify(!thread.Truncated && thread.Links.Length == 1 && thread.Remote.Length == 0);
        Verify(!thread.Text.Contains("Secret") && !thread.Scene().Contains("Secret") &&
            thread.Scene().Contains("First reply") && thread.Text.Contains("Last reply"));
        var beyondParser = Render(Repeat("<div>", 800) +
            "<div hidden><img src='https://hidden.invalid/secret.png'></div>" +
            Repeat("</div>", 800) + "<div>Visible tail</div>");
        Verify(beyondParser.Truncated && beyondParser.Remote.Length == 0 && beyondParser.Text.Contains("Visible tail"));
        var excessive = Render(Repeat("<table><tr><td>", 50) + "Too deep" +
            Repeat("</td></tr></table>", 50) + "<div>After limit</div>");
        Verify(excessive.Truncated && excessive.Scene().Contains("After limit"));
        var invalidLabel = Render($"<a href='https://shop.invalid'>{new string('ü', 85)}.invalid</a><p>Still here</p>");
        Verify(!invalidLabel.Truncated && invalidLabel.Links.Length == 1 && invalidLabel.Scene().Contains("Still here"));

        var legacy = Render("""
            <style>.post > .caption { text-transform:uppercase } .post > img { display:none }</style>
            <table align="Center" cellpadding="8" cellspacing="3" bgcolor="114466"><tr><td>
            <font face="Georgia" size="+1"><s>Old value</s></font>
            <pre>two  spaces
            next line</pre>
            <div class="post" style="border-radius:12px 6px 4px 2px">
              <img src="https://pictures.invalid/hidden.png">
              <div class="caption">Heading</div><div><img src="https://pictures.invalid/cover.png"></div>
            </div>
            <ol start="8"><li>Label</li><li value="12">Second label</li></ol>
            </td></tr></table>
            """);
        var styledScene = legacy.Scene();
        Verify(legacy.Remote is ["https://pictures.invalid/cover.png"]);
        foreach (var part in new[] { "\"align\":\"center\"", "\"cellpadding\":\"8\"", "\"cellspacing\":\"3\"",
            "Georgia", "18px", "two  spaces", "pre-wrap", "text-transform", "uppercase", "\"marker\":\"8.\"",
            "\"marker\":\"12.\"", "\"border-bottom-left-radius\":\"2px\"", "\"border-top-right-radius\":\"6px\"" })
            Verify(styledScene.Contains(part));

        var semantic = new MailDocument(letter with { Html = """
            <div style="background:rgb(50, 65, 80) no-repeat center; color:aliceblue">
              <span style="font-size:x-large">First<wbr>part</span><sup>1</sup><sub>2</sub>
              <font color="ef7821">Legacy</font><mark>Important</mark>
              <table border="2"><tr><td>Item</td><td style="border:none">Value</td></tr></table>
            </div>
            """ }, false, 560, "original").Scene();
        foreach (var part in new[] { "#324150", "#f0f8ff", "#ef7821", "#ffff00", "24px",
            "\"t\":\"wbr\"", "\"vertical-align\":\"super\"", "\"vertical-align\":\"sub\"",
            "\"border-left-width\":\"2px\"", "\"border-left-width\":\"1px\"", "\"border-left-style\":\"none\"" })
            Verify(semantic.Contains(part));
        Verify(Tone.From("darkslategrey") == new Tone(47, 79, 79));
        Verify(Tone.From("windowtext") == null && Tone.From("transparent") == null);

        var markers = Render("<ol type='A' start=26><li>First</li><li>Second</li></ol><ol reversed type='i' start='10'><li>Ten</li><li>Nine</li></ol>").Scene();
        foreach (var value in new[] { "Z.", "AA.", "x.", "ix." }) Verify(markers.Contains($"\"marker\":\"{value}\""));

        var safeArt = Render("""
            <img src="http://pictures.invalid/badge.PNG" width="100" height="30">
            <img src="//pictures.invalid/icon.png">
            <img src="http://pictures.invalid/pixel.gif">
            <img src="http://pictures.invalid/photo.jpg?id=4">
            <img src="http://pictures.invalid:81/photo.jpg">
            <img src="http://127.0.0.1/photo.jpg">
            <img src="http://user@pictures.invalid/photo.jpg">
            <img src="http://pictures.invalid/mail.png" width="1">
            <img src="https://pictures.invalid/mail.png" width="20">
            """);
        Verify(safeArt.Remote is ["https://pictures.invalid/badge.PNG", "https://pictures.invalid/icon.png"]);
        Verify(safeArt.BlockedTrackers == 2 && !safeArt.Scene().Contains("pictures.invalid"));
        var embedded = new MailDocument(letter with {
            Html = "<img src='cid:icon%40local'><img src='cid:missing'>",
            InlineImages = new() { ["icon@local"] = "data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAAEAAAAB",
                ["missing"] = "https://pictures.invalid/not-local.png" }
        }, true, 420);
        Verify(embedded.Count == 1 && embedded.Remote.Length == 0);
        var empty = Render("<div>    </div>");
        Verify(empty.Text.Length == 0 && empty.Scene().Contains("no body text"));
        var imageOnly = Render("<img width='600' src='https://pictures.invalid/banner.jpg'>");
        Verify(imageOnly.Remote.Length == 1 && imageOnly.Scene().Contains("contains images"));
        string wrapperUrl = "https://na01.safelinks.protection.outlook.com/?url=https%3A%2F%2Fnews.invalid%2Fread&data=" + new string('z', 355);
        var wrapperMail = Render($"<a href='{wrapperUrl}'>{wrapperUrl}</a><a href='{wrapperUrl}'>Read the newsletter</a>");
        Verify(wrapperMail.Links is [var href, var href2] && href == wrapperUrl && href2 == wrapperUrl);
        Verify(wrapperMail.Scene().Contains("news.invalid") && wrapperMail.Scene().Contains("via Microsoft Safe Links") &&
            wrapperMail.Scene().Contains("Read the newsletter") && !wrapperMail.Scene().Contains(wrapperUrl) &&
            wrapperMail.Text.Contains(wrapperUrl));
        var unsafeUrl = wrapperUrl.Replace("https%3A", "http%3A");
        var warnMail = Render($"<a href='{unsafeUrl}'>{unsafeUrl}</a>");
        Verify(warnMail.LinkAlerts == 1 && warnMail.Scene().Contains(unsafeUrl));
        Verify(Render($"<pre><a href='{wrapperUrl}'>{wrapperUrl}</a></pre>").Scene().Contains(wrapperUrl));
        Verify(Render($"<a href='{wrapperUrl}'>https://different.invalid</a>").LinkAlerts == 1);
        var annotated = Render($"Read [na01.safelinks.protection.outlook.com]&lt;{wrapperUrl}&gt; and &lt;{wrapperUrl}&gt; here.");
        Verify(annotated.Links.SequenceEqual([wrapperUrl, wrapperUrl]) && annotated.Text.Contains(wrapperUrl) &&
            annotated.Scene().Contains("via Microsoft Safe Links") && !annotated.Scene().Contains("na01.safelinks") &&
            annotated.Scene().Contains(" here."));
        foreach (var literal in new[] { $"&lt;{unsafeUrl}&gt;", $"<pre>&lt;{wrapperUrl}&gt;</pre>",
            $"&lt;{wrapperUrl.Replace("data=", "data=\u200b")}&gt;", wrapperUrl })
            Verify(Render(literal).Links.Length == 0 && Render(literal).Scene().Contains("na01.safelinks"));
        var nestedLink = Render($"<a href='https://other.invalid/'>&lt;{wrapperUrl}&gt;</a>");
        Verify(nestedLink.Links is ["https://other.invalid/"] && nestedLink.Scene().Contains(wrapperUrl));
        const string address = "service@example.invalid";
        const string mail = "mailto:" + address;
        const string mailTag = $"<a href='{mail}'>{mail}</a>";
        var converted = Render($"Contact {address}&lt;{mailTag}&gt; now.");
        Verify(converted.Links is [mail] && converted.LinkAlerts == 0 && converted.Text.Contains(mail) &&
            converted.Scene().Split(address).Length == 2 && !converted.Scene().Contains("mailto:") &&
            converted.Scene().Contains("Contact ") && converted.Scene().Contains(" now."));
        var mixed = Render($"&lt;{wrapperUrl}&gt; Contact {address}&lt;{mailTag}&gt; for &lt;{wrapperUrl}&gt;.");
        Verify(mixed.Links.SequenceEqual([wrapperUrl, mail, wrapperUrl]) && mixed.Scene().Split(address).Length == 2);
        Verify(Render($"alt{address}&lt;{mailTag}&gt;").Scene().Contains("alt" + address));
        Verify(Render($"<pre>{address}&lt;{mailTag}&gt;</pre>").Scene().Contains(mail));
        Verify(Render($"<a href='{mail}'>other@example.invalid</a>").LinkAlerts == 1);
        Verify(Render($"<a href='{mail}?subject=X'>{mail}?subject=X</a>").Scene().Contains("?subject=X"));
        var narrowList = Render("<ul><li width='10'>Full list label</li></ul><table><tr><td width='48' nowrap>Amount</td></tr></table>").Scene();
        Verify(!narrowList.Contains("\"width\":\"10\"") && narrowList.Contains("\"width\":\"48\"") &&
            narrowList.Contains("\"white-space\":\"nowrap\"") && narrowList.Contains("Full list label"));

        foreach (var style in new[] { "width:0;overflow:hidden", "height:1px;overflow-y:clip", "max-width:2px;overflow-x:hidden" })
        {
            var clipped = Render($"<div style='{style}'><img src='{avatar}'>Hidden label</div><p>Shown</p>");
            Verify(clipped.Remote.Length == 0 && !clipped.Scene().Contains("Hidden label") && clipped.Text == "Shown");
        }
        var rules = string.Concat(Enumerable.Range(1, 200).Select(i => ".rule" + i + "{color:red}"));
        var spent = Render($"<style>{rules}.private {{ display:none }}</style>{Repeat("<span>x</span>", 4050)}<img class='private' src='{avatar}'>");
        Verify(!spent.Truncated && spent.Remote.Length == 0);
        var spaced = Render("<pre>Key\tValue\nA\t100</pre>");
        Verify(!spaced.Truncated && spaced.Scene().Contains(@"Key\tValue") && spaced.Scene().Contains(@"A\t100"));
        Verify(Render("<pre>" + Repeat("item\n", 1501) + "</pre>").Truncated);
        Verify(Render("<div>" + new string('z', 40001) + "</div>").Truncated);
        Verify(new MailDocument(letter with { Html = null, Text = new string('A', 30001) }, true, 420).Truncated);
        Verify(!Render("<div plainText='true'>sender</div>").Scene().Contains("plainText"));
        Verify(new MailDocument(letter with { Html = "<p>Text</p>" }, true, 399, "simple").Scene().Contains("\"plainText\":true"));
        var ink = new Tone(14, 70, 103).Legible(Tone.Paper(true), true);
        Verify(ink.Contrast(Tone.Paper(true)) >= 5.5);
    }
}
