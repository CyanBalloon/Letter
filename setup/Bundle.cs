using Microsoft.Win32;
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Threading;

[assembly: AssemblyTitle("Letter Setup")]
[assembly: AssemblyProduct("Letter")]
[assembly: AssemblyCompany("Letter")]
[assembly: AssemblyDescription("Install Letter for Windows")]
[assembly: AssemblyVersion(LetterSetup.Release.Version + ".0")]
[assembly: AssemblyFileVersion(LetterSetup.Release.Version + ".0")]
[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8")]

namespace LetterSetup
{
    internal sealed class SetupProblem : Exception
    {
        internal SetupProblem(string message) : base(message) { }
    }

    internal sealed class Choices
    {
        public string Location;
        public bool Shortcut, Images;
        public long Required => Release.Size + (Images ? Release.WorkerSize : 0);
        public string Features => "Letter" + (Shortcut ? ",Shortcut" : "") + (Images ? ",Images" : "");
    }

    internal static class Bundle
    {
        public const string ImagePath = @"C:\Letter\Letter.Images.exe";
        public const string RegistryKey = @"HKEY_CURRENT_USER\Software\CyanBalloon\Letter\Setup";
        public static string DefaultLocation => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Letter");
        public static string Installed => Registry.GetValue(RegistryKey, "Location", null) as string;
        public static string DesktopLink => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Letter.lnk");
        public static string MenuLink => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "Letter.lnk");
        public static string Launcher(string folder) => Path.Combine(folder, "Letter.exe");

        public static Stream Read(string name) =>
            typeof(Bundle).Assembly.GetManifestResourceStream(name) ?? throw new SetupProblem("This copy of Letter Setup is incomplete. Download a fresh copy.");

        public static bool HasRuntime()
        {
            var dotnet = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet");
            var runtime = Path.Combine(dotnet, "shared", "Microsoft.NETCore.App");
            var host = Path.Combine(dotnet, "host", "fxr");
            bool Contains(string folder, string file, bool majorOnly) => Directory.Exists(folder) &&
                Directory.EnumerateDirectories(folder).Any(v => Version.TryParse(Path.GetFileName(v), out var ver) &&
                    (majorOnly ? ver.Major == 10 && ver.Minor == 0 : ver.Major >= 10) && File.Exists(Path.Combine(v, file)));
            return File.Exists(Path.Combine(dotnet, "dotnet.exe")) &&
                Contains(runtime, "coreclr.dll", true) && Contains(host, "hostfxr.dll", false);
        }

        static string Digest(Stream input, bool sha512 = false)
        {
            using HashAlgorithm algorithm = sha512 ? (HashAlgorithm)SHA512.Create() : SHA256.Create();
            return BitConverter.ToString(algorithm.ComputeHash(input)).Replace("-", "");
        }

        internal static bool Matches(string path, string expected)
        {
            if (!File.Exists(path)) return false;
            try
            {
                using var file = File.OpenRead(path);
                return Digest(file).Equals(expected, StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
        }

        internal static void CheckDestination(string path, long size)
        {
            if (string.IsNullOrWhiteSpace(path) || path.Length > 145 || path.Length < 4 || path[1] != ':' || path[2] != '\\' ||
                path.IndexOfAny(new[] { '"', '\r', '\n', ';', '[', ']' }) >= 0 ||
                !path.Equals(Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase) ||
                !Path.GetFileName(path).Equals("Letter", StringComparison.OrdinalIgnoreCase))
                throw new SetupProblem("Choose a shorter folder on a local drive. Setup creates a Letter folder inside it.");
            if (path.Equals(Path.GetDirectoryName(ImagePath), StringComparison.OrdinalIgnoreCase))
                throw new SetupProblem(@"C:\Letter is reserved for the VPN image helper. Choose another location for the app.");
            var drive = new DriveInfo(Path.GetPathRoot(path));
            if (!drive.IsReady || drive.DriveType != DriveType.Fixed)
                throw new SetupProblem("Choose a folder on a local drive.");
            if (File.Exists(path) || Directory.Exists(path) && Directory.EnumerateFileSystemEntries(path).Any())
                throw new SetupProblem("This Letter folder already contains files. Choose another location to keep them safe.");
            for (var dir = new DirectoryInfo(path); dir != null; dir = dir.Parent)
                if (dir.Exists && (dir.Attributes & FileAttributes.ReparsePoint) != 0)
                    throw new SetupProblem("Choose a regular folder instead of a linked folder.");
            if (drive.AvailableFreeSpace < size + 8L * 1024 * 1024)
                throw new SetupProblem("There isn’t enough space on that drive. Free some space or choose another folder.");
        }

        static void Check(Choices settings)
        {
            if (!string.IsNullOrEmpty(Installed))
                throw new SetupProblem("Letter is already registered in Windows. Remove it in Installed apps before installing it again.");
            CheckDestination(settings.Location, settings.Required);
            if (settings.Shortcut && File.Exists(DesktopLink))
                throw new SetupProblem("A Letter shortcut already exists on the desktop. Uncheck the desktop shortcut option to keep it.");
            if (File.Exists(MenuLink))
                throw new SetupProblem("A Letter shortcut already exists in the Start menu. Rename or remove it before continuing.");
            if (settings.Images)
            {
                var parent = Path.GetDirectoryName(ImagePath);
                if (File.Exists(ImagePath) || File.Exists(parent) ||
                    Directory.Exists(parent) && (File.GetAttributes(parent) & FileAttributes.ReparsePoint) != 0)
                    throw new SetupProblem("The VPN helper location is already in use. Uncheck the helper option to leave it unchanged.");
            }
        }

        static void Extract(string name, string expected, string path, bool sha512)
        {
            using var resource = Read(name);
            using var output = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
            resource.CopyTo(output);
            output.Position = 0;
            if (!Digest(output, sha512).Equals(expected, StringComparison.OrdinalIgnoreCase))
                throw new SetupProblem("Setup could not verify the installation files. Download a fresh copy of Letter Setup.");
        }

        internal static void Verify(string path, bool worker)
        {
            if (!Matches(Launcher(path), Release.ExeHash) ||
                !Matches(Path.Combine(path, "mail", "Letter.Mail.dll"), Release.MailHash) ||
                worker && !Matches(ImagePath, Release.WorkerHash))
                throw new SetupProblem("Windows finished installing, but a required file is missing or changed. Remove Letter from Installed apps and try a fresh copy of Setup.");
        }

        static void RemoveTemporary(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException) { }
        }

        public static bool Install(Choices settings, Action<double, string> progress, CancellationToken cancel)
        {
            Check(settings);
            var temp = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "Letter-setup-" + Guid.NewGuid().ToString("N"))).FullName;
            var msi = Path.Combine(temp, "Letter.msi");
            var runtime = Path.Combine(temp, "dotnet-runtime.exe");
            bool restart = false;
            try
            {
                progress(.05, "Checking the installation files…");
                cancel.ThrowIfCancellationRequested();
                Extract("Letter.msi", Release.MsiHash, msi, false);
                if (!HasRuntime())
                {
                    progress(.13, "Preparing Microsoft .NET 10…");
                    Extract("Runtime.exe", Release.RuntimeHash, runtime, true);
                    cancel.ThrowIfCancellationRequested();
                    progress(.22, "Installing Microsoft .NET 10. Windows may ask for permission.");
                    using var net = Process.Start(new ProcessStartInfo(runtime, "/install /passive /norestart")
                        { UseShellExecute = true, WorkingDirectory = temp });
                    net.WaitForExit();
                    if (net.ExitCode == 1602 || net.ExitCode == 1223) throw new OperationCanceledException();
                    if (net.ExitCode == 3010) restart = true;
                    else if (net.ExitCode != 0 || !HasRuntime())
                        throw new SetupProblem("Microsoft .NET 10 couldn’t be installed. Check Windows permissions, then try again.");
                }
                cancel.ThrowIfCancellationRequested();
                Check(settings);
                progress(.32, "Preparing to copy files…");
                restart |= WindowsInstaller.Apply(msi, settings, progress, cancel);
                progress(.97, "Checking the installed files…");
                Verify(settings.Location, settings.Images);
                progress(1, "Finishing setup…");
                return restart;
            }
            finally
            {
                RemoveTemporary(runtime);
                RemoveTemporary(msi);
                try { Directory.Delete(temp, false); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
    }
}
