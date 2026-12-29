using System.Security.Cryptography;
using System.Text;

namespace Letter;

// Draft metadata stays small. The file picker is the only source of plaintext
// file paths. A saved draft can address only its own account's opaque IDs.
internal sealed class LocalAttachments(string directory)
{
    internal const int Limit = 150_000_000;
    internal const int DirectLimit = 5 * 1024 * 1024 / 2;
    internal const int ChunkSize = 10 * 320 * 1024;
    private const int InlineLimit = 512 * 1024;
    private const string Suffix = ".payload";
    private const string Media = "application/octet-stream";

    static LetterException Lost() => new("A local attachment is missing or damaged. Remove and reattach the file.", "attachment");
    string Location(string id) => Guid.TryParseExact(id, "N", out _) ? Path.Combine(directory, id + Suffix) : throw Lost();
    static byte[] Context(StoredUpload item, long offset) => Encoding.UTF8.GetBytes(
        FormattableString.Invariant($"Letter.Hybrid.1/{item.Id}/{item.Size}/{offset}"));

    public async Task<StoredUpload> Capture(Stream source, string name, CancellationToken ct)
    {
        long size = source.Length;
        if (size is <= 0 or > Limit) throw new LetterException("Choose a nonempty file up to 150 MB.");
        string id = Guid.NewGuid().ToString("N");
        if (size <= InlineLimit)
        {
            byte[] small = new byte[size];
            await source.ReadExactlyAsync(small, ct);
            return new(id, size, new(name, Media, Convert.ToBase64String(small)));
        }
        var item = new StoredUpload(id, size, new(name, Media, ""), Local: true);
        Directory.CreateDirectory(directory);
        var path = Location(item.Id);
        var temp = path + ".tmp";
        try
        {
            await using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true))
            {
                long offset = 0;
                byte[] buffer = new byte[Math.Min(size, ChunkSize)];
                while (offset < size)
                {
                    ct.ThrowIfCancellationRequested();
                    int length = (int)Math.Min(ChunkSize, size - offset);
                    if (buffer.Length != length) buffer = new byte[length];
                    await source.ReadExactlyAsync(buffer, ct);
                    byte[] bytes = ProtectedData.Protect(buffer, Context(item, offset), DataProtectionScope.CurrentUser);
                    CryptographicOperations.ZeroMemory(buffer);
                    await output.WriteAsync(BitConverter.GetBytes(bytes.Length), ct);
                    await output.WriteAsync(bytes, ct);
                    offset += length;
                }
            }
            ct.ThrowIfCancellationRequested();
            File.Move(temp, path, false);
            return item;
        }
        finally
        {
            try { File.Delete(temp); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    public void Validate(StoredUpload file)
    {
        if (file.Size is <= 0 or > Limit || file.File.Name != Path.GetFileName(file.File.Name) || file.File.Name.Length == 0) throw Lost();
        if (file.Local)
        {
            var info = new FileInfo(Location(file.Id));
            if (!info.Exists || info.Length < file.Size || info.Length > file.Size + 1_048_576 || info.Attributes.HasFlag(FileAttributes.ReparsePoint))
                throw Lost();
        }
        else if (file.Size > DirectLimit || file.File.Data.Length != 4 * ((file.Size + 2) / 3)) throw Lost();
    }

    public IEnumerable<byte[]> Chunks(StoredUpload file)
    {
        Validate(file);
        if (!file.Local)
        {
            byte[] small;
            try { small = Convert.FromBase64String(file.File.Data); }
            catch (FormatException) { throw Lost(); }
            if (small.Length != file.Size) throw Lost();
            yield return small;
            yield break;
        }
        using var input = File.OpenRead(Location(file.Id));
        using var reader = new BinaryReader(input);
        long offset = 0;
        while (offset < file.Size)
        {
            byte[] plain;
            try
            {
                int n = reader.ReadInt32();
                if (n is <= 0 or > ChunkSize + 16384) throw Lost();
                byte[] bytes = reader.ReadBytes(n);
                if (bytes.Length != n) throw Lost();
                plain = ProtectedData.Unprotect(bytes, Context(file, offset), DataProtectionScope.CurrentUser);
            }
            catch (Exception e) when (e is CryptographicException or IOException) { throw Lost(); }
            if (plain.Length != Math.Min(ChunkSize, file.Size - offset)) throw Lost();
            offset += plain.Length;
            if (offset == file.Size && input.Position != input.Length) throw Lost();
            yield return plain;
        }
    }

    public Upload Small(StoredUpload item)
    {
        if (item.Size > ChunkSize) throw Lost();
        Validate(item);
        return item.Local ? item.File with { Data = Convert.ToBase64String(Chunks(item).Single()) } : item.File;
    }

    public void Remove(StoredUpload item)
    {
        if (!item.Local || !Guid.TryParseExact(item.Id, "N", out _)) return;
        try { File.Delete(Location(item.Id)); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    public void Prune(HashSet<string> keep, bool all = false)
    {
        if (!Directory.Exists(directory)) return;
        foreach (var path in Directory.EnumerateFiles(directory, "*" + Suffix + "*"))
        {
            var name = Path.GetFileName(path);
            if (name.Length < 32 || !Guid.TryParseExact(name[..32], "N", out _) || keep.Contains(name[..32]) ||
                name[32..] is not (Suffix or Suffix + ".tmp")) continue;
            if (all || File.GetLastWriteTimeUtc(path) < DateTime.UtcNow.AddDays(-1)) File.Delete(path);
        }
    }
}
