using System.Diagnostics;
using System.Reflection;
using System.Text.Json;

namespace Letter;

internal sealed class AppUpdates
{
    internal static readonly Version Current = Version.Parse(typeof(AppUpdates).Assembly.GetName().Version!.ToString(3));
    private const string Repo = "github.com/CyanBalloon/Letter";
    private const string Package = "Letter.update";
    private readonly string path = Path.Combine(AppContext.BaseDirectory, Package);
    private static readonly string Key = typeof(AppUpdates).Assembly
        .GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == "LetterUpdateKey")?.Value ?? "";
    private static readonly string Gh = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
        "GitHub CLI", "gh.exe");
    private readonly SemaphoreSlim gate = new(1, 1);

    // Background checks only read the local signed manifest. A manual check
    // can fetch a private release using gh's own account, never a mail token.
    internal async Task<object> Check(bool online, CancellationToken ct)
    {
        if (!gate.Wait(0)) throw new LetterException("An update check is already in progress.", "update");
        try
        {
            Release? local = null;
            string? problem = null;
            try { local = new UpdatePackage(path, Key).Inspect(Current); }
            catch (LetterException ex) when (online) { problem = ex.Message; }
            if (online)
            {
                try
                {
                    var downloaded = await Download(local, ct);
                    if (downloaded != null) { local = downloaded; problem = null; }
                }
                catch (LetterException error) { problem = error.Message; }
                catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or JsonException or OperationCanceledException)
                {
                    problem = "Couldn’t check GitHub. Check your connection and try again.";
                }
            }
            return new { available = local?.Version, notes = local?.Notes, problem };
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new LetterException("Letter couldn’t access its update file. Check the app folder and try again.", "update");
        }
        finally { gate.Release(); }
    }

    internal async Task Prepare(string expected)
    {
        if (!gate.Wait(0)) throw new LetterException("Wait for the update check to finish.", "update");
        try { await Task.Run(() => UpdateInstaller.Begin(new UpdatePackage(path, Key), Current, expected)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            throw new LetterException("Couldn’t prepare the update. Check the app folder and available space, then try again.", "update");
        }
        finally { gate.Release(); }
    }

    private async Task<Release?> Download(Release? local, CancellationToken ct)
    {
        if (!File.Exists(Gh)) throw new LetterException("GitHub CLI is needed to check private releases. Local updates still work.", "update");
        var minimum = local == null ? Current : Version.Parse(local.Version);
        var json = await Github(ct, 20, "view", "--json", "tagName,assets");
        var info = JsonSerializer.Deserialize<Remote>(json, Wire.Json);
        if (info?.TagName is not { Length: > 1 } tag || tag[0] != 'v' ||
            !Version.TryParse(tag[1..], out var version) || version.Revision != -1 || version.Build == -1 ||
            tag != "v" + version || info.Assets == null)
            throw new LetterException("The latest GitHub release has an unexpected format.", "update");
        if (version <= Current || version < minimum) return null;
        if (!info.Assets.Any(a => a.Name == Package && a.Size is > 0 and <= UpdatePackage.MaxPackage))
            throw new LetterException("This release doesn’t include a Windows update yet. Try again later.", "update");
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await Github(ct, 180, "download", tag, "--pattern", Package, "--output", temp);
            var release = new UpdatePackage(temp, Key).Inspect(Current, expected: version.ToString())
                ?? throw new LetterException(UpdatePackage.Invalid, "update");
            // Don't overwrite a newer local build published during the download.
            try
            {
                var newer = new UpdatePackage(path, Key).Inspect(version);
                if (newer != null) return newer;
            }
            catch (LetterException) { /* replace the invalid package */ }
            File.Move(temp, path, true);
            return release;
        }
        finally { File.Delete(temp); }
    }

    private record Remote(string TagName, Asset[] Assets);
    private record Asset(string Name, long Size);

    private static async Task<string> Github(CancellationToken ct, int seconds, params string[] args)
    {
        var start = new ProcessStartInfo(Gh) { UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true };
        start.Environment["GH_PROMPT_DISABLED"] = "1";
        start.Environment["GH_NO_UPDATE_NOTIFIER"] = "1";
        start.ArgumentList.Add("release");
        foreach (var arg in args) start.ArgumentList.Add(arg);
        start.ArgumentList.Add("--repo");
        start.ArgumentList.Add(Repo);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(seconds));
        using var process = Process.Start(start) ?? throw new LetterException("Couldn’t start GitHub CLI.", "update");
        var output = process.StandardOutput.ReadToEndAsync();
        var errors = process.StandardError.ReadToEndAsync();
        try { await process.WaitForExitAsync(timeout.Token); }
        catch (OperationCanceledException)
        {
            if (!process.HasExited) process.Kill();
            await process.WaitForExitAsync();
            throw;
        }
        await errors;
        if (process.ExitCode != 0)
            throw new LetterException("Couldn’t reach the private Letter releases. Check your connection and GitHub CLI sign-in.", "update");
        return await output;
    }
}
