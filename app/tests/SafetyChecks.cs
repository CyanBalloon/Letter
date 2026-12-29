using System.Runtime.InteropServices;

namespace Letter;

internal static partial class Checks
{
    static void SafetyChecks(LetterBody letter)
    {
        const string source = "https://news.invalid/cover.jpg";
        const string wrapped = "https://na01.safelinks.protection.outlook.com/?url=https%3A%2F%2Fnews.invalid%2Fa%3Fx%3D2&data=test";
        const string html = """
            <style>.tiny {height:1pt;} .clear {opacity:0.001}</style>
            <img src="https://news.invalid/cover.jpg" width="100%">
            <img src="https://news.invalid/beacon.gif?id=1">
            <img src="https://news.invalid/%74rack/open.php?a=1">
            <img src="https://news.invalid/p" class="tiny">
            <img src="https://news.invalid/p" width="1">
            <img src="https://news.invalid/q" class="clear">
            <img src="https://news.invalid/r" style="max-height:0%">
            <img src="https://news.invalid/z#first" width="200">
            <img src="https://news.invalid/z#last" width="1px">
            <img src="https://news.invalid/wf/open?ref=abc">
            <img src="https://news.invalid/open?rid=123">
            <img src="https://r.example.awstrack.me/I0/demo">
            <img src="https://news.invalid/a" hidden>
            <div style="opacity:0.00"><img src="https://news.invalid/parent"></div>
            <img src="https://news.invalid/store/pixel-case.jpg">
            <a href="https://example.invalid/path"><b>https://news.invalid</b><span hidden> extra text</span></a>
            <a href="https://news.invalid/story">Read more</a>
            <a href="mailto:other@work.invalid">writer@work.invalid</a>
            <a href="https://micros0ft.com/test">Office</a>
            <a href="https://news.invalid.attacker.invalid">news.invalid</a>
            <a href="javascript:void(0)">not a link</a>
            """;
        var body = letter with
        {
            Html = html, Item = letter.Item with { From = new("Writer", "writer@news.invalid"), IsDraft = false },
            ReplyTo = [new("Editor", "editor@reply.news.invalid")]
        };
        var doc = new MailDocument(body, false, 460, account: "reader@news.invalid");
        Verify(doc.Remote is [source, "https://news.invalid/store/pixel-case.jpg"]);
        Verify(doc.BlockedTrackers == 10);
        Verify(!doc.Sender.Flagged);
        Verify(doc.Links.Length == 5 && doc.LinkHints.Count == doc.Links.Length && doc.LinkAlerts == 4);
        Verify(doc.LinkHints[0].Destination == "example.invalid" && doc.LinkHints[0].Warning.Contains("different"));
        Verify(doc.LinkHints[1].Warning == "" && doc.LinkHints[2].Warning != "");
        Verify(doc.LinkHints[3].Warning.Contains("resembles"));
        Verify(!doc.Scene().Contains("attacker.invalid"));
        Verify(new MailDocument(body, true, 510, "original").BlockedTrackers == doc.BlockedTrackers);
        Verify(new MailDocument(body, true, 510, "simple").Remote.Length == 0);
        LinkHint Link(string url, string caption = "Read more") => MailSafety.InspectLink(url, caption, "");
        var safe = Link(wrapped, "news.invalid");
        Verify(safe.Warning == "" && safe.Destination.StartsWith("news.invalid") && safe.Destination.Contains("Safe Links"));
        Verify(Link(wrapped, "shop.invalid").Warning != "");
        Verify(Link(wrapped.Replace(".com/", ".com.evil.invalid/")).Destination.EndsWith("evil.invalid"));
        Verify(Link("http://news.invalid").Warning.Contains("HTTP"));
        Verify(Link("https://bücher.example").Warning == "");
        Verify(Link("https://раypal.com").Warning != "");
        Verify(Link("https://microsoft.com.fake.invalid").Warning != "");
        Verify(Link("https://office.microsoft.com.fake.invalid").Warning != "");
        Verify(Link("https://www.example.invalid", "Example.invalid").Warning == "");
        Verify(Link("https://example.invalid", "Confirm your order").Warning == "");
        Verify(Link("https://example.invalid", "Example\u202e").Warning != "");
        SenderNotice Sender(string name, string address) => MailSafety.InspectSender(
            body with { Item = body.Item with { From = new(name, address) }, ReplyTo = [] }, "letter.invalid");
        Verify(Sender("Writer", "writer@news.invalid").Sender == "");
        Verify(Sender("microsoft account team", "team@accountprotection.microsoft.com").Sender == "");
        Verify(Sender("Microsoft account team", "team@office.invalid").Flagged);
        Verify(Sender("Editor <editor@news.invalid>", "sender@other.invalid").Flagged);
        Verify(Sender("editor@news.invalid", "editor@news.invalid").Sender == "");
        Verify(Sender("Нelp\u202e", "sender@other.invalid").Flagged);
        Verify(Sender("Updates", "news@outl00k.com").Flagged);
        Verify(Sender("Writer", "invalid").Flagged);
        var redirect = MailSafety.InspectSender(body with { ReplyTo = [new("Payments", "pay@another.invalid")] }, "");
        Verify(redirect.Sender == "" && redirect.Reply.Contains("another.invalid"));
    }

    static async Task AttachmentChecks(string temp)
    {
        var folder = Directory.CreateDirectory(Path.Combine(temp, "attachments")).FullName;
        var target = Path.Combine(folder, "safe.txt");
        var data = "plain demo"u8.ToArray();
        await AttachmentSafety.Save(target, data, default);
        Verify(File.ReadAllBytes(target).SequenceEqual(data));
        Verify(File.ReadLines(target + ":Zone.Identifier").Any(line => line is "ZoneId=3" or "ZoneId=4"));

        var other = Path.Combine(folder, "other.txt");
        foreach (long expected in new[] {data.LongLength-1,data.LongLength+1,AttachmentSafety.Limit+1L})
        {
            using var input = new MemoryStream(data);
            try { await AttachmentSafety.Save(other,input,expected,default,_=>Verify(false)); Verify(false); }
            catch (LetterException) { Verify(!File.Exists(other) && !Directory.EnumerateDirectories(folder).Any()); }
        }
        string bigSource=Path.Combine(folder,"source.bin");
        await using (var big=File.Open(bigSource, FileMode.CreateNew, FileAccess.ReadWrite))
        {
            big.SetLength(34_000_000);
            string bigCopy=Path.Combine(folder,"big-copy.bin");
            await AttachmentSafety.Save(bigCopy,big,big.Length,default,p=>Verify(new FileInfo(p).Length==big.Length));
            Verify(new FileInfo(bigCopy).Length==big.Length && File.Exists(bigCopy));
        }
        async Task Denied(Action<string> inspect)
        {
            try
            {
                await AttachmentSafety.Save(other, data, default, inspect);
                Verify(false);
            }
            catch (LetterException ex) { Verify(ex.Code == "attachment"); }
            Verify(!File.Exists(other) && !Directory.EnumerateDirectories(folder).Any());
        }
        await Denied(path =>
        {
            Verify(Path.GetFileName(path) == "other.txt" && !File.Exists(other));
            Verify(File.ReadAllBytes(path).SequenceEqual(data));
            throw new COMException();
        });
        await Denied(File.Delete);
        await Denied(path => File.WriteAllText(path, "changed"));
        await AttachmentSafety.Save(other, data, default, path => File.Delete(path + ":Zone.Identifier"));
        Verify(File.ReadAllText(other + ":Zone.Identifier").Contains("ZoneId=3"));
        string strict = Path.Combine(folder, "strict.txt");
        await AttachmentSafety.Save(strict, data, default, path =>
            File.WriteAllText(path + ":Zone.Identifier", "[ZoneTransfer]\r\nZoneId=4\r\n"));
        Verify(File.ReadAllText(strict + ":Zone.Identifier").Contains("ZoneId=4"));
        string cancelled = Path.Combine(folder, "cancelled.txt");
        using var cancel = new CancellationTokenSource();
        try
        {
            await AttachmentSafety.Save(cancelled, data, cancel.Token, _ => cancel.Cancel());
            Verify(false);
        }
        catch (OperationCanceledException) { Verify(!File.Exists(cancelled)); }
        var third = Path.Combine(folder, "existing.txt");
        try
        {
            await AttachmentSafety.Save(third, data, default, path => File.WriteAllText(third, "existing"));
            Verify(false);
        }
        catch (IOException) { Verify(File.ReadAllText(third) == "existing"); }
        Verify(!Directory.EnumerateDirectories(folder).Any());
        static string Risk(string name, string mime = "application/octet-stream") =>
            AttachmentSafety.Warning(new("test", name, 4, mime, true));
        foreach (string name in new[] { "notes.txt", "Budget.2026.final.pdf", "v1.2.zip", "trip.JPG", "data.tar.gz" })
            Verify(Risk(name) == "");
        foreach (string name in new[] { "run.BAT", "notes.docx.ps1", "shortcut.LNK", "photos.pdf.exe  ", "file.docm",
                     "alert.hta", "report\u202eexe.pdf", "readme.js", "quote.html", "sales.xlsm", "notes.url", "file.scr" })
            Verify(Risk(name) != "");
        Verify(Risk("cover.pdf", "application/x-msdownload") != "");
        Verify(Risk("report.pdf.ExE").Contains("Double extension"));
        Verify(AttachmentSafety.SuggestedName(new string('X', 220) + ".exe").EndsWith(".exe"));
        Verify(AttachmentSafety.SuggestedName("cover\u202eexe.pdf") == "coverexe.pdf");
    }
}
