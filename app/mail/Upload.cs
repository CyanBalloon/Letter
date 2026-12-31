using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Letter;

internal sealed partial class MailEngine
{
    // Only the user's explicit send command enters this path. The editor,
    // autosave and attachment picker have no access to an upload session.
    sealed record Transfer(string Account, long Sequence, CancellationTokenSource Source);
    Transfer? uploading;

    void CancelTransfer(Request r)
    {
        lock (gate)
        {
            if (uploading is { } pending && pending.Account == r.Account &&
                long.TryParse(r.Key, out var target) && pending.Sequence == target)
                pending.Source.Cancel();
        }
    }

    async Task<IMailbox> Submit(Request r, Draft d, Outgoing mail, CancellationToken ct, Action<string, object> ok)
    {
        var files = d.Attachments ?? [];
        var local = new DraftShelf(vault, r.Account).Payloads;
        foreach (var file in files) local.Validate(file);
        long total = files.Sum(f => f.Size);
        if (total > LocalAttachments.Limit) throw new LetterException("Reduce attachments to 150 MB in total.");
        if (total <= LocalAttachments.DirectLimit)
        {
            var direct = await Box(r.Account, ct);
            await direct.Send(mail with { Files = files.Select(local.Small).ToArray() });
            return direct;
        }
        if (Demo) throw new LetterException("Connect Microsoft mail to send large attachments.");

        using var source = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var transfer = new Transfer(r.Account, r.N, source);
        lock (gate) uploading = transfer;
        void Progress(long bytes) => ok("uploadProgress", new { bytes, total, canCancel = true });
        void SubmitOnce()
        {
            // The cancel command and the decision to send share a lock. Once
            // submitting, do not turn a late Cancel into an ambiguous send.
            lock (gate)
            {
                source.Token.ThrowIfCancellationRequested();
                uploading = null;
            }
            ok("uploadProgress", new { bytes = total, total, canCancel = false });
        }
        try
        {
            Progress(0);
            var graph = (GraphMailbox)await Box(r.Account, source.Token);
            await graph.SendFiles(mail, files, local, Progress, SubmitOnce);
            return graph;
        }
        catch (OperationCanceledException) when (source.IsCancellationRequested)
        {
            throw new LetterException("Upload stopped. The draft is saved on this computer.", "cancelled");
        }
        finally
        {
            lock (gate) if (uploading == transfer) uploading = null;
        }
    }
}

internal sealed partial class GraphMailbox
{
    static LetterException TransferError() => new("Outlook could not confirm the attachment upload. Try again.", "upload");
    static LetterException UnknownSend() => new("Outlook did not confirm sending. Check Sent Items and Drafts before trying again.", "uncertain");

    static Uri UploadUri(JsonNode session)
    {
        // This URL is a short-lived credential. Use it unchanged, without the
        // Graph bearer, redirects, persistence, logging or UI disclosure.
        if (!Uri.TryCreate(Str(session, "uploadUrl"), UriKind.Absolute, out var uri) ||
            uri.Scheme != Uri.UriSchemeHttps || !uri.IsDefaultPort || uri.UserInfo != "" || uri.Fragment != "" ||
            uri.IdnHost is not ("outlook.office.com" or "outlook.office365.com" or "outlook.live.com") ||
            !uri.AbsolutePath.StartsWith("/api/", StringComparison.OrdinalIgnoreCase))
            throw TransferError();
        return uri;
    }

    static long Expected(JsonNode? data)
    {
        if (data?["nextExpectedRanges"] is not JsonArray ranges || ranges.Count == 0 ||
            !long.TryParse(ranges[0]?.ToString().Split('-')[0], out long next) || next < 0)
            throw TransferError();
        return next;
    }

    async Task<long> SessionOffset(Uri uri)
    {
        using var probe = new HttpRequestMessage(HttpMethod.Get, uri);
        using var response = await http.SendAsync(probe, ct);
        if (response.StatusCode != HttpStatusCode.OK) throw TransferError();
        return Expected(JsonNode.Parse(await response.Content.ReadAsStringAsync(ct)));
    }

    async Task UploadFile(string path, StoredUpload item, LocalAttachments local, Action<long> progress)
    {
        if (item.Size < 3_000_000)
        {
            var small = local.Small(item);
            using var response = await Request(HttpMethod.Post, path + "/attachments", new Dictionary<string, object>
            {
                ["@odata.type"] = "#microsoft.graph.fileAttachment",
                ["name"] = small.Name,
                ["contentType"] = small.Type,
                ["contentBytes"] = small.Data
            });
            if (response.StatusCode != HttpStatusCode.Created) throw TransferError();
            progress(item.Size);
            return;
        }
        var session = await JsonRequest(HttpMethod.Post, path + "/attachments/createUploadSession",
            new Dictionary<string, object>
            {
                ["AttachmentItem"] = new
                {
                    attachmentType = "file",
                    name = item.File.Name,
                    size = item.Size,
                    contentType = item.File.Type
                }
            });
        var uri = UploadUri(session);
        if (Expected(session) != 0) throw TransferError();
        long offset = 0;
        foreach (byte[] chunk in local.Chunks(item))
        {
            long start = offset;
            long end = start + chunk.Length;
            int retries = 0;
            while (offset < end)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    using var put = new HttpRequestMessage(HttpMethod.Put, uri);
                    put.Content = new ByteArrayContent(chunk, (int)(offset - start), (int)(end - offset));
                    put.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
                    put.Content.Headers.ContentRange = new ContentRangeHeaderValue(offset, end - 1, item.Size);
                    using var reply = await http.SendAsync(put, ct);
                    if (reply.StatusCode == HttpStatusCode.Created && end == item.Size)
                    {
                        progress(end);
                        return;
                    }
                    if (reply.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable or
                        HttpStatusCode.BadGateway or HttpStatusCode.GatewayTimeout or HttpStatusCode.RequestTimeout)
                    {
                        if (reply.Headers.RetryAfter?.Delta is { } wait)
                        {
                            if (wait.TotalSeconds > 10) throw TransferError();
                            if (wait > TimeSpan.Zero) await Task.Delay(wait, ct);
                        }
                        throw new HttpRequestException();
                    }
                    if (reply.StatusCode == HttpStatusCode.RequestEntityTooLarge) throw Error(413, "SizeLimit");
                    if (reply.StatusCode != HttpStatusCode.OK || end == item.Size) throw TransferError();
                    var next = Expected(JsonNode.Parse(await reply.Content.ReadAsStringAsync(ct)));
                    if (next <= offset || next > end) throw TransferError();
                    offset = next;
                }
                catch (Exception e) when (!ct.IsCancellationRequested && retries < 2 &&
                    e is HttpRequestException or OperationCanceledException)
                {
                    // A connection can fail after the service accepted a range.
                    // Ask for its next byte. Never guess or repeat a send.
                    await Task.Delay(250 * ++retries, ct);
                    long resume = await SessionOffset(uri);
                    if (resume < offset || resume > end || resume >= item.Size) throw TransferError();
                    offset = resume;
                }
                progress(offset);
            }
        }
        throw TransferError();
    }

    async Task<bool> RemoveUnsent(string path, string id)
    {
        // A cancelled upload token cannot perform cleanup. Only remove our
        // newly created immutable ID while it is positively still a draft.
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        try
        {
            var cleanup = new GraphMailbox(http, token, timeout.Token, sharedSession:session);
            var draft = await cleanup.Get(path + "?$select=id,isDraft");
            if (Str(draft, "id") != id || !Truth(draft, "isDraft")) return false;
            using var delete = new HttpRequestMessage(HttpMethod.Delete, Endpoint(path));
            delete.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            if (EntityTagHeaderValue.TryParse(Str(draft, "@odata.etag"), out var tag)) delete.Headers.IfMatch.Add(tag);
            using var reply = await traffic.Send(http, delete, timeout.Token);
            return reply.StatusCode is HttpStatusCode.NoContent or HttpStatusCode.NotFound;
        }
        catch (GraphError e) when (e.Status == 404) { return true; }
        catch (Exception) { return false; }
    }

    internal async Task SendFiles(Outgoing mail, StoredUpload[] files, LocalAttachments local,
        Action<long> progress, Action submitOnce)
    {
        var message = MessageFields(mail);
        string create = "me/messages";
        object payload = message;
        if (mail.Mode != "new")
        {
            string action = mail.Mode switch
            {
                "reply" => "createReply",
                "replyAll" => "createReplyAll",
                "forward" => "createForward",
                _ => throw new LetterException("Choose a valid sending action.")
            };
            create += "/" + Escape(mail.Original ?? "") + "/" + action;
            payload = ResponsePayload(mail, message);
        }
        ct.ThrowIfCancellationRequested();
        string id;
        try
        {
            var draft = await JsonRequest(HttpMethod.Post, create, payload);
            id = Str(draft, "id");
            if (id == "" || id == mail.Original || !Truth(draft, "isDraft")) throw TransferError();
        }
        catch (Exception e) when (e is not GraphError { Status: < 500 })
        {
            throw new LetterException("Not sent. A temporary draft may remain in Outlook. Your local draft was kept.", "upload");
        }
        string path = "me/messages/" + Escape(id);
        bool submitted = false;
        try
        {
            long complete = 0;
            foreach (var file in files)
            {
                ct.ThrowIfCancellationRequested();
                await UploadFile(path, file, local, n => progress(complete + n));
                complete += file.Size;
            }
            submitOnce();
            submitted = true;
            using var result = await Request(HttpMethod.Post, path + "/send");
            if (result.StatusCode != HttpStatusCode.Accepted) throw UnknownSend();
        }
        catch (Exception e) when (submitted && e is not GraphError { Status: >= 400 and < 500 and not 408 })
        {
            throw UnknownSend();
        }
        catch (Exception e)
        {
            bool removed = await RemoveUnsent(path, id);
            string problem = e switch
            {
                OperationCanceledException when ct.IsCancellationRequested => "Upload stopped.",
                GraphError { Status: 413 } or GraphError { Code: "ErrorMessageSizeExceeded" or "ErrorQuotaExceeded" } => "Outlook’s message or mailbox size limit was reached.",
                GraphError { Status: 403 } => "Outlook denied permission to upload or send this message.",
                LetterException { Code: "attachment" } => "Reattach the missing or damaged file.",
                _ => "Outlook could not finish the upload or send."
            };
            throw new LetterException(problem + (removed ? " Not sent. Local draft kept." :
                " Not sent. Check Outlook for a temporary draft. Local draft kept."), ct.IsCancellationRequested ? "cancelled" : "upload");
        }
    }
}
