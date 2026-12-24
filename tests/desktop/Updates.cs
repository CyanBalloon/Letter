using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Letter;

namespace LetterChecks;

internal static partial class Tests
{
    private sealed class UpdateServer(Func<HttpRequestMessage,HttpResponseMessage> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(send(request));
    }

    static void TestUpdates()
    {
        var root = Directory.CreateTempSubdirectory("Letter.Tests.").FullName;
        try
        {
            using var signer = new ECDsaCng(256);
            var publicKey = Convert.ToBase64String(signer.Key.Export(CngKeyBlobFormat.EccPublicBlob));
            var current = AppUpdates.Current;
            var older = new Version(0, 0, 1);
            var library = Path.Combine(AppContext.BaseDirectory, "Letter.dll");
            var binary = File.ReadAllBytes(File.Exists(library) ? library : Environment.ProcessPath!);
            var notes = Encoding.UTF8.GetBytes("Sample notices");
            string digest(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
            var release = new Release(current.ToString(), "Release notes", digest(binary), digest(notes));
            string Package(string name, bool wrongKey = false, bool damagePayload = false)
            {
                string file = Path.Combine(root, name);
                using var zip = ZipFile.Open(file, ZipArchiveMode.Create);
                void Add(string entry, byte[] bytes)
                {
                    using var output = zip.CreateEntry(entry).Open();
                    output.Write(bytes);
                }
                var json = JsonSerializer.SerializeToUtf8Bytes(release, Wire.Json);
                using var other = new ECDsaCng(256);
                Add("release.json", json);
                Add("release.sig", (wrongKey ? other : signer).SignData(json, HashAlgorithmName.SHA256));
                Add("Letter.exe", damagePayload ? binary[..^1] : binary);
                Add(UpdatePackage.Notices, notes);
                return file;
            }
            string Dir(string name) => Directory.CreateDirectory(Path.Combine(root, name)).FullName;
            void Rejected(Action action, string description)
            {
                try { action(); throw new Exception("Accepted invalid update: " + description); }
                catch (LetterException ex) { Check(ex.Code=="update", description); }
            }

            var validPath = Package("valid");
            var valid = new UpdatePackage(validPath, publicKey);
            Check(valid.Inspect(current) == null && valid.Inspect(new Version(99, 0, 0)) == null, "reject reinstall and downgrade");
            Check(valid.Inspect(older)?.Notes == "Release notes", "signed release notes");
            var stage = Dir("stage");
            Check(valid.Inspect(older, stage, current.ToString()) == release, "authenticated update extracted");
            Check(File.ReadAllBytes(Path.Combine(stage, "Letter.exe")).SequenceEqual(binary), "executable matches the signed bytes");
            Rejected(()=>valid.Inspect(older, Dir("stale"), "0.1.2"), "release changed after check");
            Rejected(()=>new UpdatePackage(Package("bad-signer", wrongKey:true), publicKey).Inspect(older), "wrong signing key");
            Rejected(()=>new UpdatePackage(Package("damaged", damagePayload:true), publicKey).Inspect(older, Dir("damaged-output")), "damaged executable");

            var notice = JsonSerializer.SerializeToUtf8Bytes(release, Wire.Json);
            var signature = signer.SignData(notice, HashAlgorithmName.SHA256);
            var announcement = JsonSerializer.SerializeToUtf8Bytes(new { data = notice, signature });
            var changed = JsonSerializer.SerializeToUtf8Bytes(release with {Notes="Untrusted message"}, Wire.Json);
            Rejected(()=>UpdatePackage.ReadAnnouncement(JsonSerializer.SerializeToUtf8Bytes(new {data=changed, signature}), publicKey),
                "unverified release notes never reach the reader");
            int checks=0, downloads=0;
            var directory=Dir("public");
            var payload=File.ReadAllBytes(Path.Combine(root,"damaged"));
            bool badRedirect=false;
            using var client=new HttpClient(new UpdateServer(request=>
            {
                Check(request.Headers.Authorization==null && !request.Headers.Contains("Cookie") && request.RequestUri?.Scheme=="https",
                    "public update requests have no credentials");
                if (request.RequestUri!.AbsolutePath.EndsWith("/latest/download/Letter.latest.json"))
                {
                    checks++;
                    return new HttpResponseMessage(System.Net.HttpStatusCode.Redirect) { Headers =
                        { Location=new Uri(badRedirect ? "https://example.invalid/notice" : "https://release-assets.githubusercontent.com/notice") } };
                }
                if (request.RequestUri.Host=="release-assets.githubusercontent.com")
                    return new HttpResponseMessage { Content=new ByteArrayContent(announcement) };
                Check(request.RequestUri.AbsolutePath=="/CyanBalloon/Letter/releases/download/v"+current+"/Letter.update",
                    "only fetch the release version from the signed notice");
                downloads++;
                return new HttpResponseMessage { Content=new ByteArrayContent(payload) };
            }));
            var updater=new AppUpdates(client,directory,older,publicKey);
            UpdateStatus Poll(bool online)=>updater.Check(online,default).GetAwaiter().GetResult();
            UpdateStatus Download()=>updater.Download(current.ToString(),default).GetAwaiter().GetResult();
            Check(Poll(true) is {Ready:false,Problem:null} info && info.Available==current.ToString()
                && Poll(false)==info && checks==1 && downloads==0, "announcement only on launch and local polling keeps the notice");
            Rejected(()=>Download(), "damaged download rejected");
            Check(!Directory.EnumerateFiles(directory).Any(), "no partial package left for installation");
            payload=File.ReadAllBytes(validPath);
            Check(Download().Ready && Poll(false).Ready && downloads==2, "explicit download verified and available to install offline");
            badRedirect=true;
            Check(Poll(true) is {Ready:true,Problem:not null} && downloads==2, "untrusted redirect rejected while local package remains usable");
            badRedirect=false;
            var updated = new AppUpdates(client,directory,current,publicKey);
            Check(updated.Check(true,default).GetAwaiter().GetResult() is {Available:null,Problem:null} && downloads==2,
                "installed release has no announcement or download");

            var target = Path.Combine(root, "Letter.exe");
            var next = Path.Combine(stage, "incoming");
            File.WriteAllText(target, "original");
            File.WriteAllText(next, "new");
            try { UpdateInstaller.Commit(root, stage, () => false); throw new Exception("Expected rollback"); }
            catch (IOException) { Check(File.ReadAllText(target) == "original", "previous version restored after failed launch"); }
            File.WriteAllText(next, "new");
            File.WriteAllText(Path.Combine(root, "Letter.previous"), "old backup");
            UpdateInstaller.Commit(root, stage, () => File.ReadAllText(target) == "new");
            Check(File.ReadAllText(target) == "new" && File.ReadAllText(Path.Combine(root, "Letter.previous")) == "original",
                "successful update keeps the previous executable");
            Check(MainWindow.DescribeError(new FileNotFoundException(), "messages").Code == "restart", "missing component suggests relaunch");
            Check(MainWindow.DescribeError(new IOException(), "messages").Code == "sync", "mailbox I/O errors describe sync");
            Check(MainWindow.DescribeError(new IOException(), "save").Code == "file", "local save failures stay distinct");
        }
        finally { Directory.Delete(root, recursive:true); }
    }
}
