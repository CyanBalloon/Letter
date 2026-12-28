using System.Text.Json;

namespace Letter;

internal sealed partial class GraphMailbox
{
    // Microsoft Graph reportMessage is a message-level action, unlike the
    // folder-scoped move. Check the original parent before submitting feedback.
    async Task<Moved> IMailbox.Report(string id, string source, string destination, string mode)
    {
        string path = "me/messages/" + Escape(id);
        var item = await Get(path + "?$select=id,parentFolderId,isDraft");
        if (Str(item, "id") != id || Str(item, "parentFolderId") != source || Truth(item, "isDraft"))
            throw new LetterException("This message changed. Refresh the folder before reporting it.", "conflict");

        // Undo from a custom folder or Archive needs an explicit move back.
        // Request the correction in place first so the message avoids Inbox.
        bool restore = mode == "restore";
        string reported;
        try
        {
            var response = await JsonRequest(HttpMethod.Post, path + "/reportMessage", new Dictionary<string, object>
            {
                ["ReportAction"] = mode == "junk" ? "junk" : "notJunk",
                ["IsMessageMoveRequested"] = !restore
            });
            reported = Str(response, "id");
            if (reported == "" || Str(response, "parentFolderId") != (restore ? source : destination))
                throw new LetterException("Outlook accepted the report but the folder is unconfirmed. Refresh to check.", "report");
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException or
            GraphError { Status: 408 or >= 500 })
        {
            // Never submit the report twice after a lost response.
            throw new LetterException("Outlook didn’t confirm the report. Check the folder before trying again.", "report");
        }
        if (!restore) return new Moved(reported, destination);
        try { return await Move(reported, source, destination); }
        catch (Exception ex) when (ex is LetterException or GraphError or HttpRequestException or OperationCanceledException or JsonException)
        {
            throw new LetterException("Reported as not junk. Outlook couldn’t confirm moving it back. Refresh to check.", "report");
        }
    }
}
