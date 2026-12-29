using System.IO.Compression;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Letter;

// Preserve the signed update format used by existing installations.
// Letter.exe from the classic client is never valid in this package.
internal sealed record HybridRelease(string Product, string Version, string Notes, string Sha256);
internal sealed record UpdateInfo(string Text, string Version = "", bool Ready = false, bool Restart = false);

internal static class HybridPackage
{
    // Old installers require this exact executable name inside the signed archive.
    internal const string PayloadEntry = "Letter-Hybrid.exe";
    internal const string Product = "Letter-Hybrid.Windows.x64.v1";
    internal const string Package = "Letter-Hybrid.update";
    internal const string Announcement = "Letter-Hybrid.latest.json";
    internal const int Max = 160 * 1024 * 1024;
    internal const string Invalid = "This package could not be verified for Letter. Check for a fresh release.";
    internal static LetterException Reject() => new(Invalid, "update");
    static readonly string[] Essential = [
        PayloadEntry,"Qt6Core.dll","Qt6Gui.dll","nethost.dll","qt.conf",
        "platforms/qwindows.dll","mail/Letter.Hybrid.Mail.dll","mail/Letter.Hybrid.Mail.runtimeconfig.json",
        "mail/Letter.Hybrid.Mail.deps.json","assets/fonts/inter-400.ttf"
    ];
    sealed record Notice(byte[] Data, byte[] Signature);
    public static HybridRelease Verify(byte[] notice, string key)
    {
        try
        {
            if (notice.Length > 16384 || key.Length == 0) throw Reject();
            var signed = JsonSerializer.Deserialize<Notice>(notice, Wire.Json);
            if (signed?.Data is not { Length: > 0 and <= 8192 } || signed.Signature is not { Length: 64 }) throw Reject();
            using var publicKey = CngKey.Import(Convert.FromBase64String(key), CngKeyBlobFormat.EccPublicBlob);
            using var verifier = new ECDsaCng(publicKey);
            if (!verifier.VerifyData(signed.Data, signed.Signature, HashAlgorithmName.SHA256)) throw Reject();
            var release = JsonSerializer.Deserialize<HybridRelease>(signed.Data, Wire.Json);
            if (release == null || release.Product != Product || release.Notes is not { Length: <= 4000 } ||
                !Version.TryParse(release.Version, out var v) || v.Build < 0 || v.Revision != -1 || v.ToString(3) != release.Version ||
                release.Sha256 is not { Length: 64 } || !release.Sha256.All(char.IsAsciiHexDigit)) throw Reject();
            return release;
        }
        catch (Exception e) when (e is JsonException or CryptographicException or FormatException or ArgumentException) { throw Reject(); }
    }
    static byte[] Part(ZipArchive outer, string part, int max)
    {
        var entry = outer.GetEntry(part);
        if (entry == null || entry.Length <= 0 || entry.Length > max) throw Reject();
        using var stream = entry.Open();
        var content = new byte[(int)entry.Length]; stream.ReadExactly(content);
        if (stream.ReadByte() != -1) throw Reject();
        return content;
    }
    static void Paths(ZipArchive payload, string? destination)
    {
        if (payload.Entries.Count is < 1 or > 1200) throw Reject();
        var unique = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long budget = 320L * 1024 * 1024;
        foreach (var entry in payload.Entries)
        {
            string name = entry.FullName;
            string[] components = name.Split('/');
            if (name.Length > 210 || !unique.Add(name) || components.Length > 7 || entry.Length > Max || (budget -= entry.Length) < 0 ||
               components.Any(p => p.Length == 0 || p.EndsWith('.') || p.EndsWith(' ') || p.StartsWith(' ') || p.StartsWith('.') ||
               p.Any(c => !char.IsAsciiLetterOrDigit(c) && !" _().-+".Contains(c)) ||
               Regex.IsMatch(p, @"^(?:con|nul|prn|aux|com[0-9]|lpt[0-9])(?:\.|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)) ||
               name.Equals("Letter.exe", StringComparison.OrdinalIgnoreCase) || name.EndsWith("Hybrid.Tests.dll", StringComparison.OrdinalIgnoreCase) ||
               name.EndsWith(".update", StringComparison.OrdinalIgnoreCase)) throw Reject();
            if (destination == null) continue;
            string file = Path.GetFullPath(Path.Combine(destination, name));
            if (!file.StartsWith(Path.TrimEndingDirectorySeparator(destination) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) throw Reject();
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            using var target = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            using var source = entry.Open();
            var buffer = new byte[81920]; int n;
            while ((n = source.Read(buffer)) > 0)
            {
                if (target.Position + n > entry.Length) throw Reject();
                target.Write(buffer, 0, n);
            }
            if (target.Length != entry.Length) throw Reject();
        }
        if (Essential.Any(path => !unique.Contains(path))) throw Reject();
    }
    public static HybridRelease Validate(string path, string key, Version installed, string? destination = null, HybridRelease? expected = null)
    {
        try
        {
            using var file = File.OpenRead(path);
            if (file.Length is < 1 or > Max) throw Reject();
            using var outer = new ZipArchive(file, ZipArchiveMode.Read);
            if (outer.Entries.Count != 2) throw Reject();
            var release = Verify(Part(outer, Announcement, 16384), key);
            if (Version.Parse(release.Version) <= installed || expected != null && expected != release) throw Reject();
            byte[] binary = Part(outer, "payload.zip", Max);
            if (!Convert.ToHexString(SHA256.HashData(binary)).Equals(release.Sha256, StringComparison.OrdinalIgnoreCase)) throw Reject();
            using var zip = new ZipArchive(new MemoryStream(binary, false), ZipArchiveMode.Read);
            Paths(zip, null);
            if (destination != null)
            {
                if (!Path.IsPathFullyQualified(destination) || Directory.Exists(destination) || File.Exists(destination)) throw Reject();
                Directory.CreateDirectory(destination);
                Paths(zip, destination);
            }
            return release;
        }
        catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException or NotSupportedException or ArgumentException) { throw Reject(); }
    }
}

internal sealed class HybridUpdates(HttpClient client, string directory, string cache, Version installed, string key)
{
    // The repository's "latest" release belongs to classic Letter. Only the
    // signed notice on refs/heads/master can select a network update here.
    static readonly Uri Feed = new("https://raw.githubusercontent.com/CyanBalloon/Letter/refs/heads/master/updates/" + HybridPackage.Announcement);
    const string Packages = "https://github.com/CyanBalloon/Letter/releases/download/hybrid-v";
    readonly SemaphoreSlim gate = new(1, 1);
    static readonly HttpClient PublicClient = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        PooledConnectionLifetime = TimeSpan.FromMinutes(5)
    })
    { Timeout = Timeout.InfiniteTimeSpan };
    internal static string PublicKey => typeof(HybridUpdates).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
        .FirstOrDefault(a => a.Key == "LetterHybridUpdateKey")?.Value ?? "";
    internal static Version Current => Version.Parse(typeof(HybridUpdates).Assembly.GetName().Version!.ToString(3));
    internal static string Cache => Path.Combine(Local.Hybrid.Root, "Updates");
    internal static HybridUpdates ForInstalledApp() => new(PublicClient, Path.GetDirectoryName(Environment.ProcessPath!)!, Cache, Current, PublicKey);
    HybridRelease? remote, ready;
    string? path;
    string Download => Path.Combine(cache, HybridPackage.Package);
    UpdateInfo Status(bool online, string? problem)
    {
        var offer = remote != null && (ready == null || Version.Parse(remote.Version) > Version.Parse(ready.Version)) ? remote : ready;
        if (offer == null) return new(problem ?? (online ? "Letter is up to date." : "No update is ready to install."));
        var chosen = offer == ready;
        string label = chosen ? "Verified and ready to install. Restart when convenient." : "A signed update is available.";
        return new(string.Join("\n\n", new[] { problem, label, offer.Notes }.Where(x => !string.IsNullOrWhiteSpace(x))), offer.Version, chosen);
    }
    async Task<UpdateInfo> Check(bool online, CancellationToken ct)
    {
        ready = null; path = null;
        string? issue = null;
        foreach (var source in new[] { Path.Combine(directory, HybridPackage.Package), Download })
        {
            if (!File.Exists(source)) continue;
            try
            {
                var release = HybridPackage.Validate(source, key, installed);
                if (ready == null || Version.Parse(release.Version) > Version.Parse(ready.Version)) { ready = release; path = source; }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or LetterException) { issue = HybridPackage.Invalid; }
        }
        if (online)
        {
            remote = null;
            try
            {
                using var buffer = new MemoryStream();
                if (await Fetch(Feed, buffer, 16384, 14, ct))
                {
                    var release = HybridPackage.Verify(buffer.ToArray(), key);
                    remote = Version.Parse(release.Version) > installed ? release : null;
                }
                else issue ??= "The master branch has no published update notice. Try again later.";
            }
            catch (LetterException) { issue = "The update notice on the master branch could not be verified."; }
            catch (Exception e) when (e is IOException or OperationCanceledException or HttpRequestException)
            {
                issue = "Could not reach the Letter release feed. Check your connection and try again.";
            }
        }
        return Status(online, issue);
    }
    async Task<UpdateInfo> Stage(string requested, CancellationToken ct)
    {
        var offer = remote;
        if (offer == null || offer.Version != requested) throw new LetterException("Check for a newer version of Letter first.", "update");
        Directory.CreateDirectory(cache);
        var temp = Path.Combine(cache, Guid.NewGuid().ToString("N") + ".partial");
        try
        {
            await using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true))
            {
                var package = new Uri($"{Packages}{offer.Version}/{HybridPackage.Package}");
                if (!await Fetch(package, stream, HybridPackage.Max, 180, ct))
                    throw new LetterException("The update package has not been published yet.", "update");
            }
            HybridPackage.Validate(temp, key, installed, null, offer);
            ct.ThrowIfCancellationRequested();
            File.Move(temp, Download, true);
            return await Check(false, ct);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
    internal async Task<UpdateInfo> Execute(string command, string version, CancellationToken ct)
    {
        if (!await gate.WaitAsync(0, ct)) throw new LetterException("An update check is already in progress.", "update");
        try
        {
            if (string.IsNullOrEmpty(key)) return new("This build does not have a release verification key.");
            if (command == "checkUpdate") return await Check(true, ct);
            if (command == "localUpdate") return await Check(false, ct);
            if (command == "stageUpdate") return await Stage(version, ct);
            if (command != "installUpdate" || ready == null || path == null || ready.Version != version) throw new LetterException("Verify the update again before installing.", "update");
            HybridPackage.Validate(path, key, installed, null, ready);
            await HybridInstaller.Begin(directory, path, ready, ct);
            return new("Restarting Letter…", Restart: true);
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or IOException)
        {
            throw new LetterException("The update could not finish. Check connectivity and write access, then retry.", "update");
        }
        finally { gate.Release(); }
    }
    private async Task<bool> Fetch(Uri url, Stream output, int limit, int seconds, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(seconds));
        var token = timeout.Token;
        bool notice = url == Feed;
        for (int i = 0; i < 5; i++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.UserAgent.ParseAdd("Letter-Hybrid-Windows");
            if (notice) request.Headers.CacheControl = new() { NoCache = true };
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
            if (response.StatusCode is HttpStatusCode.MovedPermanently or HttpStatusCode.Redirect or HttpStatusCode.SeeOther
                or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect)
            {
                // The feed has one exact location. GitHub redirects large
                // release assets to its download hosts, never to another feed.
                if (notice || response.Headers.Location is not { } location || !Uri.TryCreate(url, location, out var next) ||
                    next.Scheme != Uri.UriSchemeHttps || !next.IsDefaultPort || next.UserInfo.Length != 0 ||
                    next.IdnHost is not ("release-assets.githubusercontent.com" or "objects.githubusercontent.com"))
                    throw new HttpRequestException();
                url = next;
                continue;
            }
            if (response.StatusCode == HttpStatusCode.NotFound) return false;
            if (response.StatusCode != HttpStatusCode.OK) throw new HttpRequestException();
            var length = response.Content.Headers.ContentLength;
            if (length > limit) throw HybridPackage.Reject();
            await using var input = await response.Content.ReadAsStreamAsync(token);
            var buffer = new byte[Math.Min(limit, 81920)];
            int count;
            while ((count = await input.ReadAsync(buffer, token)) > 0)
            {
                if (output.Position + count > limit) throw HybridPackage.Reject();
                await output.WriteAsync(buffer.AsMemory(0, count), token);
            }
            if (output.Position == 0 || (length.HasValue && output.Position != length)) throw new HttpRequestException();
            return true;
        }
        throw new HttpRequestException();
    }
}
