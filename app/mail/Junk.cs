using System.Net.Http.Json;
using System.Text.Json;

namespace Letter;

internal sealed partial class GraphMailbox
{
    private sealed record ReportItem(string? Id, string? ParentFolderId, bool? IsDraft);

    private async Task<ReportItem?> ReadReportItem(HttpResponseMessage response)
    {
        using (response)
        {
            try { return await response.Content.ReadFromJsonAsync<ReportItem>(Wire.Json, ct); }
            catch (JsonException) { return null; } // A 2xx reply can be empty or incomplete.
        }
    }

    // reportMessage is a message-level action. Verify the original folder
    // before submitting feedback, then only follow the original immutable ID.
    async Task<Moved> IMailbox.Report(string id, string source, string destination, string mode)
    {
        string path = "me/messages/" + Escape(id);
        string lookup = path + "?$select=id,parentFolderId,isDraft";
        bool restore = mode == "restore";
        HttpResponseMessage response;
        try
        {
            var item = await ReadReportItem(await Request(HttpMethod.Get, lookup));
            if (item?.Id != id || item.ParentFolderId != source || item.IsDraft != false)
                throw ReportConflict();

            // Undo from Archive or a custom folder corrects feedback in place
            // before moving back, so the message doesn't pass through Inbox.
            response = await Request(HttpMethod.Post, path + "/reportMessage", new Dictionary<string, object>
            {
                ["ReportAction"] = mode == "junk" ? "junk" : "notJunk",
                ["IsMessageMoveRequested"] = !restore
            });
        }
        catch (GraphError ex) when (ex.Status is 404 or 409 or 412) { throw ReportConflict(); }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or
            GraphError { Status: 408 or >= 500 })
        {
            // A lost reply is ambiguous. Reload the view, never replay the POST.
            throw new LetterException("Outlook didn’t confirm the report. Refreshing the folder…", "report");
        }

        try
        {
            var receipt = await ReadReportItem(response);
            if (receipt?.Id == id && receipt.IsDraft != true)
            {
                if (receipt.ParentFolderId == destination) return new Moved(id, destination);
                if (restore && receipt.ParentFolderId == source) return await Move(id, source, destination);
            }

            // A successful report can still describe the pre-move message.
            // Give the move time to appear. Only retry read-only lookups.
            int[] delays = [0, 200, 500, 1000];
            for (int i = 0; i < delays.Length; i++)
            {
                await Task.Delay(delays[i], ct);
                ReportItem? current;
                try { current = await ReadReportItem(await Request(HttpMethod.Get, lookup)); }
                catch (GraphError ex) when (ex.Status is 404 or 408 or >= 500) { continue; }

                if (current is null) continue;
                if (current.Id != id || current.IsDraft == true) break;
                if (current.ParentFolderId == destination) return new Moved(id, destination);
                if (string.IsNullOrEmpty(current.ParentFolderId)) continue;
                if (current.ParentFolderId != source) break;

                // Feedback succeeded but the message stayed put. Scope the
                // move to its original folder to protect concurrent filing.
                if (current.IsDraft == false && (restore || i == delays.Length - 1))
                    return await Move(id, source, destination);
            }
        }
        catch (Exception ex) when (ex is LetterException or GraphError or HttpRequestException or
            OperationCanceledException or JsonException)
        {
            // The client reconciles the folder and counts if verification failed.
        }
        throw new LetterException("Report accepted. Refreshing the folder to check the move…", "report");
    }

    private static LetterException ReportConflict() =>
        new("This message changed. Refreshing the folder…", "conflict");
}
