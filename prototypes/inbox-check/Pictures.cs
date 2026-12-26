using System.Diagnostics;
using System.Text;
using System.Security.Cryptography;
namespace Letter;

// The release helper is the only place that can fetch a remote picture.
// Keep per-run results protected to avoid contacting an image host twice.
internal record Batch(int Requested,int NewUrls,int NewImages,int Shown,int Cached,bool Connected,string[] Tcp,int Exit);
internal sealed class Pictures(bool live) {
    readonly Dictionary<string,string> received=Env.Session.Load<Dictionary<string,string>>("image-cache")??new();
    readonly List<Batch> history=Env.Session.Load<List<Batch>>("image-log")??new();
    static string Key(string url)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(url)));
    internal async Task<(Dictionary<string,string> Images,Batch Info)> Download(string[] supplied,CancellationToken lifetime){
        var urls=supplied.Where(MailPictures.Allowed).Distinct().Take(20).ToArray();
        string[] pending=urls.Where(url=>!received.ContainsKey(Key(url))).ToArray();
        int shown=0,code=-1;
        string[] observed=[];
        var vpn=ExpressVpn.Active();
        if(live && pending.Length>0 && vpn!=null){
            string path=Path.Combine(Env.Installed,PictureWorker.Name);
            using var file=File.OpenRead(path);
            using var embedded=typeof(Identity).Assembly.GetManifestResourceStream(PictureWorker.Name)??throw new InvalidDataException();
            if(!SHA256.HashData(file).AsSpan().SequenceEqual(SHA256.HashData(embedded)))
                throw new InvalidDataException("Unexpected image helper");
            using var cts=CancellationTokenSource.CreateLinkedTokenSource(lifetime);
            cts.CancelAfter(TimeSpan.FromSeconds(42));
            var ct=cts.Token;
            vpn.EnsureActive();
            var start=new ProcessStartInfo(path,"--pictures"){
                UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=Env.Installed,
                RedirectStandardInput=true,StandardInputEncoding=new UTF8Encoding(false),
                RedirectStandardOutput=true,StandardOutputEncoding=new UTF8Encoding(false)
            };
            using var proc=Process.Start(start)??throw new InvalidOperationException();
            var tcp=new Observe.Sample([proc.Id],vpn);
            using var watch=new CancellationTokenSource();
            var tracking=Task.Run(()=>tcp.Track(watch.Token));
            var results=new Dictionary<int,string>();
            try{
                foreach(var url in pending)await proc.StandardInput.WriteLineAsync(url.AsMemory(),ct);
                proc.StandardInput.Close();
                while(await proc.StandardOutput.ReadLineAsync(ct) is {} row){
                    int i=row.IndexOf(' ');
                    if(i<1||i>2||!int.TryParse(row.AsSpan(0,i),out int index)||index<0||index>=pending.Length ||
                       row.Length>3000000||!row.AsSpan(i+1).StartsWith("data:image/"))throw new InvalidDataException();
                    results[index]=row[(i+1)..];
                }
                await proc.WaitForExitAsync(ct);
                code=proc.ExitCode;
            } finally{
                if(!proc.HasExited)proc.Kill();
                watch.Cancel();await tracking;
            }
            observed=tcp.Categories(null,false);
            if(observed.Any(cat=>cat!="vpn"))throw new InvalidOperationException("Unexpected image route");
            if(code==0 && vpn==ExpressVpn.Active()){
                for(int j=0;j<pending.Length;j++){
                    var value=results.GetValueOrDefault(j,"");
                    if(value!="")shown++;
                    received[Key(pending[j])]=value;
                }
                Env.Session.Save("image-cache",received);
            }
        }
        var data=urls.Where(u=>received.GetValueOrDefault(Key(u),"")!="").ToDictionary(u=>u,u=>received[Key(u)]);
        var batch=new Batch(urls.Length,pending.Length,shown,data.Count,urls.Length-pending.Length,vpn!=null,observed,code);
        if(live && pending.Length>0) {
            history.Add(batch);
            Env.Session.Save("image-log",history);
        }
        Console.WriteLine($"Pictures requested {urls.Length}, already checked {batch.Cached}, helper {code}, new {shown}, available {data.Count}, interfaces {string.Join('+',observed)}");
        return(data,batch);
    }
}
