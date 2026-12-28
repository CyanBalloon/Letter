using System.Net;
using System.Net.Http.Headers;
using System.Net.Mail;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Letter;

// A single access token always represents one signed-in user. No request may
// supply an address to select another mailbox. Credentials stay in this process.
internal sealed partial class GraphMailbox(HttpClient http, string token, CancellationToken ct,
    string account = "", MessageCursors? cursorStore = null)
{
    private readonly MessageCursors cursors = cursorStore ?? new();
    private const string Base = "https://graph.microsoft.com/v1.0/";
    private const string Fields = "id,parentFolderId,subject,from,sender,toRecipients,receivedDateTime,sentDateTime,bodyPreview,isRead,flag,hasAttachments,isDraft";
    private const string FolderFields = "id,displayName,unreadItemCount,childFolderCount";
    private static readonly string[] Roles = ["inbox", "archive", "sentitems", "drafts", "junkemail", "deleteditems"];
    private static readonly string[] OtherBuiltIns = ["clutter","conflicts","conversationhistory","localfailures","outbox","scheduled","searchfolders","serverfailures","syncissues"];
    private static string Escape(string id)
    {
        if (string.IsNullOrWhiteSpace(id) || id is "." or ".." || id.Length > 8192 || id.Any(char.IsControl))
            throw new LetterException("This Outlook item has an invalid identifier.");
        return Uri.EscapeDataString(id);
    }

    private static Uri Endpoint(string path)
    {
        var uri = new Uri(new Uri(Base), path);
        if (!uri.AbsoluteUri.StartsWith(Base, StringComparison.Ordinal) || uri.UserInfo != "" || uri.Fragment != "")
            throw new LetterException("Outlook returned an unexpected page address.");
        return uri;
    }

    private async Task<HttpResponseMessage> Request(HttpMethod method, string path, object? data = null)
    {
        for (int attempt = 0; ; attempt++)
        {
            using var request = new HttpRequestMessage(method, Endpoint(path));
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            request.Headers.TryAddWithoutValidation("Prefer", "IdType=\"ImmutableId\", outlook.body-content-type=\"html\"");
            if (data is not null) request.Content = JsonContent.Create(data, options: Wire.Json);
            var response = await http.SendAsync(request, ct);
            if (response.IsSuccessStatusCode) return response;
            using (response)
            {
                var retry = response.Headers.RetryAfter?.Delta;
                if (method == HttpMethod.Get && attempt == 0 &&
                    response.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable &&
                    retry is { TotalSeconds: >= 0 and <= 4 })
                {
                    await Task.Delay(retry.Value, ct);
                    continue;
                }
                string code = "";
                try { code = JsonNode.Parse(await response.Content.ReadAsStringAsync(ct))?["error"]?["code"]?.ToString() ?? ""; }
                catch (JsonException) { }
                throw Error((int)response.StatusCode, code);
            }
        }
    }

    private static GraphError Error(int status, string code) => new(status, code, status switch
    {
        401 => "Microsoft needs a fresh sign-in. Reconnect this account in Settings.",
        403 => "Outlook denied access. Check your Microsoft mail permissions or ask your administrator.",
        404 => "This message or folder has moved or is no longer available. Refresh to see the latest mail.",
        409 or 412 => "Outlook changed the item. Refresh before trying again.",
        413 => "The message or its attachments are too large for Outlook.",
        429 => "Outlook is busy. Wait a moment before refreshing.",
        >= 500 => "Outlook is temporarily unavailable. Refresh when it is back online.",
        _ => $"Outlook could not complete the request ({status}{(code.Length > 0 && code.Length < 75 ? ", " + code : "")})."
    });

    private async Task<JsonNode> JsonRequest(HttpMethod method, string path, object? data = null)
    {
        using var response = await Request(method, path, data);
        return JsonNode.Parse(await response.Content.ReadAsStringAsync(ct)) ?? throw new LetterException("Outlook returned an empty response.");
    }
    private Task<JsonNode> Get(string path) => JsonRequest(HttpMethod.Get, path);
    private static string Str(JsonNode? node, string key) => node?[key]?.GetValue<string>() ?? "";
    private static int Number(JsonNode node, string key) => node[key]?.GetValue<int>() ?? 0;
    private static bool Truth(JsonNode node, string key) => node[key]?.GetValue<bool>() == true;
    private static IEnumerable<JsonNode> Rows(JsonNode node, string key = "value")
        => node[key]?.AsArray().OfType<JsonNode>() ?? throw new LetterException("An Outlook response was incomplete.");

    public async Task<Contact> Profile()
    {
        var data = await Get("me?$select=displayName,mail,userPrincipalName");
        var email = Str(data,"mail");
        if (email.Length == 0) email = Str(data,"userPrincipalName");
        if (email.Length == 0) throw new LetterException("No Microsoft email address was found.");
        return new Contact(Str(data,"displayName"), email);
    }

    // Resolve special folders by Microsoft's documented well-known names. The
    // display name might be translated or identical to a user's custom folder.
    private async Task<Dictionary<string, JsonNode>> Special()
    {
        var requests = Roles.Concat(OtherBuiltIns).Select(role => new
        {
            id = role, method = "GET", url = $"/me/mailFolders/{role}?$select={FolderFields}"
        }).ToArray();
        var result = await JsonRequest(HttpMethod.Post, "$batch", new { requests });
        var special = new Dictionary<string, JsonNode>();
        foreach (var row in Rows(result, "responses"))
        {
            string role = Str(row, "id");
            int status = Number(row,"status");
            if ((status == 404 && role != "inbox") || (status != 200 && OtherBuiltIns.Contains(role))) continue;
            if (status != 200) throw Error(status, "");
            if ((Roles.Contains(role) || OtherBuiltIns.Contains(role)) && row["body"] is { } body && Str(body,"id") != "") special[role] = body;
        }
        if (!special.ContainsKey("inbox")) throw new LetterException("Could not find the Outlook inbox for this account.");
        return special;
    }

    public async Task<Folder[]> Folders()
    {
        var special = await Special();
        var result = new List<Folder>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        async Task Walk(string root, int level)
        {
            var rows = new List<JsonNode>();
            string url = root + "?$top=100&$select=" + FolderFields;
            do
            {
                var data = await Get(url);
                rows.AddRange(Rows(data));
                url = Str(data,"@odata.nextLink");
            } while (url != "");

            if (level == 0)
            {
                rows.InsertRange(0, Roles.Where(special.ContainsKey).Select(r => special[r]));
            }
            foreach (var row in rows)
            {
                string id = Str(row,"id");
                if (id.Length == 0 || !seen.Add(id)) continue;
                string role = special.FirstOrDefault(pair => Str(pair.Value,"id") == id).Key ?? "folder";
                // Keep only built-ins that Outlook actually lists. Never add a
                // hidden diagnostics folder simply because its ID resolved.
                if (OtherBuiltIns.Contains(role)) role = "system";
                result.Add(new Folder(id, Str(row,"displayName"), role, Number(row,"unreadItemCount"), level));
                if (Number(row,"childFolderCount") > 0 && level < 64)
                    await Walk("me/mailFolders/" + Escape(id) + "/childFolders", level + 1);
            }
        }
        await Walk("me/mailFolders", 0);
        return result.ToArray();
    }

    private static Contact Recipient(JsonNode? entry)
    {
        var address = entry?["emailAddress"];
        return new Contact(Str(address,"name"), Str(address,"address"));
    }
    private static Contact[] Recipients(JsonNode? array)
        => array?.AsArray().Select(Recipient).Where(c => c.Address.Length > 0).ToArray() ?? [];

    private static Item ParseItem(JsonNode row)
    {
        var date = Str(row, "receivedDateTime");
        if (date.Length == 0) date = Str(row, "sentDateTime");
        return new Item(Str(row,"id"), Str(row,"parentFolderId"), Str(row,"subject"),
            Recipient(row["from"] ?? row["sender"]), Recipients(row["toRecipients"]), date, Str(row,"bodyPreview"),
            Truth(row,"isRead"), Str(row["flag"],"flagStatus") == "flagged", Truth(row,"hasAttachments"), Truth(row,"isDraft"));
    }

    public async Task<Page> Messages(string folder, string search, string? next)
    {
        string path = $"me/mailFolders/{Escape(folder)}/messages";
        string url = path + "?$top=50&$select=" + Fields;
        if (!string.IsNullOrEmpty(next))
        {
            // Use the service's entire URL, including any opaque skip token.
            // Get still enforces the Graph origin before attaching the token.
            url = cursors.Resolve(account,folder,search,next);
        }
        else if (string.IsNullOrWhiteSpace(search)) url += "&$orderby=receivedDateTime%20desc";
        else
        {
            string query = search.Trim().Replace("\"", " ").Replace("\r"," ").Replace("\n"," ");
            url += "&$search=" + Uri.EscapeDataString("\"" + query + "\"");
        }
        JsonNode data;
        try { data = await Get(url); }
        catch (GraphError ex) when (!string.IsNullOrEmpty(next) && ex.Status is 400 or 410)
        {
            throw new LetterException("Outlook rejected this page link. Retry to get a new one.","pageExpired");
        }
        var items = Rows(data).Select(ParseItem).Where(item => item.Folder == folder && item.Id != "").ToArray();
        string continuation = Str(data,"@odata.nextLink");
        return new Page(items, continuation.Length == 0 ? null : cursors.Remember(account,folder,search,continuation));
    }

    public async Task<LetterBody> Read(string id)
    {
        var path = "me/messages/" + Escape(id);
        var data = await Get(path + "?$select=" + Fields + ",body,ccRecipients,replyTo,webLink");
        var body = Str(data["body"], "content");
        var html = Str(data["body"], "contentType").Equals("html", StringComparison.OrdinalIgnoreCase);
        var inline = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        bool hasCids = html && body.Contains("cid:", StringComparison.OrdinalIgnoreCase);
        long remaining = 6 * 1024 * 1024;
        var files = new List<Attachment>();
        bool incomplete = false;
        // Inline-only messages can have hasAttachments=false. Load embedded
        // rasters from this exact message, with no external image requests.
        if (Truth(data,"hasAttachments") || hasCids)
        {
            try
            {
                string url = path + "/attachments?$select=id,name,size,contentType,isInline&$top=50";
                do
                {
                    var attachments = await Get(url);
                    foreach (var f in Rows(attachments))
                    {
                        var file = new Attachment(Str(f,"id"), Str(f,"name"), f["size"]?.GetValue<long>() ?? 0,
                            Str(f,"contentType"), Str(f,"@odata.type") == "#microsoft.graph.fileAttachment");
                        if (!Truth(f,"isInline")) { files.Add(file); continue; }
                        string type = file.ContentType.ToLowerInvariant();
                        if (!hasCids || !file.CanSave || type is not ("image/png" or "image/jpeg" or "image/gif" or "image/webp")
                            || file.Size > remaining || inline.Count >= 16)
                        {
                            if (hasCids) files.Add(file);
                            continue;
                        }
                        var part = await Get(path + "/attachments/" + Escape(file.Id));
                        var cid = Str(part, "contentId").Trim('<','>').ToLowerInvariant();
                        var content = Str(part,"contentBytes");
                        long bytes = content.Length * 3L / 4L;
                        if (cid.Length > 0 && bytes > 0 && bytes <= remaining)
                        {
                            inline[cid] = "data:" + type + ";base64," + content;
                            remaining -= bytes;
                        }
                        else files.Add(file);
                    }
                    url = Str(attachments, "@odata.nextLink");
                } while (url.Length > 0);
            }
            catch (Exception e) when (!ct.IsCancellationRequested && e is GraphError or HttpRequestException or TaskCanceledException)
            {
                incomplete = true;
            }
        }
        return new LetterBody(ParseItem(data), html ? "" : body, Recipients(data["ccRecipients"]),
            Recipients(data["replyTo"]), files.ToArray(), Str(data,"webLink"), html ? body : null, inline, incomplete);
    }

    public async Task<byte[]> Download(string id, string attachment)
    {
        using var r = await Request(HttpMethod.Get, $"me/messages/{Escape(id)}/attachments/{Escape(attachment)}/$value");
        return await r.Content.ReadAsByteArrayAsync(ct);
    }

    public async Task Update(string id, bool? read, bool? flagged)
    {
        var values = new JsonObject();
        if (read.HasValue) values["isRead"] = read.Value;
        if (flagged.HasValue) values["flag"] = new JsonObject { ["flagStatus"] = flagged.Value ? "flagged" : "notFlagged" };
        if (values.Count == 0) throw new LetterException("Select an action.");
        using var response = await Request(HttpMethod.Patch, "me/messages/" + Escape(id), values);
    }

    public async Task<Moved> Move(string id, string source, string destination)
    {
        _ = Escape(destination);
        if (source == destination) throw new LetterException("The message is already in that folder.");
        // Folder-scoped move avoids silently moving mail that was already filed elsewhere in Outlook.
        var path = $"me/mailFolders/{Escape(source)}/messages/{Escape(id)}/move";
        try
        {
            var moved = await JsonRequest(HttpMethod.Post, path, new { destinationId = destination });
            if (Str(moved,"parentFolderId") == destination && Str(moved,"id") != "")
                return new Moved(Str(moved,"id"), destination);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested &&
            (ex is GraphError { Status: 404 or 409 or 412 or >= 500 } or HttpRequestException or TaskCanceledException or JsonException))
        {
            // A lost response can follow a successful move. Check by immutable ID, never replay it.
        }

        var current = await Get($"me/messages/{Escape(id)}?$select=id,parentFolderId");
        if (Str(current, "parentFolderId") == destination && Str(current,"id") == id) return new Moved(id, destination);
        throw new LetterException("Outlook did not confirm this move. Refresh the folder to check where the message is.", "conflict");
    }

    private static object[] Addresses(string[] recipients) => recipients.Select(address =>
    {
        if (address.Any(char.IsControl) || !MailAddress.TryCreate(address.Trim(), out var mail) ||
            !mail.Address.Contains('@') || mail.Address != address.Trim())
            throw new LetterException("Check each recipient’s email address.");
        return (object)new { emailAddress = new { address = mail.Address } };
    }).ToArray();

    // Keep immediate sends and upload-session drafts on the same Graph schema.
    private static Dictionary<string, object> MessageFields(Outgoing outgoing)
    {
        var mode = outgoing.Mode;
        if (mode is not ("new" or "reply" or "replyAll" or "forward"))
            throw new LetterException("Choose a valid sending action.");
        if (mode is "new" or "forward" && outgoing.To.Length == 0)
            throw new LetterException("Add a recipient before sending.");
        var message = new Dictionary<string, object>();
        if (mode is "new" or "forward" || outgoing.FormattedBody != null && outgoing.To.Length > 0)
            message["toRecipients"] = Addresses(outgoing.To);
        if (outgoing.Cc.Length > 0) message["ccRecipients"] = Addresses(outgoing.Cc);
        if (outgoing.Bcc.Length > 0) message["bccRecipients"] = Addresses(outgoing.Bcc);
        if (mode == "new") message["subject"] = outgoing.Subject;
        if (outgoing.FormattedBody is string html) message["body"] = new { contentType = "HTML", content = html };
        else if (mode == "new") message["body"] = new { contentType = "Text", content = outgoing.Text };
        return message;
    }

    // Graph accepts either message.body or comment, never both. Let Graph
    // resolve reply recipients and thread identity through its native actions.
    private static object ResponsePayload(Outgoing outgoing, Dictionary<string, object> message) =>
        outgoing.FormattedBody is null ? new { message, comment = outgoing.Text } : new { message };

    public async Task Send(Outgoing outgoing)
    {
        var mode = outgoing.Mode;
        var message = MessageFields(outgoing);
        if (outgoing.Files.Length > 0)
        {
            if (outgoing.Files.Sum(f => (long)f.Data.Length) > 3_500_000)
                throw new LetterException("Keep the combined attachment size under 2.5 MB.");
            message["attachments"] = outgoing.Files.Select(file => new Dictionary<string, object>
            {
                ["@odata.type"] = "#microsoft.graph.fileAttachment", ["name"] = Path.GetFileName(file.Name),
                ["contentType"] = string.IsNullOrWhiteSpace(file.Type) ? "application/octet-stream" : file.Type,
                ["contentBytes"] = file.Data
            }).ToArray();
        }

        string url;
        object payload;
        if (mode == "new")
        {
            url = "me/sendMail";
            payload = new { message, saveToSentItems = true };
        }
        else
        {
            url = $"me/messages/{Escape(outgoing.Original ?? "")}/{mode}";
            payload = ResponsePayload(outgoing, message);
        }
        try
        {
            using var result = await Request(HttpMethod.Post, url, payload);
            if (result.StatusCode != HttpStatusCode.Accepted) throw new LetterException("Check Sent Items before sending again.", "uncertain");
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or GraphError { Status: >= 500 })
        {
            throw new LetterException("Outlook did not confirm sending. Check Sent Items before trying again.", "uncertain");
        }
    }
}
