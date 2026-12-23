using System.Security.Cryptography;
using System.Text.Json;

namespace Letter;

// Token cache, app preferences and unsent text stay with this Windows user.
// Writes land in a separate encrypted file before replacing the previous one.
internal sealed class Vault(string directory)
{
    public string Root { get; } = directory;
    private readonly object gate = new();

    public byte[]? Read(string name)
    {
        lock (gate)
        {
            string path = Path.Combine(Root, name + ".bin");
            if (!File.Exists(path)) return null;
            return ProtectedData.Unprotect(File.ReadAllBytes(path), null, DataProtectionScope.CurrentUser);
        }
    }

    public void Write(string name, byte[] bytes)
    {
        lock (gate)
        {
            Directory.CreateDirectory(Root);
            string path = Path.Combine(Root, name + ".bin");
            byte[] encrypted = ProtectedData.Protect(bytes, null, DataProtectionScope.CurrentUser);
            File.WriteAllBytes(path + ".tmp", encrypted);
            File.Move(path + ".tmp", path, true);
        }
    }

    public T? Load<T>(string name) => Read(name) is { } b ? JsonSerializer.Deserialize<T>(b, Wire.Json) : default;
    public void Save<T>(string name, T value) => Write(name, JsonSerializer.SerializeToUtf8Bytes(value, Wire.Json));
}
