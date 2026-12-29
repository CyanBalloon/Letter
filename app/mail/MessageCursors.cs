namespace Letter;

// Graph can spell a collection differently in @odata.nextLink than in the
// initial request. Keep its full URL in the desktop process. The UI receives
// only a short in-memory handle scoped to this exact mailbox, folder and query.
internal sealed class MessageCursors
{
    private sealed record Entry(string Account, string Folder, string Query, string Url);
    private readonly Dictionary<string,Entry> links = new(StringComparer.Ordinal);
    private readonly Queue<string> order = new();
    private const int MaxLinks = 512;

    internal string Remember(string account,string folder,string query,string url)
    {
        var entry=new Entry(account,folder,query,url);
        lock(links)
        {
            // Stable handles let the caller recognize repeated pages.
            foreach(var pair in links)
                if(pair.Value==entry)return pair.Key;
            while(order.Count>=MaxLinks)links.Remove(order.Dequeue());
            string key=Guid.NewGuid().ToString("N");
            links.Add(key,entry);
            order.Enqueue(key);
            return key;
        }
    }

    internal string Resolve(string account,string folder,string query,string key)
    {
        lock(links)
        {
            if(links.TryGetValue(key,out var page) && page.Account==account && page.Folder==folder && page.Query==query)
                return page.Url;
        }
        throw new LetterException("This page link has expired. Retry to get a new one.","pageExpired");
    }

    internal void Forget(string account)
    {
        lock(links)
        {
            foreach(string key in links.Where(p=>p.Value.Account==account).Select(p=>p.Key).ToArray())
                links.Remove(key);
        }
    }
}
