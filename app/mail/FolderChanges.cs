using System.Text.Json.Nodes;

namespace Letter;

internal sealed partial class GraphMailbox
{
    // Only the engine owns these per-account sessions. Never persist a Graph
    // cursor, pass it to the UI, or use it after disconnecting an account.
    internal sealed class Session
    {
        internal readonly GraphTraffic Traffic = new();
        internal readonly SemaphoreSlim FolderLock = new(1, 1);
        internal FolderIndex? Index;
        internal bool UseWalk;
    }

    internal sealed record FolderNode(string Id, string Parent, string Name, int Unread, bool Hidden);
    internal sealed record FolderIndex(string Link, Dictionary<string, FolderNode> Nodes, Dictionary<string, string> Roles);

    public async Task<Folder[]> Folders()
    {
        await session.FolderLock.WaitAsync(ct);
        try
        {
            if (session.UseWalk) return await WalkFolders(await Special());
            if (session.Index != null)
            {
                try { return await FolderRound(session.Index); }
                catch (GraphError e) when (e.Status is 400 or 404 or 410 || e.Code == "SyncStateNotFound")
                {
                    // An expired cursor requires a new baseline for this account only.
                    session.Index = null;
                }
                catch (GraphError e) when (e.Status is 403 or 405 or 501)
                {
                    session.Index = null;
                    session.UseWalk = true;
                    return await WalkFolders(await Special());
                }
                catch (InvalidDataException) { session.Index = null; }
            }
            var special = await Special();
            var roles = special.ToDictionary(p => p.Key, p => Str(p.Value, "id"));
            try { return await FolderRound(new("", new(), roles)); }
            catch (Exception e) when (e is InvalidDataException or GraphError { Status: 400 or 403 or 404 or 405 or 501 })
            {
                // Some stores support ordinary reads but not change tracking.
                // Do not turn throttling or transient errors into a second scan.
                session.UseWalk = true;
                return await WalkFolders(special);
            }
        }
        finally { session.FolderLock.Release(); }
    }

    private static string FolderLink(string link)
    {
        if (!Uri.TryCreate(link, UriKind.Absolute, out var uri) ||
            !string.Equals(uri.GetLeftPart(UriPartial.Path).TrimEnd('/'), Base + "me/mailFolders/delta",
                StringComparison.OrdinalIgnoreCase) || uri.Query == "" || uri.Fragment != "" || uri.UserInfo != "")
            throw new InvalidDataException();
        return link;
    }

    private async Task<Folder[]> FolderRound(FolderIndex previous)
    {
        var nodes = new Dictionary<string, FolderNode>(previous.Nodes, StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        string url = previous.Link == "" ? "me/mailFolders/delta?$select=" + FolderFields + ",parentFolderId,isHidden" : previous.Link;
        while (true)
        {
            if (!seen.Add(url)) throw new InvalidDataException();
            var data = await Get(url);
            foreach (var row in Rows(data))
            {
                string id = Str(row, "id");
                if (id == "") throw new InvalidDataException();
                if (row["@removed"] != null) { nodes.Remove(id); continue; }
                nodes.TryGetValue(id, out var prior);
                var parent = (string?)row["parentFolderId"] ?? prior?.Parent;
                var name = (string?)row["displayName"] ?? prior?.Name;
                if (string.IsNullOrEmpty(parent) || name == null) throw new InvalidDataException();
                nodes[id] = new(id, parent, name, (int?)row["unreadItemCount"] ?? prior?.Unread ?? 0,
                    (bool?)row["isHidden"] ?? prior?.Hidden ?? false);
            }

            string next = Str(data, "@odata.nextLink");
            if (next != "") { url = FolderLink(next); continue; }
            var index = new FolderIndex(FolderLink(Str(data, "@odata.deltaLink")), nodes, previous.Roles);
            var folders = Flatten(index);
            // A canceled or incomplete page sequence must leave the last
            // complete tree and its matching token intact.
            ct.ThrowIfCancellationRequested();
            session.Index = index;
            return folders;
        }
    }

    private static Folder[] Flatten(FolderIndex index)
    {
        if (!index.Nodes.TryGetValue(index.Roles["inbox"], out var inbox)) throw new InvalidDataException();
        var children = index.Nodes.Values.Where(f => !f.Hidden).ToLookup(f => f.Parent);
        var folders = new List<Folder>();
        var visited = new HashSet<string>(StringComparer.Ordinal);
        void Add(FolderNode row, int depth)
        {
            if (!visited.Add(row.Id)) return;
            var role = index.Roles.FirstOrDefault(pair => pair.Value == row.Id).Key ?? "folder";
            if (OtherBuiltIns.Contains(role)) role = "system";
            folders.Add(new(row.Id, row.Name, role, row.Unread, depth));
            if (depth < 64)
                foreach (var child in children[row.Id]) Add(child, depth + 1);
        }
        foreach (string role in Roles)
        {
            if (!index.Roles.TryGetValue(role, out string? id)) continue;
            if (!index.Nodes.TryGetValue(id, out var row) || row.Hidden) throw new InvalidDataException();
            Add(row, 0);
        }
        foreach (var row in children[inbox.Parent]) Add(row, 0);
        return folders.ToArray();
    }
}
