using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;

namespace Letter;

internal record Release(string Version, string Notes, string Executable, string Notices);

// An update is a single local archive. The embedded public key authenticates
// the manifest. Only the two named files and their signed hashes are accepted.
internal sealed class UpdatePackage(string path, string publicKey)
{
    internal const string Notices = "Third-party notices.txt";
    internal const int MaxPackage = 160 * 1024 * 1024;
    internal const string Invalid = "Letter couldn’t verify this update. Check for a fresh copy.";
    private static LetterException InvalidPackage() => new(Invalid, "update");

    // The small public announcement and the full package use the same
    // signed bytes. Never display online release notes before verification.
    private record Announcement(byte[] Data, byte[] Signature);
    internal static Release ReadAnnouncement(byte[] content, string publicKey)
    {
        try
        {
            var notice = JsonSerializer.Deserialize<Announcement>(content, Wire.Json);
            if (notice?.Data is not { Length: > 0 and <= 4096 } || notice.Signature?.Length != 64)
                throw InvalidPackage();
            return Verify(notice.Data, notice.Signature, publicKey);
        }
        catch (JsonException) { throw InvalidPackage(); }
    }

    private static Release Verify(byte[] json, byte[] signature, string publicKey)
    {
        if (string.IsNullOrEmpty(publicKey)) throw InvalidPackage();
        try
        {
            using var key = CngKey.Import(Convert.FromBase64String(publicKey), CngKeyBlobFormat.EccPublicBlob);
            using var verifier = new ECDsaCng(key);
            if (!verifier.VerifyData(json, signature, HashAlgorithmName.SHA256)) throw InvalidPackage();
            var release = JsonSerializer.Deserialize<Release>(json, Wire.Json);
            if (release is null || !Version.TryParse(release.Version, out var version) || version.Revision != -1 ||
                version.Build < 0 || release.Version != version.ToString() || release.Notes == null ||
                release.Executable?.Length != 64 || release.Notices?.Length != 64) throw InvalidPackage();
            return release;
        }
        catch (Exception e) when (e is JsonException or CryptographicException or FormatException)
        {
            throw InvalidPackage();
        }
    }

    internal Release? Inspect(Version installed, string? destination = null, string? expected = null, bool verifyFiles = false)
    {
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            if (file.Length > MaxPackage) throw InvalidPackage();
            using var zip = new ZipArchive(file, ZipArchiveMode.Read);
            if (zip.Entries.Count != 4) throw InvalidPackage();
            var json = ReadSmall(zip, "release.json", 4096);
            var signature = ReadSmall(zip, "release.sig", 64);
            var release = Verify(json, signature, publicKey);
            if (Version.Parse(release.Version) <= installed) return null;
            if (expected != null && expected != release.Version)
                throw new LetterException("The available version changed. Check for updates again.", "update");
            var exe = Entry(zip, "Letter.exe", MaxPackage);
            var notices = Entry(zip, Notices, 4 * 1024 * 1024);
            if (destination != null || verifyFiles)
            {
                Extract(exe, destination, release.Executable);
                Extract(notices, destination, release.Notices);
            }
            if (destination != null)
            {
                var info = System.Diagnostics.FileVersionInfo.GetVersionInfo(Path.Combine(destination, "Letter.exe"));
                if (info.ProductName != "Letter" || info.ProductVersion != release.Version) throw InvalidPackage();
            }
            return release;
        }
        catch (FileNotFoundException) when (destination == null && !File.Exists(path)) { return null; }
        catch (Exception e) when (e is InvalidDataException or EndOfStreamException)
        {
            throw InvalidPackage();
        }
    }

    private static ZipArchiveEntry Entry(ZipArchive zip, string name, int limit) =>
        zip.GetEntry(name) is { Length: > 0 } entry && entry.Length <= limit ? entry : throw InvalidPackage();

    private static byte[] ReadSmall(ZipArchive zip, string name, int limit)
    {
        var entry = Entry(zip, name, limit);
        using var input = entry.Open();
        var data = new byte[entry.Length];
        input.ReadExactly(data);
        if (input.ReadByte() != -1) throw InvalidPackage();
        return data;
    }

    private static void Extract(ZipArchiveEntry entry, string? directory, string expected)
    {
        using var input = entry.Open();
        using var output = directory == null ? null : new FileStream(Path.Combine(directory, entry.Name), FileMode.CreateNew, FileAccess.Write);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = new byte[81920];
        int count, total = 0;
        while ((count = input.Read(buffer)) > 0)
        {
            total += count;
            if (total > entry.Length) throw InvalidPackage();
            output?.Write(buffer, 0, count);
            hash.AppendData(buffer, 0, count);
        }
        if (total != entry.Length || Convert.ToHexString(hash.GetHashAndReset()) != expected) throw InvalidPackage();
    }
}
