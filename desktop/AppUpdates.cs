using System.Net;
using System.Reflection;

namespace Letter;

internal record UpdateStatus(string? Available, string? Notes, bool Ready, string? Problem = null);

internal sealed class AppUpdates
{
    internal static readonly Version Current = Version.Parse(typeof(AppUpdates).Assembly.GetName().Version!.ToString(3));
    private const string Releases = "https://github.com/CyanBalloon/Letter/releases/";
    private const string Package = "Letter.update";
    private static readonly HttpClient PublicClient = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false, UseCookies = false, PooledConnectionLifetime = TimeSpan.FromMinutes(5)
    }) { Timeout = Timeout.InfiniteTimeSpan };

    private readonly string path, key;
    private readonly Version installed;
    private readonly HttpClient client;
    private readonly SemaphoreSlim gate = new(1, 1);
    private Release? remote;

    internal AppUpdates() : this(PublicClient, AppContext.BaseDirectory, Current, typeof(AppUpdates).Assembly
        .GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == "LetterUpdateKey")?.Value ?? "") { }

    internal AppUpdates(HttpClient http, string directory, Version version, string publicKey)
    {
        client = http;
        path = Path.Combine(directory, Package);
        installed = version;
        key = publicKey;
    }

    // A launch check fetches only a signed announcement. Remember it across
    // local polls so a slower or older local build cannot hide a newer release.
    internal async Task<UpdateStatus> Check(bool online, CancellationToken ct)
    {
        if (!gate.Wait(0)) throw new LetterException("An update check is already in progress.", "update");
        try
        {
            string? problem = null;
            Release? local = null;
            try { local = new UpdatePackage(path, key).Inspect(installed); }
            catch (LetterException error) { problem = error.Message; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                problem = "Letter couldn’t read its local update. Check the app folder.";
            }
            if (online)
            {
                try
                {
                    using var buffer = new MemoryStream();
                    await Fetch("latest/download/Letter.latest.json", buffer, 8192, 12, ct);
                    var release = UpdatePackage.ReadAnnouncement(buffer.ToArray(), key);
                    remote = Version.Parse(release.Version) > installed ? release : null;
                }
                catch (LetterException error) { problem = error.Message; }
                catch (Exception e) when (e is HttpRequestException or IOException or OperationCanceledException)
                {
                    problem = "Couldn’t check for updates. Check your connection and try again.";
                }
            }
            if (local != null && (remote == null || Version.Parse(local.Version) >= Version.Parse(remote.Version)))
                return new(local.Version, local.Notes, true, problem);
            return new(remote?.Version, remote?.Notes, false, problem);
        }
        finally { gate.Release(); }
    }

    internal async Task<UpdateStatus> Download(string expected, CancellationToken ct)
    {
        if (!gate.Wait(0)) throw new LetterException("Wait for the update check to finish.", "update");
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            // The requested version must match a verified announcement. The
            // WebView cannot supply an arbitrary download URL or file path.
            if (remote == null || expected != remote.Version)
                throw new LetterException("The available version changed. Check for updates again.", "update");
            await using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true))
                await Fetch($"download/v{remote.Version}/{Package}", file, UpdatePackage.MaxPackage, 180, ct);
            var release = await Task.Run(() => new UpdatePackage(temp, key)
                .Inspect(installed, expected: expected, verifyFiles: true), ct);
            if (release == null || release != remote) throw new LetterException(UpdatePackage.Invalid, "update");
            // A local build can arrive during the download.
            Release? newer = null;
            try { newer = new UpdatePackage(path, key).Inspect(Version.Parse(expected)); }
            catch (LetterException) { /* replace an invalid package */ }
            if (newer != null) return new(newer.Version, newer.Notes, true);
            File.Move(temp, path, true);
            return new(release.Version, release.Notes, true);
        }
        catch (Exception e) when (e is HttpRequestException or HttpIOException or OperationCanceledException)
        {
            throw new LetterException("The download was interrupted. Try downloading again.", "update");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new LetterException("Couldn’t save the update. Check available space and access to the Letter folder.", "update");
        }
        finally
        {
            gate.Release();
            try { File.Delete(temp); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    internal async Task Prepare(string expected)
    {
        if (!gate.Wait(0)) throw new LetterException("Wait for the update check to finish.", "update");
        try { await Task.Run(() => UpdateInstaller.Begin(new UpdatePackage(path, key), installed, expected)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            throw new LetterException("Couldn’t prepare the update. Check the app folder and available space, then try again.", "update");
        }
        finally { gate.Release(); }
    }

    // This client is independent of Graph and MSAL. It sends no mailbox
    // identifiers, credentials or cookies, and only follows GitHub HTTPS links.
    private async Task Fetch(string relative, Stream output, int limit, int seconds, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(seconds));
        var token = timeout.Token;
        var url = new Uri(Releases + relative);
        for (int i = 0; i < 5; i++)
        {
            if (url.Scheme != Uri.UriSchemeHttps || !url.IsDefaultPort || url.UserInfo.Length != 0 ||
                url.IdnHost is not ("github.com" or "release-assets.githubusercontent.com" or "objects.githubusercontent.com"))
                throw new HttpRequestException();
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.UserAgent.ParseAdd("Letter-Windows");
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
            if (response.StatusCode is HttpStatusCode.MovedPermanently or HttpStatusCode.Redirect or HttpStatusCode.SeeOther
                or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect)
            {
                if (response.Headers.Location is not { } location || !Uri.TryCreate(url, location, out var next))
                    throw new HttpRequestException();
                url = next;
                continue;
            }
            if (response.StatusCode != HttpStatusCode.OK) throw new HttpRequestException();
            var length = response.Content.Headers.ContentLength;
            if (length > limit) throw new LetterException(UpdatePackage.Invalid, "update");
            await using var input = await response.Content.ReadAsStreamAsync(token);
            var buffer = new byte[Math.Min(limit, 81920)];
            int count;
            while ((count = await input.ReadAsync(buffer, token)) > 0)
            {
                if (output.Position + count > limit) throw new LetterException(UpdatePackage.Invalid, "update");
                await output.WriteAsync(buffer.AsMemory(0, count), token);
            }
            if (output.Position == 0 || (length.HasValue && output.Position != length)) throw new HttpRequestException();
            return;
        }
        throw new HttpRequestException();
    }
}
