using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;

namespace Letter;

// The installed assembly has a second, short-lived entry point for updates.
// Only a copy in the user's staging area can finish a restart. No
// service, PowerShell command, updater installation or elevation is required.
internal static class UpdateInstaller
{
    const string Entry = UpdatePackage.PayloadEntry, Assembly = "Letter.Mail.dll";
    static string Worker(Guid id) => Path.Combine(AppUpdates.Cache, "run-" + id.ToString("N"));
    static string Signal(Guid id, string step) => @"Local\Letter.Update." + id.ToString("N") + "." + step;
    static string Package(Guid id) => Path.Combine(Worker(id), UpdatePackage.Package);
    static bool Same(string a, string b) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(a))
        .Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)), StringComparison.OrdinalIgnoreCase);
    static bool Real(string path) => Directory.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0;
    static void CheckRoot(string path)
    {
        if (!Path.IsPathFullyQualified(path) || !Real(path) || Directory.GetParent(path) == null ||
            !File.Exists(Path.Combine(path, Entry)) || !File.Exists(Path.Combine(path, "mail", Assembly)) ||
            !File.Exists(Path.Combine(path, "platforms", "qwindows.dll")) || !File.Exists(Path.Combine(path, "qt.conf")) ||
            Directory.EnumerateFiles(path, "*.exe").Any(file => !Same(file, Path.Combine(path, Entry))))
            throw UpdatePackage.Reject();
    }
    static string Beside(string root, Guid id, string suffix)
    {
        var parent = Directory.GetParent(Path.GetFullPath(root))?.FullName ?? throw UpdatePackage.Reject();
        var peer = Path.GetFullPath(Path.Combine(parent, Path.GetFileName(root) + "." + suffix + "-" + id.ToString("N")));
        if (!Same(Path.GetDirectoryName(peer)!, parent) || Same(peer, root)) throw UpdatePackage.Reject();
        return peer;
    }
    internal static async Task Begin(string root, string package, UpdateRelease release, CancellationToken ct)
    {
        CheckRoot(root);
        var id = Guid.NewGuid();
        string worker = Worker(id);
        var runtime = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet", "dotnet.exe");
        if (!File.Exists(runtime) || Directory.Exists(worker) || !Same(typeof(UpdateInstaller).Assembly.Location, Path.Combine(root, "mail", Assembly))) throw UpdatePackage.Reject();
        Directory.CreateDirectory(worker);
        foreach (string filename in new[] { Assembly, "Letter.Mail.deps.json", "Letter.Mail.runtimeconfig.json" })
        {
            File.Copy(Path.Combine(root, "mail", filename), Path.Combine(worker, filename));
        }
        File.Copy(package, Package(id));
        using var current = Process.GetCurrentProcess();
        using var staged = new EventWaitHandle(false, EventResetMode.AutoReset, Signal(id, "staged"));
        using var accepted = new EventWaitHandle(false, EventResetMode.AutoReset, Signal(id, "accepted"));
        var info = new ProcessStartInfo(runtime) { WorkingDirectory = worker, UseShellExecute = false, CreateNoWindow = true };
        foreach (string value in new[]{Path.Combine(worker,Assembly),"--letter-update",id.ToString("N"),current.Id.ToString(CultureInfo.InvariantCulture),
            current.StartTime.ToUniversalTime().Ticks.ToString(CultureInfo.InvariantCulture),release.Sha256}) info.ArgumentList.Add(value);
        using var child = Process.Start(info) ?? throw UpdatePackage.Reject();
        var watch = Stopwatch.StartNew();
        while (!staged.WaitOne(0))
        {
            if (child.HasExited || watch.Elapsed > TimeSpan.FromSeconds(60))
                throw new LetterException("Could not stage this update. Letter is still running.", "update");
            await Task.Delay(100, ct);
        }
        ct.ThrowIfCancellationRequested();
        accepted.Set();
    }
    static bool MatchesAssembly(string root)
    {
        using var a = File.OpenRead(Path.Combine(root, "mail", Assembly));
        using var b = File.OpenRead(typeof(UpdateInstaller).Assembly.Location);
        return SHA256.HashData(a).SequenceEqual(SHA256.HashData(b));
    }
    static int Main(string[] args)
    {
        try
        {
            if (args.Length != 5 || args[0] != "--letter-update" || !Guid.TryParseExact(args[1], "N", out var id)
                || !int.TryParse(args[2], out int pid) || !long.TryParse(args[3], out long started)
                || !Same(Worker(id), AppContext.BaseDirectory)) return 2;
            using var staged = EventWaitHandle.OpenExisting(Signal(id, "staged"));
            using var accepted = EventWaitHandle.OpenExisting(Signal(id, "accepted"));
            using var parent = Process.GetProcessById(pid);
            string exe = parent.MainModule?.FileName ?? "";
            var root = Path.GetDirectoryName(exe)!;
            if (parent.StartTime.ToUniversalTime().Ticks != started || !Same(exe, Path.Combine(root, Entry))) return 3;
            CheckRoot(root);
            if (!MatchesAssembly(root)) return 4;
            string next = Beside(root, id, "pending");
            var offer = UpdatePackage.Validate(Package(id), AppUpdates.PublicKey, AppUpdates.Current, next);
            if (offer.Sha256 != args[4]) return 5;
            CheckRoot(next);
            File.Delete(Package(id));
            staged.Set();
            if (!accepted.WaitOne(60000) || !parent.WaitForExit(90000)) return 6;
            if (!MatchesAssembly(root)) return 7;
            bool ok = Commit(root, id, Launch, restored => RecordResult(AppUpdates.Cache, offer.Version, restored));
            if (ok)
            {
                string local = Path.Combine(AppUpdates.Cache, UpdatePackage.Package);
                if (File.Exists(local) && UpdatePackage.Validate(local, AppUpdates.PublicKey, AppUpdates.Current) == offer) File.Delete(local);
            }
            return ok ? 0 : 8;
        }
        catch { return 1; }
    }
    internal static void RecordResult(string cache, string version, bool restored)
    {
        try
        {
            Directory.CreateDirectory(cache);
            string success = Path.Combine(cache, "installed-" + Version.Parse(version).ToString(3) + ".txt");
            string rollback = Path.Combine(cache, "rollback.txt");
            File.Delete(restored ? success : rollback);
            using var file = new FileStream(restored ? rollback : success, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {/* An optional notice cannot block a launch. */}
    }
    internal static string Result(string cache, Version version)
    {
        try
        {
            string rollback = Path.Combine(cache, "rollback.txt");
            string success = Path.Combine(cache, "installed-" + version.ToString(3) + ".txt");
            if (File.Exists(rollback))
            {
                File.Delete(rollback); return "Letter could not start the update. The previous version was restored.";
            }
            if (File.Exists(success))
            {
                File.Delete(success); return "Updated Letter to " + version.ToString(3) + ".";
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return "";
    }
    static bool Launch(string root)
    {
        CheckRoot(root);
        using var child = Process.Start(new ProcessStartInfo(Path.Combine(root, Entry)) { WorkingDirectory = root, UseShellExecute = false });
        if (child == null) return false;
        try { child.WaitForInputIdle(18000); } catch (InvalidOperationException) { }
        // Never replace a directory under a still-running instance.
        return !child.WaitForExit(3600);
    }
    internal static string StagePath(string root, Guid id) => Beside(root, id, "pending");
    internal static bool Commit(string root, Guid id, Func<string, bool> launch, Action<bool>? report = null)
    {
        root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        var next = Beside(root, id, "pending"); var previous = Beside(root, id, "previous"); var failed = Beside(root, id, "failed");
        CheckRoot(root);
        CheckRoot(next);
        if (Directory.Exists(previous) || Directory.Exists(failed)) throw UpdatePackage.Reject();
        var moved = false; var placed = false;
        try
        {
            Directory.Move(root, previous); moved = true;
            Directory.Move(next, root); placed = true;
            report?.Invoke(false);
            if (launch(root)) return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) { }
        if (placed && Real(root)) Directory.Move(root, failed);
        if (moved && !Directory.Exists(root) && Real(previous)) Directory.Move(previous, root);
        CheckRoot(root);
        report?.Invoke(true);
        launch(root);
        return false;
    }
}
