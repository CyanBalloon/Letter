using System.Text;
using System.Text.Json.Nodes;

namespace Letter;

internal interface IMailbox
{
    Task<Folder[]> Folders();
    Task<Page> Search(string folder, MailQuery query, string? next);
    Task<PinPage> MessagePins(string folder, string[] saved, bool discover);
    Task<LetterBody> Read(string id);
    Task<Item?> FindItem(string id);
    Task Update(string id, bool? read, bool? flagged);
    Task<Moved> Move(string id, string source, string destination);
    Task<Moved> Report(string id, string source, string destination, string mode);
    Task<byte[]> Download(string id, string attachment);
    async Task SaveFile(string id, Attachment file, string destination, CancellationToken ct)
    {
        var bytes = await Download(id,file.Id);
        if (bytes.Length!=file.Size) throw new LetterException("That download was incomplete.");
        await AttachmentSafety.Save(destination,bytes,ct);
    }
    Task Send(Outgoing outgoing);
}

internal sealed partial class GraphMailbox : IMailbox
{
    async Task IMailbox.SaveFile(string id, Attachment file, string destination, CancellationToken cancel)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get,
            Endpoint($"me/messages/{Escape(id)}/attachments/{Escape(file.Id)}/$value"));
        request.Headers.Authorization = new("Bearer",token);
        using var lease = await traffic.Reserve(1, cancel);
        using var response = await http.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,cancel);
        if (response.StatusCode == System.Net.HttpStatusCode.TooManyRequests)
            traffic.Throttle(response.Headers.RetryAfter, 0);
        if (!response.IsSuccessStatusCode) throw Error((int)response.StatusCode,"");
        if (response.Content.Headers.ContentLength is long actual && actual!=file.Size)
            throw new LetterException("The attachment size changed. Refresh the message and try again.");
        await using var stream = await response.Content.ReadAsStreamAsync(cancel);
        await AttachmentSafety.Save(destination,stream,file.Size,cancel);
    }
    async Task<Item?> IMailbox.FindItem(string id)
    {
        try
        {
            var item = ParseItem(await Get("me/messages/" + Escape(id) + "?$select=" + Fields));
            return item.Id == id ? item : null;
        }
        catch (GraphError e) when (e.Status == 404) { return null; }
    }
    Task<PinPage> IMailbox.MessagePins(string folder, string[] saved, bool discover) => MessagePins(folder, saved, discover);
}

// Sample mode has no access token, HTTP client, attachment endpoint, or
// external link handler. Its local work and personal stores never overlap.
internal sealed class SampleMailbox : IMailbox
{
    public static readonly Account[] Identities = [
        new("sample-work","alex@fieldwork.example","Alex Reed"),
        new("sample-personal","alex@personal.example","Alex Reed")
    ];
    public static string Alias(Account account) => account.Id == "sample-work" ? "Work" : "Personal";
    public static void Prepare(JsonObject options)
    {
        options["accounts"] ??= new JsonObject();
        options["pins"] ??= new JsonArray();
        foreach (var a in Identities)
        {
            string key = "id:" + a.Id;
            if (options["accounts"]![key] != null) continue;
            bool work = a.Id == "sample-work";
            options["accounts"]![key] = new JsonObject
            {
                ["alias"] = Alias(a),
                ["seeded"] = true,
                ["expanded"] = true,
                ["defaultSignature"] = "main",
                ["signatures"] = new JsonArray{
                    new JsonObject{["id"]="main",["name"]=work?"Full name":"Personal",["text"]=work?"Alex Reed\nFieldwork Design":"Alex"},
                    new JsonObject{["id"]="short",["name"]="Short",["text"]=work?"Alex":"A."}
                }
            };
            foreach (string folder in new[] { "inbox", work ? "archive" : "junkemail" })
            {
                options["pins"]!.AsArray().Add(new JsonObject { ["account"] = a.Id, ["folder"] = folder });
            }
        }
    }
    readonly Vault vault;
    readonly object sync = new();
    readonly Account account;
    readonly Folder[] tree;
    readonly List<LetterBody> mail;
    readonly Dictionary<string, byte[]> files = new();
    sealed record State(List<LetterBody> Messages, Dictionary<string, byte[]> Files);
    string Name => "local-" + account.Id;
    Contact Self => new(account.Name, account.Address);
    public SampleMailbox(Account owner, Vault vault)
    {
        this.vault = vault; account = owner; bool work = owner.Id == "sample-work";
        tree = [
            new("inbox","Inbox","inbox",0,0),new("archive","Archive","archive",0,0),new("sentitems","Sent","sentitems",0,0),
            new("drafts","Drafts","drafts",0,0),new("junkemail","Junk","junkemail",0,0),new("deleteditems","Deleted","deleteditems",0,0),
            new("f0",work?"Projects":"Trips","folder",0,0),new("f1",work?"Invoices":"Receipts","folder",0,0)
        ];
        if (vault.Load<State>(Name) is { } current) { mail = current.Messages; files = current.Files; return; }
        mail = [];
        if (work)
        {
            Add("Maya Chen", "The first proof", "Hi Alex,\n\nThe first proof is ready. Can you stop by the studio on Thursday to have a look before we go to print?\n\nMaya");
            Add("Noah Ellis", "Paper samples", "Hi Alex,\n\nI’ve attached the list of papers we talked about. The uncoated stock looks especially good with the green ink.\n\nBest,\nNoah", 0, "inbox", false, "Paper samples.txt");
            Add("Ada Park", "Client lunch", "Can we meet a little early on Friday? I’d like to run through the presentation together.\n\nAda", 0, "inbox", false);
            Add("Liam Cole", "Site visit", "Hi Alex,\n\nWe’ll be on site from 8 on Monday. The light is beautiful in the courtyard in the early morning.\n\nLiam", 1);
            Add("North Press", "Print estimate", "Hello Alex,\n\nThe estimate is ready for your review. Delivery is included. Let me know how many copies you need.\n\nAna", 1);
            Add("Sofia Martin", "Timber samples", "The oak samples arrived this afternoon. I’ve left them in the meeting room.\n\nSofia", 2);
            Add("Eli West", "Last light", "Alex,\n\nCaught the last of the light on the way home. This is the one I’d print.\n\nEli", 1, "archive");
            Add("June Park", "Final measurements", "The measurements are all confirmed. We’re good to go.\n\nJune", 5, "archive");
            Add("Maya Chen", "Re: The cover", "Let’s go with the first one.\n\nAlex", 3, "sentitems");
            Add("River House", "Floor plan", "Here’s the latest plan for the first floor.\n\nSimon", 3, "f0");
            Add("North Press", "Payment received", "Thank you for your payment. Your order has been confirmed.", 2, "f1");
            Add("Northline Account", "A new app connected", "A new app connected to your Northline account.", 6, "archive");
            mail[^1] = mail[^1] with { Html = Example };
        }
        else
        {
            Add("Sofia Martin", "Train tickets", "Hi Alex,\n\nHere are our tickets for Saturday. The train leaves at 9:15 from platform six.\n\nSee you there!", 0, "inbox", false, "Tickets.txt");
            Add("Luca Grant", "Sunday lunch", "Are you free for lunch at our place this Sunday? I’ll make the bread.\n\nLuca", 0);
            Add("City Library", "Your books are ready", "The books you reserved are ready to collect at the main desk.", 1);
            Add("Ada Park", "Lisbon in May", "I’ve looked at flights and found a couple of good options. What dates work for you?\n\nAda", 2);
            Add("Rowan Ellis", "Bike route", "Here’s a route for this weekend. It’s about 32 km through the woods.", 3, "archive");
            Add("Travel Offers", "Summer specials", "This week’s travel offers are available until Friday.", 2, "junkemail", false);
            Add("Sofia Martin", "Your itinerary", "We’ve booked the same train back on Sunday evening. See you Saturday!", 3, "f0");
        }
        Save();
    }
    void Add(string sender, string subject, string text, int days = 0, string folder = "inbox", bool read = true, string? attachment = null)
    {
        var contact = new Contact(sender, sender.Split(' ')[0].ToLowerInvariant() + "@mail.example");
        var sent = folder == "sentitems";
        var date = DateTimeOffset.Now.Date.AddDays(-days).AddHours(10 - Math.Min(3, mail.Count)).AddMinutes(42 - mail.Count * 3);
        string id = "mail-" + mail.Count;
        var item = new Item(id, folder, subject, sent ? Self : contact, [sent ? contact : Self], new DateTimeOffset(date).ToString("O"), MailDocument.Clean(text, 420), read, false, attachment != null, false);
        Attachment[] attached = [];
        if (attachment != null)
        {
            string file = "file-" + id;
            files[file] = Encoding.UTF8.GetBytes(subject + "\r\n\r\n" + text);
            attached = [new(file, attachment, files[file].Length, "text/plain", true)];
        }
        mail.Add(new(item, text, [], [], attached, "", null, [], false));
    }
    void Save() => vault.Save(Name, new State(mail, files));
    LetterBody Body(string id) => mail.FirstOrDefault(b => b.Item.Id == id) ?? throw new LetterException("This sample message is unavailable.");
    public Task<Folder[]> Folders()
    {
        lock (sync) return Task.FromResult(tree.Select(f => f with { Unread = mail.Count(m => m.Item.Folder == f.Id && !m.Item.Read) }).ToArray());
    }
    public Task<Page> Search(string folder, MailQuery query, string? next)
    {
        lock (sync)
        {
            var rows = mail.Where(m => (query.Wide || m.Item.Folder == folder) && query.MatchSample(m))
                .Select(m => m.Item).OrderByDescending(m => m.Date).ToArray();
            return Task.FromResult(new Page(rows, null));
        }
    }
    public Task<PinPage> MessagePins(string folder, string[] saved, bool discover)
    {
        lock (sync)
        {
            var found = mail.Select(m => m.Item).Where(m => m.Folder == folder && saved.Contains(m.Id)).ToArray();
            return Task.FromResult(new PinPage(found, [], saved.Except(found.Select(m => m.Id)).ToArray(), false));
        }
    }
    public Task<Item?> FindItem(string id) { lock (sync) return Task.FromResult(mail.FirstOrDefault(x => x.Item.Id == id)?.Item); }
    public Task<LetterBody> Read(string id) { lock (sync) return Task.FromResult(Body(id)); }
    public Task Update(string id, bool? read, bool? flagged)
    {
        lock (sync)
        {
            var m = Body(id);
            mail[mail.IndexOf(m)] = m with { Item = m.Item with { Read = read ?? m.Item.Read, Flagged = flagged ?? m.Item.Flagged } };
            Save(); return Task.CompletedTask;
        }
    }
    // Keep reports inside the sample store. There is no Microsoft account here.
    public Task<Moved> Report(string id, string source, string destination, string mode) =>
        Move(id, source, destination);

    public Task<Moved> Move(string id, string source, string destination)
    {
        lock (sync)
        {
            var m = Body(id);
            if (m.Item.Folder != source || !tree.Any(f => f.Id == destination)) throw new LetterException("Choose a different folder.");
            mail[mail.IndexOf(m)] = m with { Item = m.Item with { Folder = destination } };
            Save(); return Task.FromResult(new Moved(id, destination));
        }
    }
    public Task<byte[]> Download(string id, string attachment)
    {
        lock (sync)
        {
            if (!Body(id).Files.Any(f => f.Id == attachment)) throw new LetterException("Choose a sample attachment.");
            return Task.FromResult(files[attachment]);
        }
    }
    public Task Send(Outgoing d)
    {
        lock (sync)
        {
            var parent = d.Mode == "new" ? null : Body(d.Original!);
            Contact[] Contacts(string[] recipients) => recipients.Select(address =>
            {
                if (!System.Net.Mail.MailAddress.TryCreate(address, out var m)) throw new LetterException("Check the recipient addresses.");
                return new Contact(m.DisplayName, m.Address);
            }).ToArray();
            var to = d.To.Length == 0 && d.Mode is ("reply" or "replyAll") ? new[] { parent!.Item.From } : Contacts(d.To);
            if (to.Length == 0) throw new LetterException("Add a recipient.");
            var cc = Contacts(d.Cc);
            if (d.Mode == "replyAll") cc = cc.Concat(parent!.Cc).Distinct().ToArray();
            _ = Contacts(d.Bcc);
            var attached = d.Files.Select(f =>
            {
                var key = Guid.NewGuid().ToString("N"); files[key] = Convert.FromBase64String(f.Data);
                return new Attachment(key, f.Name, files[key].Length, f.Type, true);
            }).ToArray();
            string text = d.Text + (parent == null ? "" : "\n\n-----Original Message-----\n" + parent.Text);
            var item = new Item(Guid.NewGuid().ToString("N"), "sentitems", d.Subject, Self, to, DateTimeOffset.Now.ToString("O"), MailDocument.Clean(text, 420), true, false, attached.Length > 0, false);
            string? html = d.FormattedBody;
            if (html != null && parent != null)
                html += "<hr><div>-----Original Message-----</div>" + ComposeHtml.Build(parent.Text, null, "");
            mail.Insert(0, new(item, text, cc, [], attached, "", html, [], false));
            Save(); return Task.CompletedTask;
        }
    }
    const string Example = """
<!doctype html><html><head><style>
    .mark{font-size:17px;font-weight:600;color:#727272}
    .title{font:300 38px/1.25 "Segoe UI",sans-serif;color:#2672ec;padding:5px 0 22px}
    .body{font:15px/1.5 "Segoe UI",Arial,sans-serif;color:#282828}
    .action{display:inline-block;color:#ffffff;background:#0067b8;font-weight:600;padding:8px 20px;text-decoration:none}
    </style></head><body style="background-color:#fff"><table role="presentation" cellpadding="0" cellspacing="0" width="100%">
    <tr><td class="mark">Northline account</td></tr>
    <tr><td class="title">A new app has access to your data</td></tr>
    <tr><td class="body"><p>Letter connected to your account <a href="mailto:alex@fieldwork.example">alex@fieldwork.example</a>.</p>
    <p>If you didn’t grant access, review the apps connected to your account.</p>
    <p style="margin:24px 0"><a class="action" href="https://example.org/manage?ref=sample">Manage your apps</a></p>
    <p>You can also change where you receive <a href="https://example.org/preferences">account notifications</a>.</p>
    <p>Thanks,<br>The Northline team</p></td></tr></table></body></html>
""";
}
