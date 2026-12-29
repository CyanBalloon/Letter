using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Net;
namespace Letter;

internal static partial class Checks
{
    sealed class Releases(byte[] notice, byte[] package) : HttpMessageHandler
    {
        public int calls;
        public bool offline, redirect, replace, missing, corrupt;
        const string Feed = "https://raw.githubusercontent.com/CyanBalloon/Letter/refs/heads/master/updates/Letter-Hybrid.latest.json";
        const string Package = "https://github.com/CyanBalloon/Letter/releases/download/hybrid-v0.4.0/Letter-Hybrid.update";
        const string Asset = "https://release-assets.githubusercontent.com/example/package";
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
        {
            calls++;
            var url = req.RequestUri!.AbsoluteUri;
            Verify(req.Method == HttpMethod.Get && req.Headers.Authorization == null && !req.Headers.Contains("Cookie"));
            Verify(url is Feed or Package or Asset);
            if (offline) throw new HttpRequestException();
            if (missing) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            if (redirect || url == Package)
            {
                var location = !redirect ? Asset : url == Feed ? Feed.Replace("/master/", "/hybrid/") : "https://outside.example.invalid/untrusted";
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Redirect) { Headers = { Location = new Uri(location) } });
            }
            byte[] data = url == Feed ? (corrupt ? [0] : notice) : replace ? [0, 1, 2, 3] : package;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(data) });
        }
    }
    static byte[] Bundle(Dictionary<string, byte[]> files)
    {
        using var bytes = new MemoryStream();
        using (var archive = new ZipArchive(bytes, ZipArchiveMode.Create, true))
        {
            foreach (var (name, data) in files)
            {
                using var target = archive.CreateEntry(name).Open();
                target.Write(data);
            }
        }
        return bytes.ToArray();
    }
    static async Task UpdateChecks(string temp)
    {
        var root = Path.Combine(temp, "Letter-Hybrid"); var cache = Path.Combine(temp, "updates");
        Directory.CreateDirectory(Path.Combine(root, "mail"));
        File.WriteAllText(Path.Combine(root, "Letter-Hybrid.exe"), "prior");
        File.WriteAllText(Path.Combine(root, "mail", "Letter.Hybrid.Mail.dll"), "prior");
        var current = new Version("0.3.0");
        using var signer = new ECDsaCng(256);
        string key = Convert.ToBase64String(signer.Key.Export(CngKeyBlobFormat.EccPublicBlob));
        byte[] Sign(byte[] bytes, string product = HybridPackage.Product, string version = "0.4.0")
        {
            var release = new HybridRelease(product, version, "New hybrid release", Convert.ToHexString(SHA256.HashData(bytes)));
            var data = JsonSerializer.SerializeToUtf8Bytes(release, Wire.Json);
            var signature = signer.SignData(data, HashAlgorithmName.SHA256);
            return JsonSerializer.SerializeToUtf8Bytes(new { data, signature }, Wire.Json);
        }
        static byte[] Outer(byte[] proof, byte[] payload) => Bundle(new() { [HybridPackage.Announcement] = proof, ["payload.zip"] = payload });
        var files = new[]{"Letter-Hybrid.exe","mail/Letter.Hybrid.Mail.dll","Qt6Core.dll","Qt6Gui.dll","nethost.dll","qt.conf",
            "platforms/qwindows.dll","mail/Letter.Hybrid.Mail.runtimeconfig.json","mail/Letter.Hybrid.Mail.deps.json","assets/fonts/inter-400.ttf"}.ToDictionary(x => x, _ => "future"u8.ToArray());
        var archive = Bundle(files);
        byte[] signed = Sign(archive);
        var package = Outer(signed, archive);
        var probe = Path.Combine(temp, "probe.update");
        void Reject(byte[] candidate)
        {
            File.WriteAllBytes(probe, candidate);
            bool rejected = false;
            try { HybridPackage.Validate(probe, key, current); }
            catch (LetterException e) when (e.Code == "update") { rejected = true; }
            Verify(rejected);
        }
        Reject([1, 2, 3]);
        Reject(Outer(signed, [1, 2, 3]));
        Reject(Outer(Sign(archive, "Letter.Windows"), archive));
        Reject(Outer(Sign(archive, version: "0.3.0"), archive));
        Reject(Outer(Sign(archive, version: "0.2.1"), archive));
        Reject(Outer(Sign(archive, version: "0.4.0.0"), archive));
        foreach (string path in new[] { "../bad", "/bad", "C:/bad", "foo/../Letter-Hybrid.exe", "bad:bad", "mail/Hybrid.Tests.dll", "Letter.exe", "aux.txt", "qt.conf." })
        {
            files[path] = [0]; var malicious = Bundle(files); Reject(Outer(Sign(malicious), malicious)); files.Remove(path);
        }
        files.Remove("qt.conf"); var missing = Bundle(files); Reject(Outer(Sign(missing), missing));
        var handler = new Releases(signed, package);
        using var http = new HttpClient(handler);
        var manager = new HybridUpdates(http, root, cache, current, key);
        var currentPackage = Path.Combine(root, HybridPackage.Package);
        File.WriteAllBytes(currentPackage, package);
        var local = await manager.Execute("localUpdate", "", default);
        Verify(local.Ready && local.Version == "0.4.0" && handler.calls == 0);
        File.Delete(currentPackage);
        var online = await manager.Execute("checkUpdate", "", default);
        Verify(handler.calls == 1 && online.Version == "0.4.0" && !online.Ready && !online.Restart);
        handler.offline = true;
        var stale = await manager.Execute("checkUpdate", "", default);
        Verify(stale.Version == "" && stale.Text.Contains("connection"));
        try { await manager.Execute("stageUpdate", "0.4.0", default); Verify(false); } catch (LetterException e) { Verify(e.Code == "update"); }
        handler.offline = false;
        handler.missing = true;
        var unpublished = await manager.Execute("checkUpdate", "", default);
        Verify(unpublished.Version == "" && unpublished.Text.Contains("no published"));
        handler.missing = false;
        handler.corrupt = true;
        var invalid = await manager.Execute("checkUpdate", "", default);
        Verify(invalid.Version == "" && invalid.Text.Contains("could not be verified"));
        handler.corrupt = false;
        // A new client must never follow a feed redirect back to the retired branch.
        handler.redirect = true;
        int beforeRedirect = handler.calls;
        var redirected = await manager.Execute("checkUpdate", "", default);
        Verify(handler.calls == beforeRedirect + 1 && redirected.Version == "" && redirected.Text.Contains("connection"));
        handler.redirect = false;
        var latest = await new HybridUpdates(http, root, cache, new(0, 4, 0), key).Execute("checkUpdate", "", default);
        Verify(latest.Version == "" && latest.Text.Contains("up to date"));
        // A client that just migrated may briefly see a cached, older notice on master.
        var ahead = await new HybridUpdates(http, root, cache, new(0, 4, 1), key).Execute("checkUpdate", "", default);
        Verify(ahead.Version == "" && !ahead.Ready && ahead.Text.Contains("up to date"));
        Verify((await manager.Execute("checkUpdate", "", default)).Version == "0.4.0");
        handler.redirect = true;
        try { await manager.Execute("stageUpdate", "0.4.0", default); Verify(false); } catch (LetterException e) { Verify(e.Code == "update"); }
        handler.redirect = false;
        handler.replace = true;
        try { await manager.Execute("stageUpdate", "0.4.0", default); Verify(false); } catch (LetterException e) { Verify(e.Code == "update"); }
        Verify(!File.Exists(Path.Combine(cache, HybridPackage.Package)));
        Verify(!Directory.EnumerateFiles(cache, "*.partial").Any());
        handler.replace = false;
        var staged = await manager.Execute("stageUpdate", "0.4.0", default);
        Verify(staged.Ready && !staged.Restart && File.ReadAllText(Path.Combine(root, "Letter-Hybrid.exe")) == "prior");
        handler.offline = true; manager = new HybridUpdates(http, root, cache, current, key);
        Verify((await manager.Execute("checkUpdate", "", default)).Ready);
        handler.offline = false; handler.redirect = true;
        int count = handler.calls;
        Verify((await manager.Execute("checkUpdate", "", default)).Ready && handler.calls == count + 1);
        // Commit with dummy files only. No fixture executable is ever run.
        var id = Guid.NewGuid(); string next = HybridInstaller.StagePath(root, id);
        var valid = Path.Combine(cache, HybridPackage.Package);
        HybridPackage.Validate(valid, key, current, next);
        HybridInstaller.RecordResult(cache, "0.4.0", false);
        Verify(HybridInstaller.Result(cache, current) == "");
        Verify(HybridInstaller.Result(cache, new(0, 4, 0)).Contains("0.4.0"));
        Verify(HybridInstaller.Result(cache, new(0, 4, 0)) == "");
        HybridInstaller.RecordResult(cache, "0.4.0", true);
        Verify(HybridInstaller.Result(cache, current).Contains("restored"));
        Verify(HybridInstaller.Result(cache, current) == "");
        int runs = 0;
        Verify(!HybridInstaller.Commit(root, id, dir =>
        {
            runs++;
            Verify(File.ReadAllText(Path.Combine(dir, "Letter-Hybrid.exe")) == (runs == 1 ? "future" : "prior"));
            return runs != 1;
        }));
        Verify(runs == 2 && File.ReadAllText(Path.Combine(root, "Letter-Hybrid.exe")) == "prior");
        id = Guid.NewGuid();
        HybridPackage.Validate(valid, key, current, HybridInstaller.StagePath(root, id));
        Verify(HybridInstaller.Commit(root, id, dir => File.ReadAllText(Path.Combine(dir, "Letter-Hybrid.exe")) == "future"));
        Verify(Directory.EnumerateDirectories(temp, "Letter-Hybrid.previous-*").Count() == 1);
        File.WriteAllText(Path.Combine(root, "Letter.exe"), "legacy");
        id = Guid.NewGuid(); HybridPackage.Validate(valid, key, current, HybridInstaller.StagePath(root, id));
        try { HybridInstaller.Commit(root, id, _ => true); Verify(false); } catch (LetterException) { Verify(true); }
        Verify(File.ReadAllText(Path.Combine(root, "Letter.exe")) == "legacy");
    }
}
