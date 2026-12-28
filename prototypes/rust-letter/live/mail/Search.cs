using System.Globalization;
using System.Text.Json;

namespace Letter;

internal sealed record SearchOptions(
    string Scope = "folder", string Sender = "", string Subject = "",
    string Since = "", string Until = "", bool HasFiles = false);

// The open folder remains the navigation context. A hit's actual parent is
// never replaced by the context, even for an account-wide search.
internal sealed record MailQuery(string Text, string Scope, string Sender, string Subject,
    DateOnly? Since, DateOnly? Until, bool HasFiles)
{
    internal bool Active => Text != "" || Sender != "" || Subject != "" || Since != null || Until != null || HasFiles;
    internal bool Wide => Active && Scope is "account" or "all";
    internal string Identity => JsonSerializer.Serialize(this, Wire.Json);

    internal static MailQuery From(Request r)
    {
        var o = r.Criteria ?? new();
        if (o.Scope is not ("folder" or "account" or "all")) throw new LetterException("Choose where to search.");
        static string Field(string raw, int max)
        {
            string value = raw.Trim();
            if (value.Length > max) throw new LetterException("Use shorter search terms.");
            if (value.Any(char.IsControl)) throw new LetterException("Use a single line for each search field.");
            return value;
        }
        static DateOnly? Day(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            if (DateOnly.TryParseExact(text.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var value)
                && value.Year is >= 1900 and < 9999) return value;
            throw new LetterException("Enter a valid date in YYYY-MM-DD format.", "criteria");
        }
        var query = new MailQuery(Field(r.Query, 240), o.Scope, Field(o.Sender, 180), Field(o.Subject, 180),
            Day(o.Since), Day(o.Until), o.HasFiles);
        if (query.Since > query.Until) throw new LetterException("The end date must be on or after the start date.", "criteria");
        return query;
    }

    internal bool Accept(Item m)
    {
        if (HasFiles && !m.HasFiles) return false;
        if (Since == null && Until == null) return true;
        if (!DateTimeOffset.TryParse(m.Date, CultureInfo.InvariantCulture, DateTimeStyles.None, out var received)) return false;
        var day = DateOnly.FromDateTime(received.LocalDateTime);
        return !(day < Since || day > Until);
    }

    internal bool MatchSample(LetterBody body)
    {
        var m = body.Item;
        static bool Includes(string value, string part) => value.Contains(part, StringComparison.OrdinalIgnoreCase);
        return Accept(m) && Includes(m.Subject, Subject)
            && (Includes(m.From.Name, Sender) || Includes(m.From.Address, Sender))
            && (Text == "" || Includes(body.Text, Text) || Includes(m.Subject, Text) || Includes(m.From.Name, Text)
                || Includes(m.From.Address, Text) || m.To.Any(c => Includes(c.Address, Text)));
    }

    // Use a regular filtered message listing for date/attachment-only requests.
    // This avoids the service's 1,000-result limit on text search.
    internal string Parameters()
    {
        var terms = new List<string>();
        static string Date(DateOnly d) => d.ToString("MM/dd/yyyy", CultureInfo.InvariantCulture);
        static string Midnight(DateOnly d) => d.ToDateTime(TimeOnly.MinValue, DateTimeKind.Local)
            .ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
        if (Text == "" && Sender == "" && Subject == "")
        {
            if (Since is DateOnly start) terms.Add("receivedDateTime ge " + Midnight(start));
            if (Until is DateOnly end) terms.Add("receivedDateTime lt " + Midnight(end.AddDays(1)));
            if (HasFiles) terms.Add("hasAttachments eq true");
            // When combining $orderby and $filter Graph requires the sorted
            // field to appear first in the filter.
            string order = HasFiles && Since == null && Until == null ? "" : "&$orderby=receivedDateTime%20desc";
            return order + (terms.Count == 0 ? "" : "&$filter=" + Uri.EscapeDataString(string.Join(" and ", terms)));
        }

        // Keep each structured value within its own field. The surrounding
        // quotes are part of the Graph $search syntax.
        static string FieldValue(string value) => "\\\"" + value.Replace("\\", " ").Replace('"', ' ') + "\\\"";
        if (Text != "") terms.Add("(" + Text.Replace('"', ' ').Replace('\\', ' ') + ")");
        if (Sender != "") terms.Add("from:" + FieldValue(Sender));
        if (Subject != "") terms.Add("subject:" + FieldValue(Subject));
        if (Since is DateOnly first) terms.Add("received>=" + Date(first.AddDays(-1)));
        if (Until is DateOnly last) terms.Add("received<" + Date(last.AddDays(2)));
        if (HasFiles) terms.Add("hasAttachments:true");
        // Search dates are interpreted in the service's time zone. Include
        // the boundary days there, and apply the user's exact local dates in Accept.
        return "&$search=" + Uri.EscapeDataString("\"" + string.Join(" AND ", terms) + "\"");
    }
}

internal sealed partial class GraphMailbox
{
    async Task<Page> IMailbox.Search(string folder, MailQuery query, string? next)
    {
        if (!query.Active) return await Messages(folder, "", next);
        string path = query.Wide ? "me/messages" : $"me/mailFolders/{Escape(folder)}/messages";
        string url = string.IsNullOrEmpty(next)
            ? path + "?$top=50&$select=" + Fields + query.Parameters()
            : cursors.Resolve(account, folder, query.Identity, next);
        System.Text.Json.Nodes.JsonNode data;
        try { data = await Get(url); }
        catch (GraphError e) when (!string.IsNullOrEmpty(next) && e.Status is 400 or 410)
        {
            throw new LetterException("Outlook rejected this page link. Retry to get a new one.", "pageExpired");
        }
        catch (GraphError e) when (e.Status == 400)
        {
            throw new LetterException("Outlook could not run this search. Check the search terms and filters.", "criteria");
        }
        var items = Rows(data).Select(ParseItem)
            .Where(item => item.Id != "" && item.Folder != "" && (query.Wide || item.Folder == folder) && query.Accept(item))
            .ToArray();
        string continuation = Str(data, "@odata.nextLink");
        return new Page(items, continuation == "" ? null : cursors.Remember(account, folder, query.Identity, continuation));
    }
}
