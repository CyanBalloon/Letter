using System.Diagnostics;
using System.Security.Cryptography;

namespace Letter;

// The verified *new* copy does the handoff from its own directory. Neither
// process renames its running bundle, which .NET may reopen for lazy loads.
internal static class UpdateInstaller
{
    private static string Event(string id, string phase) => @"Local\Letter.Update." + id + "." + phase;
    private static string Staging(string root, string id) => Path.Combine(root, ".letter-" + id);
    private static string Installed(string root) => Path.Combine(root, "Letter.exe");

    internal static void Begin(UpdatePackage package, Version current, string expected)
    {
        var root = AppContext.BaseDirectory;
        if (!string.Equals(Environment.ProcessPath, Installed(root), StringComparison.OrdinalIgnoreCase))
            throw new LetterException("Open the installed Letter.exe to apply updates.", "update");
        var id = Guid.NewGuid().ToString("N");
        var dir = Staging(root, id);
        Directory.CreateDirectory(dir);
        bool started = false;
        try
        {
            var release = package.Inspect(current, dir, expected)
                ?? throw new LetterException("This update is no longer available. Check again.", "update");
            using var ready = new EventWaitHandle(false, EventResetMode.ManualReset, Event(id, "ready"));
            using var commit = new EventWaitHandle(false, EventResetMode.ManualReset, Event(id, "commit"));
            // Pin the exact bytes until the worker has taken its own read lock.
            using var image = File.OpenRead(Installed(dir));
            if (Convert.ToHexString(SHA256.HashData(image)) != release.Executable)
                throw new LetterException(UpdatePackage.Invalid, "update");
            using var worker = Start(Installed(dir), "--apply-update", Environment.ProcessId.ToString(), id);
            if (!AwaitSignal(ready, worker, 20))
                throw new LetterException("Letter couldn’t start the update. Check that the app folder is writable and try again.", "update");
            commit.Set();
            started = true;
        }
        finally { if (!started) Clean(root, id); }
    }

    private static Process Start(string exe, params string[] arguments)
    {
        var info = new ProcessStartInfo(exe) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe)! };
        foreach (var arg in arguments) info.ArgumentList.Add(arg);
        return Process.Start(info) ?? throw new IOException();
    }

    private static bool AwaitSignal(EventWaitHandle signal, Process process, int seconds)
    {
        var elapsed = Stopwatch.StartNew();
        while (elapsed.Elapsed.TotalSeconds < seconds)
        {
            if (signal.WaitOne(100)) return true;
            if (process.HasExited) return signal.WaitOne(0);
        }
        return false;
    }

    internal static void Run(string[] args)
    {
        if (args is not ["--apply-update", var pid, var id] || !int.TryParse(pid, out var parentId) ||
            !Guid.TryParseExact(id, "N", out _)) return;
        var dir = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
        var root = Path.GetDirectoryName(dir);
        if (root is null || dir != Staging(root, id)) return;
        var target = Installed(root);
        try
        {
            using var parent = Process.GetProcessById(parentId);
            if (!string.Equals(parent.MainModule?.FileName, target, StringComparison.OrdinalIgnoreCase)) return;
            using var ready = EventWaitHandle.OpenExisting(Event(id, "ready"));
            using var commit = EventWaitHandle.OpenExisting(Event(id, "commit"));
            if (!Version.TryParse(FileVersionInfo.GetVersionInfo(target).ProductVersion, out var old) ||
                old >= AppUpdates.Current) return;
            File.Copy(Installed(dir), Path.Combine(dir, "incoming"));
            ready.Set();
            if (!commit.WaitOne(25_000) || !parent.WaitForExit(45_000)) return;
        }
        catch (Exception) { return; } // The original remains open on preparation failure.

        try
        {
            using var confirmed = new EventWaitHandle(false, EventResetMode.ManualReset, Event(id, "opened"));
            Commit(root, dir, () =>
            {
                // ReplaceFile needs exclusive write access. Lock and verify the
                // installed image immediately after replacement, before launch.
                using var source = File.OpenRead(Installed(dir));
                using var copy = File.OpenRead(target);
                if (!SHA256.HashData(source).SequenceEqual(SHA256.HashData(copy))) return false;
                using var app = Start(target, "--updated", id);
                // A slow but live app must never have its executable replaced.
                return AwaitSignal(confirmed, app, 30) || !app.HasExited;
            });
        }
        catch (Exception)
        {
            try { using var restored = Start(target, "--update-failed", id); }
            catch (Exception)
            {
                MessageBox.Show("Letter couldn’t restart. Open Letter.exe from the app folder.", "Letter",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }
    }

    internal static void Commit(string root, string dir, Func<bool> launch)
    {
        string target = Installed(root), previous = Path.Combine(root, "Letter.previous");
        File.Replace(Path.Combine(dir, "incoming"), target, previous);
        try
        {
            if (!launch()) throw new IOException("The new version closed before opening.");
        }
        catch
        {
            File.Replace(previous, target, null);
            throw;
        }
        try { File.Move(Path.Combine(dir, UpdatePackage.Notices), Path.Combine(root, UpdatePackage.Notices), true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    internal static string? Confirm(string[] args)
    {
        if (args is not [var flag, var id] || flag is not ("--updated" or "--update-failed") ||
            !Guid.TryParseExact(id, "N", out _)) return null;
        if (flag == "--updated")
        {
            if (!EventWaitHandle.TryOpenExisting(Event(id, "opened"), out var opened)) return null;
            using (opened) opened.Set();
        }
        _ = Task.Run(async () =>
        {
            // The worker releases its running file immediately after acknowledgement.
            for (int i = 0; i < 40; i++)
            {
                await Task.Delay(250);
                if (Clean(AppContext.BaseDirectory, id)) break;
            }
        });
        return flag == "--updated" ? "updated" : "failed";
    }

    private static bool Clean(string root, string id)
    {
        var dir = Staging(root, id);
        try
        {
            if (!Directory.Exists(dir)) return true;
            if ((File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0) return false;
            File.Delete(Installed(dir));
            File.Delete(Path.Combine(dir, "incoming"));
            File.Delete(Path.Combine(dir, UpdatePackage.Notices));
            Directory.Delete(dir);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }
}
