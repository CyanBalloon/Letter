namespace Letter;

internal sealed partial class MailEngine
{
    // Never reconstruct a Graph nextLink. The handle is scoped to its account,
    // folder and query by MessageCursors. Refresh replays the loaded depth.
    async Task LoadPages(Request r, CancellationToken ct, Action<string, object> ok)
    {
        var search = MailQuery.From(r);
        var box = await Box(r.Account, ct);
        bool more = r.Op == "more", rebuild = false;
        int depth = Math.Max(1, r.Depth);
        var items = new List<Item>();
        var unique = new HashSet<string>(StringComparer.Ordinal);
        var existing = (r.Ids ?? []).ToHashSet(StringComparer.Ordinal);
        bool Matches(Item item) => r.Filter switch
        {
            "Unread" => !item.Read,
            "Flagged" => item.Flagged,
            "Files" => item.HasFiles,
            _ => true
        };
        int visited = 0; string next = r.Next;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        if (next != "") seen.Add(next);
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            Page page;
            try { page = await box.Search(r.Folder, search, next); }
            catch (LetterException e) when (more && existing.Count > 0 && e.Code == "pageExpired" && !rebuild)
            {
                rebuild = true; next = ""; visited = 0; unique.Clear(); items.Clear(); seen.Clear(); continue;
            }
            visited++; next = page.Next ?? "";
            if (next != "" && !seen.Add(next)) throw new LetterException("Outlook repeated a page. Retry to refresh the list.", "repeatedPage");
            foreach (var item in page.Items) if (unique.Add(item.Id)) items.Add(item);
            if (next == "") break;
            int wanted = more ? (rebuild ? depth + 1 : 1) : depth;
            if (visited < wanted) continue;
            if (!more && visited == wanted && r.Anchor != "" && !r.AnchorPinned && !unique.Contains(r.Anchor)) continue;
            if ((!more && (!search.Active || items.Any(Matches))) ||
                items.Any(i => !existing.Contains(i.Id) && Matches(i)) || visited >= wanted + 9) break;
        }
        string? relocated = null;
        if (!search.Active && (!more || rebuild) && r.Anchor != "" && !unique.Contains(r.Anchor))
        {
            // A displaced last row may still be in the folder. Check its
            // summary without touching the body or any of its pictures.
            var kept = await box.FindItem(r.Anchor);
            if (kept?.Folder == r.Folder) items.Add(kept);
            else relocated = kept?.Folder ?? "";
        }
        ok(r.Op, new
        {
            items = items.Select(m => Preview(m, !search.Wide ? r.Key :
                m.Folder == r.SentFolder ? "sentitems" : m.Folder == r.DraftFolder ? "drafts" : "")).ToArray(),
            next,
            r.Anchor,
            relocated,
            depth = more && !rebuild ? depth + visited : visited,
            rebuilt = rebuild
        });
    }
}
