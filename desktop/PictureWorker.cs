using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;

namespace Letter;

// Keep the path stable across signed updates so the ExpressVPN split tunnel
// rule always targets the same executable. Never run a helper from PATH.
internal static class PictureWorker
{
    internal const string Name="Letter.Images.exe";
    private static readonly object Gate=new();
    private static Stream Embedded() => typeof(PictureWorker).Assembly.GetManifestResourceStream(Name)
        ?? throw new IOException("Missing image component.");
    private static readonly Lazy<byte[]> Digest=new(()=>{
        using var source=Embedded();
        return SHA256.HashData(source);
    });

    private static FileStream? Verify(string path)
    {
        var stream=File.OpenRead(path);
        try
        {
            if (SHA256.HashData(stream).AsSpan().SequenceEqual(Digest.Value)) return stream;
        }
        catch { stream.Dispose(); throw; }
        stream.Dispose();
        return null;
    }

    internal static FileStream Open(string directory)
    {
        lock (Gate)
        {
            var path=Path.Combine(directory,Name);
            bool existing=File.Exists(path);
            if (existing)
            {
                if (Verify(path) is { } verified) return verified;
                if (FileVersionInfo.GetVersionInfo(path).ProductName!="Letter Images")
                    throw new IOException("Unexpected file at image component path.");
            }
            var temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
            try
            {
                using (var source=Embedded())
                using (var output=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                    source.CopyTo(output);
                File.Move(temp,path,existing);
                return Verify(path) ?? throw new IOException("Image component verification failed.");
            }
            finally { File.Delete(temp); }
        }
    }

    // Let a new installation add the helper to ExpressVPN before opening mail.
    internal static void Prepare()
    {
        try { using var image=Open(AppContext.BaseDirectory); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) { }
    }

    internal static Task<Dictionary<string,string>> Fetch(string[] urls,CancellationToken ct,
        Action<string,string>? received) => Task.Run(async ()=>{
        var result=new Dictionary<string,string>(StringComparer.Ordinal);
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(42));
        var token=timeout.Token;
        using var image=Open(AppContext.BaseDirectory);
        token.ThrowIfCancellationRequested();
        var info=new ProcessStartInfo(image.Name)
        {
            CreateNoWindow=true, UseShellExecute=false, WorkingDirectory=AppContext.BaseDirectory,
            RedirectStandardInput=true, StandardInputEncoding=new UTF8Encoding(false),
            RedirectStandardOutput=true, StandardOutputEncoding=new UTF8Encoding(false)
        };
        info.ArgumentList.Add("--pictures");
        using var child=Process.Start(info) ?? throw new IOException("Cannot start image component.");
        try
        {
            foreach (var url in urls)
            {
                if (!MailPictures.Allowed(url)) throw new IOException("Invalid image request.");
                await child.StandardInput.WriteLineAsync(url.AsMemory(),token);
            }
            child.StandardInput.Close();
            var seen=new HashSet<int>();
            while (await child.StandardOutput.ReadLineAsync(token) is { } line)
            {
                int space=line.IndexOf(' ');
                if (space is <1 or >2 || line.Length>3_000_000 ||
                    !int.TryParse(line.AsSpan(0,space),out int index) || (uint)index>=urls.Length ||
                    !seen.Add(index) || !line.AsSpan(space+1).StartsWith("data:image/")) continue;
                token.ThrowIfCancellationRequested();
                string src=line[(space+1)..];
                if (received==null) result[urls[index]]=src;
                else received(urls[index],src);
            }
            await child.WaitForExitAsync(token);
            return result;
        }
        finally
        {
            try { if (!child.HasExited) child.Kill(); }
            catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        }
    },ct);
}
