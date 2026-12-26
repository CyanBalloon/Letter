using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Diagnostics;

namespace Letter;

internal sealed record Choice(string Key,string Brand,int Mailbox,Item Item);
internal static class Env {
    internal static readonly string Temp = Environment.GetEnvironmentVariable("LETTER_CHECK_ROOT")!;
    internal static readonly string Out = Environment.GetEnvironmentVariable("LETTER_REPORT_ROOT")!;
    internal static readonly string Repo = Environment.GetEnvironmentVariable("LETTER_REPO_PATH")!;
    internal static readonly string Installed = @"C:\Letter";
    internal static readonly Vault Store = new(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"LetterMail"));
    internal static readonly Vault Session = new(Temp);
    internal static string Key(string id)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(id)))[..12];
    internal static readonly string Subject = Environment.GetEnvironmentVariable("LETTER_CHECK_SUBJECT")?.Trim() ?? "";
    internal static bool Target(string subject) => Subject.Length != 0 && subject.Trim().Equals(Subject, StringComparison.OrdinalIgnoreCase);
    internal static readonly string PosterHost = Environment.GetEnvironmentVariable("LETTER_CHECK_POSTER_HOST") ?? "";
    internal static readonly string IconHost = Environment.GetEnvironmentVariable("LETTER_CHECK_ICON_HOST") ?? "";
    internal static JsonElement Prefs=> Store.Load<JsonElement?>("settings")??JsonSerializer.SerializeToElement(new{});
    internal static void Verify() {
        var dir=Path.Combine(Repo,"desktop","bin","Release","net10.0-windows","win-x64");
        foreach(var pair in new[]{(Path.Combine(Installed,"Letter.exe"),Path.Combine(Repo,"artifacts","release","Letter.exe")),
                     (typeof(Identity).Assembly.Location, Path.Combine(dir,"Letter.dll")),
                     (Path.Combine(Installed,"Letter.Images.exe"),Path.Combine(Repo,"artifacts","image-worker","Letter.Images.exe"))}){
            using var first=File.OpenRead(pair.Item1);using var second=File.OpenRead(pair.Item2);
            if(!SHA256.HashData(first).AsSpan().SequenceEqual(SHA256.HashData(second)))throw new InvalidDataException("Release mismatch.");
        }
    }
}

internal sealed class ReadOnlyGraph : HttpClientHandler {
    internal ReadOnlyGraph(){AllowAutoRedirect=false; UseCookies=false;}
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct) {
        var uri=request.RequestUri!;
        if(uri.Scheme!="https"||uri.Host!="graph.microsoft.com"||uri.Port!=443||!uri.AbsolutePath.StartsWith("/v1.0/"))
            throw new InvalidOperationException("Unexpected mailbox service");
        if(request.Method!=HttpMethod.Get){
            if(request.Method!=HttpMethod.Post||uri.AbsolutePath!="/v1.0/$batch")throw new InvalidOperationException("Only reads");
            using var obj=JsonDocument.Parse(await request.Content!.ReadAsByteArrayAsync(ct));
            foreach(var r in obj.RootElement.GetProperty("requests").EnumerateArray())
                if(r.GetProperty("method").GetString()!="GET"||!r.GetProperty("url").GetString()!.StartsWith("/me/mailFolders/"))throw new InvalidOperationException("Only folder reads");
        }
        return await base.SendAsync(request,ct);
    }
}

internal sealed class Inbox : IDisposable {
    readonly Identity identity=new(Env.Store);
    readonly HttpClient client=new(new ReadOnlyGraph()){Timeout=TimeSpan.FromSeconds(35),MaxResponseContentBufferSize=64000000};
    internal Task<GraphMailbox> Box(Choice choice,CancellationToken ct)=>Box(choice.Mailbox,ct);
    async Task<GraphMailbox> Box(int i,CancellationToken ct){
        var account=identity.Profiles.Accounts[i];
        return new GraphMailbox(client,await identity.Access(account.Id,ct),ct,account.Id);
    }
    static readonly string[] Known=(Environment.GetEnvironmentVariable("LETTER_CHECK_SENDERS")??"")
        .Split(';',StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries);
    static string Brand(Item m){
        if(Env.Target(m.Subject))return "Selected sender";
        var s=m.From.Name+" "+m.From.Address;
        return Known.FirstOrDefault(k=>s.Contains(k,StringComparison.OrdinalIgnoreCase))??"other";
    }
    static bool Sensitive(Item m)=>Regex.IsMatch(m.Subject,@"(security|sign.in|passwor|account|activit. inhab|alert|verification|receipt|verify|confirm|order|code |commande|paiement|bill|livraison|invoic|transaction|money|relevé|order|payment|purchase|refund|facture|reset|password|accès|authent|e-transfer|two.factor|connexion|voucher|security|acces|pin\b|acquit|vérif|confid|identit|sécurité)",RegexOptions.IgnoreCase);
    public async Task Inventory(CancellationToken ct){
        if(Env.Subject.Length==0 && Known.Length==0)throw new InvalidOperationException("Set the local comparison filters first.");
        var choices=new List<Choice>();
        var prefs=Env.Prefs;
        Console.WriteLine("Connected profiles "+identity.Profiles.Accounts.Length+"; tunnel "+(ExpressVpn.Active()!=null));
        foreach(var name in new[]{"theme","singleLine","privatePictures","layout","size","serif"})
            if(prefs.TryGetProperty(name,out var setting))Console.WriteLine(name+" = "+setting.ToString());
        for(int i=0;i<identity.Profiles.Accounts.Length;i++){
            var box=await Box(i,ct);
            var folder=(await box.Folders()).Single(x=>x.Role=="inbox");
            var items=(await box.Messages(folder.Id,"",null)).Items.ToList();
            if(Env.Subject.Length!=0 && !items.Any(m=>Env.Target(m.Subject))){
                var exact=(await box.Messages(folder.Id,Env.Subject,null)).Items;
                items.AddRange(exact.Where(m=>Env.Target(m.Subject)));
            }
            var candidates=items.Where(m=>m.Folder==folder.Id && !m.IsDraft && (Env.Target(m.Subject) || !Sensitive(m) && Brand(m)!="other")).DistinctBy(m=>m.Id);
            foreach(var m in candidates){
                string brand=Brand(m);
                var item=m with {From=new Contact(brand,""),To=[],Subject="",Preview=""};
                choices.Add(new Choice(Env.Key(m.Id),brand,i,item));
                Console.WriteLine($"{choices.Count-1}  {(Env.Target(m.Subject)?"EXACT":"")} {brand}  read={m.Read}  hasFiles={m.HasFiles}  previewLen={m.Preview.Length}");
            }
            if(items.Any(m=>Env.Target(m.Subject)))break;
        }
        Env.Session.Save("choices",choices.ToArray());
    }

    internal async Task Candidates(CancellationToken ct){
        var options=Env.Session.Load<Choice[]>("choices")!;
        if(options.Length==0)return;
        var box=await Box(options[0],ct);
        var items=(await box.Messages(options[0].Item.Folder,"",null)).Items;
        foreach(var (c,k) in options.Select((entry,n)=>(entry,n))){
           if(!c.Item.Read)continue;
           var m=items.FirstOrDefault(m=>m.Id==c.Item.Id);
           if(m==null)continue;
           string s=m.Subject;
           if(Env.Target(s)){
              Console.WriteLine($"{k} Subject matched, length={s.Length}");
           } else {
              string filtered=Regex.Replace(s,@"https?\S+|\S+@\S+|\d{3,}|\b[A-Z0-9]{6,}\b","…");
              foreach(var a in identity.Profiles.Accounts.SelectMany(a=>a.Name.Split(' ')).Where(s=>s.Length>1))
                   filtered=filtered.Replace(a,"…",StringComparison.OrdinalIgnoreCase);
              if(Sensitive(m))filtered="omitted";
              Console.WriteLine($"{k} {c.Brand} {filtered[..Math.Min(filtered.Length,86)]}");
           }
        }
    }
    internal async Task Fetch(int[] picks, CancellationToken ct){
        var all=Env.Session.Load<Choice[]>("choices")!;
        foreach(int k in picks){
           var c=all[k];
           if(c.Item.IsDraft||!c.Item.Read||c.Brand=="other")throw new InvalidOperationException();
           var box=await Box(c,ct);
           var original=await box.Read(c.Item.Id);
           if(original.Item.Folder!=c.Item.Folder || original.Item.Id!=c.Item.Id || !original.Item.Read || Sensitive(original.Item)) throw new InvalidOperationException("Changed selection");
           var own=identity.Profiles.Accounts[c.Mailbox];
           var remove=original.Item.To.SelectMany(a=>new[]{a.Address,a.Name}).Concat([own.Address,own.Name])
             .Where(x=>x.Length>=3&&!x.Contains("<")&&!x.Contains(">")).Distinct().ToArray();
           var item=original.Item with{ From=new Contact(c.Brand,""),Id="note-"+k,Folder="inbox",To=[],Preview=""};
           var offline=original with { Item=item, WebLink="", Files=[], Cc=[], ReplyTo=[]};
           Env.Session.Save("body-"+k,offline);
           Env.Session.Save("redact-"+k,remove);
           string src=original.Html??"";
           var img=Regex.Matches(src,@"<img\b[^>]*>",RegexOptions.IgnoreCase);
           Console.WriteLine($"#{k} {c.Brand} body={src.Length} tables={Regex.Matches(src,@"<table\b",RegexOptions.IgnoreCase).Count} images={img.Count} cids={offline.InlineImages.Count} styles={Regex.Matches(src,@"<style\b",RegexOptions.IgnoreCase).Count}");
           if(Env.Target(original.Item.Subject)){
              foreach(Match x in img.Take(12)){
                 var m=Regex.Match(x.Value,@"\bsrc\s*=\s*[""']([^'""]+)[""']",RegexOptions.IgnoreCase);
                 var host=Uri.TryCreate(m.Groups[1].Value,UriKind.Absolute,out var u)?u.DnsSafeHost:"";
                 host=host==Env.PosterHost?"poster":host==Env.IconHost?"icon":"other";
                 var w=Regex.Match(x.Value,@"\bwidth\s*=\s*[""']?([0-9%]+)",RegexOptions.IgnoreCase).Groups[1].Value;
                 Console.WriteLine($" img {host} width {w} target={Regex.IsMatch(x.Value,@"video|poster|thumb|stream",RegexOptions.IgnoreCase)}");
              }
           }
        }
    }
    public void Dispose()=>client.Dispose();
}
internal static class Runner {
    [STAThread] static int Main(string[] args){
        try{
            Env.Verify();
            using var ct=new CancellationTokenSource(TimeSpan.FromMinutes(6));
            if(args is ["qt",var style,var variant,..]){
                Adapter.Preview(style,variant,args.Skip(3).Select(int.Parse).ToArray(),ct.Token).GetAwaiter().GetResult();return 0;
            }
            if(args is ["purge"]){Adapter.Clear();return 0;}
            if(args is ["inspect"]){
                using var inbox=new Inbox();
                inbox.Inventory(ct.Token).GetAwaiter().GetResult();
                return 0;
            }
            if(args is ["view",var option,var theme,..] && (theme is "dark" or "light" or "compact-dark" or "compact-light")&& (option=="cached"|| option=="vpn" && theme=="dark")){
                Application.SetHighDpiMode(HighDpiMode.DpiUnaware);
                Application.EnableVisualStyles();
                using var form=new Reader(args.Skip(3).Select(int.Parse).ToArray(),theme,option=="vpn",ct.Token);
                Application.Run(form);
                for(int i=0;i<20&&Directory.Exists(form.Scratch);i++){
                    try{
                        if(Path.GetDirectoryName(form.Scratch)!=Env.Temp||!Path.GetFileName(form.Scratch).StartsWith("wv-")||
                           (File.GetAttributes(form.Scratch)&FileAttributes.ReparsePoint)!=0)break;
                        Directory.Delete(form.Scratch,true);
                    }catch(IOException){Thread.Sleep(300);}
                    catch(UnauthorizedAccessException){Thread.Sleep(300);}
                }
                if(Directory.Exists(form.Scratch))Console.WriteLine("Temporary browser profile still closing");
                return form.Result;
            }
            using var accounts=new Inbox();
            if(args is ["list"]){accounts.Candidates(ct.Token).GetAwaiter().GetResult();return 0;}
            if(args is ["read",..]){
                accounts.Fetch(args.Skip(1).Select(int.Parse).ToArray(),ct.Token).GetAwaiter().GetResult();return 0;
            }
            return 2;
        } catch(Exception e){return Failure(e);}
    }
    internal static int Failure(Exception e){
        Console.Error.WriteLine(string.Join(" > ",new StackTrace(e,true).GetFrames()?.Where(f=>f.GetFileName()?.Contains("inbox-check")==true).Select(f=>Path.GetFileName(f.GetFileName())+"#"+f.GetFileLineNumber())??[]));
        Console.Error.WriteLine(e is GraphError g?"Mailbox request status "+g.Status:
          e is LetterException l?"Letter reported "+l.Code:
          e.GetType().Name+" "+new System.Diagnostics.StackTrace(e,true).GetFrames()?.FirstOrDefault(x=>x.GetFileName()!=null)?.GetFileLineNumber());
        return 1;
    }
}
