using System.Diagnostics;
using System.Text;
using System.Security.Cryptography;

namespace Letter;

internal record PictureBatch(Dictionary<string, string> Images, string State);
internal interface IImageSource
{
    bool Available { get; }
    object? Connection => Available ? this : null;
    Task<PictureBatch> Retrieve(string[] urls, CancellationToken ct, Action<Dictionary<string, string>>? progress = null);
}
internal sealed class PrivateImages : IImageSource
{
    // This is the path already protected by the user's split-tunnel rule.
    // This code never extracts, repairs or updates the C# installation.
    const string Worker = @"C:\Letter\Letter.Images.exe";
    const string Expected = "E5449D54EB6498480BD8CA895EFA92FC589646CE66BD2DBADBB5A201385F3A0C";
    private static readonly UTF8Encoding Utf8 = new(false, true);
    readonly Func<ExpressVpn?> current;
    readonly Action<int, ExpressVpn>? observe;
    internal PrivateImages(Func<ExpressVpn?>? detect = null, Action<int, ExpressVpn>? observe = null)
    {
        current = detect ?? ExpressVpn.Active;
        this.observe = observe;
    }
    public object? Connection
    {
        get { try { return Available ? current() : null; } catch { return null; } }
    }
    readonly object statusLock = new();
    (long Length, DateTime Mtime, bool Match)? validated;
    public bool Available
    {
        get
        {
            try
            {
                if (current() == null) return false;
                var info = new FileInfo(Worker);
                lock (statusLock)
                {
                    if (validated is { } entry && entry.Length == info.Length && entry.Mtime == info.LastWriteTimeUtc) return entry.Match;
                    using var verified = File.OpenRead(Worker);
                    bool ok = ReleaseMatches(verified);
                    validated = (info.Length, info.LastWriteTimeUtc, ok);
                    return ok;
                }
            }
            catch { return false; }
        }
    }
    // Recheck after the worker finishes. Even a successful image batch
    // must be discarded if it straddled a change of tunnel or resolver.
    internal static PictureBatch Complete(ExpressVpn original, ExpressVpn? active, int exit,
        Dictionary<string, string> result, int requested)
    {
        if (original != active || exit == 2) return new([], "offline");
        if (exit != 0) return new([], "error");
        original.EnsureActive();
        return new(result, result.Count == requested ? "ok" : "partial");
    }
    internal static bool ReleaseMatches(Stream file) => CryptographicOperations.FixedTimeEquals(
        SHA256.HashData(file), Convert.FromHexString(Expected));
    public async Task<PictureBatch> Retrieve(string[] urls, CancellationToken ct, Action<Dictionary<string, string>>? progress = null)
    {
        if (urls.Length == 0) return new([], "none");
        if (urls.Length > 20 || urls.Any(u => !MailPictures.Allowed(u) || u.Any(char.IsControl))) return new([], "invalid");
        try
        {
            ct.ThrowIfCancellationRequested();
            if (current() is not ExpressVpn session) return new([], "offline");
            using var verified = File.OpenRead(Worker);
            if (!ReleaseMatches(verified)) return new([], "helper");
            if (current() != session) return new([], "offline");
            session.EnsureActive();
            using var life = CancellationTokenSource.CreateLinkedTokenSource(ct);
            life.CancelAfter(TimeSpan.FromSeconds(42));
            var token = life.Token;
            var info = new ProcessStartInfo(Worker, "--pictures")
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                WorkingDirectory = Path.GetDirectoryName(Worker)!,
                RedirectStandardInput = true,
                StandardInputEncoding = Utf8,
                RedirectStandardOutput = true,
                StandardOutputEncoding = Utf8
            };
            using var child = Process.Start(info) ?? throw new IOException();
            var result = new Dictionary<string, string>();
            try
            {
                observe?.Invoke(child.Id, session);
                foreach (string url in urls) await child.StandardInput.WriteLineAsync(url.AsMemory(), token);
                child.StandardInput.Close();
                var tick = Stopwatch.StartNew();
                int left = 8 * 1024 * 1024;
                while (await child.StandardOutput.ReadLineAsync(token) is { } line)
                {
                    int split = line.IndexOf(' ');
                    if (split < 1 || split > 2 || line.Length > 3000000 ||
                       !int.TryParse(line.AsSpan(0, split), out var slot) || (uint)slot >= urls.Length)
                        throw new InvalidDataException();
                    var data = line[(split + 1)..];
                    if (!Images.Accept(data, out var bytes) || bytes > left || !result.TryAdd(urls[slot], data)) throw new InvalidDataException();
                    left -= bytes;
                    if (progress != null && result.Count < urls.Length && (result.Count == 1 || tick.ElapsedMilliseconds > 350))
                    {
                        token.ThrowIfCancellationRequested();
                        if (current() != session) return new([], "offline");
                        session.EnsureActive();
                        progress(result);
                        tick.Restart();
                    }
                }
                await child.WaitForExitAsync(token);
                token.ThrowIfCancellationRequested();
                return Complete(session, current(), child.ExitCode, result, urls.Length);
            }
            finally
            {
                try { if (!child.HasExited) child.Kill(); }
                catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception) { return new([], Available ? "error" : "offline"); }
    }
}
internal static class Images
{
    // Retries share a single document budget with pictures already on screen.
    internal static Dictionary<string, string> Combine(Dictionary<string, string> cached, Dictionary<string, string> incoming)
    {
        if (cached.Count == 0) return new(incoming);
        var result = new Dictionary<string, string>(cached);
        int left = 8 * 1024 * 1024;
        foreach (var data in cached.Values)
        {
            if (Accept(data, out var size)) left -= size;
        }
        foreach (var (url, data) in incoming)
        {
            if (Accept(data, out var size) && size <= left && result.TryAdd(url, data)) left -= size;
        }
        return result;
    }

    internal static bool Accept(string source, out int bytes)
    {
        bytes = 0;
        if (source.Length > 9000000 || !source.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase)) return false;
        int split = source.IndexOf(',');
        if (split is < 21 or > 22) return false;
        string type = source[11..split].ToLowerInvariant();
        if (type is not ("png;base64" or "jpeg;base64" or "gif;base64" or "webp;base64")) return false;
        var span = source.AsSpan(split + 1);
        if (span.Length < 12 || span.Length % 4 != 0 || span.ContainsAnyExcept("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/=".AsSpan())) return false;
        bytes = span.Length / 4 * 3 - (span[^1] == '=' ? 1 : 0) - (span[^2] == '=' ? 1 : 0);
        return bytes > 0 && bytes <= 6 * 1024 * 1024;
    }
}
internal sealed class PictureMemory
{
    // A remote address may identify a particular delivery. Reuse happens only
    // inside the same account, message and tunnel, and nothing touches disk.
    sealed record Entry(string Account, string Message, object Connection, long Created, Dictionary<string, string> Values, int Bytes);
    readonly List<Entry> recent = new();
    internal void Clear(string? account = null)
    {
        lock (recent) recent.RemoveAll(e => account == null || e.Account == account);
    }
    internal Dictionary<string, string> Get(string owner, string id, string[] urls, object? connection)
    {
        lock (recent)
        {
            long now = Environment.TickCount64;
            recent.RemoveAll(e => connection == null || !e.Connection.Equals(connection) || now - e.Created > 900000);
            var hit = recent.FirstOrDefault(e => e.Account == owner && e.Message == id);
            return hit == null ? new() : hit.Values.Where(k => urls.Contains(k.Key)).ToDictionary();
        }
    }
    internal void Put(string account, string id, object? connection, Dictionary<string, string> values)
    {
        if (connection == null || values.Count == 0) return;
        lock (recent)
        {
            recent.RemoveAll(e => e.Account == account && e.Message == id);
            recent.Insert(0, new Entry(account, id, connection, Environment.TickCount64, new(values), values.Values.Sum(v => v.Length * 2)));
            int bytes = 0;
            for (int i = 0; i < recent.Count; i++)
            {
                bytes += recent[i].Bytes;
                if (i >= 24 || bytes > 32 * 1024 * 1024) { recent.RemoveRange(i, recent.Count - i); break; }
            }
        }
    }
}
