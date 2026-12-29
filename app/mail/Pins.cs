using System.Text.Json.Nodes;

namespace Letter;

internal sealed partial class GraphMailbox
{
    // These Exchange timestamps can be present on items pinned by Outlook.
    // They are a read-only compatibility hint, never part of a PATCH or a move.
    // No mail request or local pin depends on the store exposing this field.
    private const string PinProperty = "SystemTime 0x0F02";

    private static bool IsOutlookPin(JsonNode item) =>
        item["singleValueExtendedProperties"] is JsonArray properties && properties.OfType<JsonNode>().Any(p =>
            (Str(p,"id").Equals(PinProperty, StringComparison.OrdinalIgnoreCase) ||
             Str(p,"id").Equals("SystemTime 0x0F01", StringComparison.OrdinalIgnoreCase) ||
             Str(p,"id").Equals("SystemTime 0xF01", StringComparison.OrdinalIgnoreCase) ||
             Str(p,"id").Equals("SystemTime 0xF02", StringComparison.OrdinalIgnoreCase)) &&
            Str(p,"value").StartsWith("4500-", StringComparison.Ordinal));

    private async Task<Item[]> OutlookPins(string folder, bool exact = false)
    {
        var path = $"me/mailFolders/{Escape(folder)}/messages";
        // Existence alone isn't sufficient. Some stores set 0x0F02 to the
        // delivery time on ordinary messages. Never scan the entire folder.
        var field = exact ? "SystemTime 0x0F01" : PinProperty;
        var comparison = exact ? "eq" : "ge";
        var filter = Uri.EscapeDataString($"singleValueExtendedProperties/any(p:p/id eq '{field}' and p/value {comparison} '4500-09-01T00:00:00Z')");
        var expand = Uri.EscapeDataString($"singleValueExtendedProperties($filter=id eq '{field}')");
        string url = path + "?$top=100&$select=" + Fields + "&$filter=" + filter + "&$expand=" + expand;
        var result = new List<Item>();
        var seen = new HashSet<string>();
        do
        {
            if (!seen.Add(url))
                throw new LetterException("Outlook returned an invalid pin list.");
            JsonNode data;
            try { data = await Get(url); }
            catch (GraphError ex) when (!exact && seen.Count==1 && ex.Status==400)
            {
                return await OutlookPins(folder,exact:true);
            }
            var matches=Rows(data).Where(IsOutlookPin).Select(ParseItem).Where(m => m.Folder == folder && m.Id != "").ToArray();
            if(matches.Length==0)break;
            result.AddRange(matches);
            url = Str(data,"@odata.nextLink");
        } while (url.Length > 0);
        return result.ToArray();
    }

    // Fetch only summaries for locally pinned IDs outside the loaded pages.
    // Never use an old preview or a body read as evidence of current membership.
    internal async Task<PinPage> MessagePins(string folder, string[] ids, bool discover)
    {
        string scope = "/me/mailFolders/" + Escape(folder) + "/messages/";
        var saved = new List<Item>();
        var missing = new List<string>();
        bool partial = false;
        foreach (var batch in ids.Distinct(StringComparer.Ordinal).Chunk(20))
        {
            var requests = batch.Select((id, index) => new
            {
                id = index.ToString(), method = "GET", url = scope + Escape(id) + "?$select=" + Fields,
                headers = new Dictionary<string,string> { ["Prefer"] = "IdType=\"ImmutableId\"" }
            }).ToArray();
            var data = await JsonRequest(HttpMethod.Post, "$batch", new { requests });
            var received = new HashSet<int>();
            foreach (var row in Rows(data,"responses"))
            {
                if (!int.TryParse(Str(row,"id"), out int i) || i < 0 || i >= batch.Length || !received.Add(i)) continue;
                int status = Number(row,"status");
                if (status == 404) missing.Add(batch[i]);
                else if (status == 200 && row["body"] is { } body && Str(body,"id") == batch[i])
                {
                    var item = ParseItem(body);
                    if (item.Folder == folder) saved.Add(item);
                    else if (item.Folder.Length != 0) missing.Add(batch[i]);
                    else partial = true;
                }
                else partial = true;
            }
            if (received.Count < batch.Length) partial = true;
        }
        Item[]? outlook = null;
        if (discover)
        {
            using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
            budget.CancelAfter(TimeSpan.FromSeconds(6));
            try { outlook = await new GraphMailbox(http,token,budget.Token).OutlookPins(folder); }
            catch (Exception e) when (!ct.IsCancellationRequested && e is GraphError or LetterException or HttpRequestException or OperationCanceledException or System.Text.Json.JsonException)
            {
                // An unsupported extended property must not hide local pins.
            }
        }
        return new PinPage(saved.ToArray(),outlook,missing.ToArray(),partial);
    }
}
