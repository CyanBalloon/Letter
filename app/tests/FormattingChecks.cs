using System.Text.Json;

namespace Letter;

internal static partial class Checks
{
    static string SentHtml(JsonElement envelope)
    {
        Verify(!envelope.TryGetProperty("comment", out _));
        var body = (envelope.TryGetProperty("message", out var message) ? message : envelope).GetProperty("body");
        Verify(body.GetProperty("contentType").GetString() == "HTML");
        return body.GetProperty("content").GetString()!;
    }

    static void CheckFormatting()
    {
        var plain = ComposeHtml.Build("Hi,\r\n\r\nText\n\nThanks,", null, "Zoë\r\nR&D <Team>");
        Verify(plain.EndsWith("Hi,<br><br>Text<br><br>Thanks,<br><br>Zoë<br>R&amp;D &lt;Team&gt;</div>"));
        Verify(ComposeHtml.Build("Test\n\n", null, "Sig").EndsWith("Test<br><br>Sig</div>"));
        Verify(ComposeHtml.Build(" x  y\tz ", null, "").Contains("&nbsp;x &nbsp;y&nbsp;&nbsp;&nbsp;&nbsp;z&nbsp;"));
        var rich = ComposeHtml.Build("🚀 résumé\none\ntwo\nthree\n<script>",
            new([new(3, 6, 15, "https://example.invalid/?a=1&b=2"), new(10, 3, 1)],
                [new(10, "ul"), new(14, "ul"), new(18, "ol")]), "Me");
        Verify(rich.Contains("<a href=\"https://example.invalid/?a=1&amp;b=2\"><strong><em><u><s>résumé</s></u></em></strong></a>"));
        Verify(rich.Contains("<li><strong>one</strong></li><li>two</li></ul><ol "));
        Verify(rich.EndsWith("<li>three</li></ol>&lt;script&gt;<br><br>Me</div>"));
        Verify(ComposeHtml.Build("Intro\n\nItem", new(null,[new(7,"ul")]), "").Contains("Intro<br><br><ul"));
        Verify(ComposeHtml.Build("Intro\nItem", new(null,[new(6,"ul")]), "").Contains("Intro<ul"));
        Verify(ComposeHtml.Build("mail", new([new(0, 4, 0, "mailto:test@example.invalid")], null), "").Contains(">mail</a>"));
        foreach (var bad in new ComposeFormat[]
        {
            new([new(0, 1, 1)], null), // bisects a surrogate pair
            new([new(0, 2, 16)], null),
            new([new(0, 2, 1),new(0, 2, 2)], null),
            new(null, [new(2, "ol")]),
            new(null, [new(0, "script")]),
            new([new(0, 2, 0, "javascript:alert(1)")], null),
            new([new(0, 2, 0, "https://a@b.invalid")], null),
            new([new(0, 2, 0, "https://a.invalid/\"onclick=x")], null)
        })
        {
            bool rejected = false;
            try { ComposeHtml.Build("🚀 test", bad, ""); }
            catch (LetterException) { rejected = true; }
            Verify(rejected);
        }
    }
}
