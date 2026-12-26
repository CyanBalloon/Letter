using System.Diagnostics;
using System.Drawing.Imaging;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace Letter;
internal sealed record ImageStatus(int Requested,int Available,int Embedded,bool? Poster,bool? Profile);
internal sealed record Snapshot(int Id,string Brand,int Width,int Height,int Text,int Elements,int TableCount,
    int PixelsWide,int Inline,ImageStatus Images,string Theme,int Zoom);
internal sealed class Reader : Form {
    const string Origin="https://letter.local/";
    const string Home=Origin+"index.html";
    const string Csp="default-src 'none'; script-src 'self'; style-src 'self' 'unsafe-inline'; font-src 'self'; img-src 'self' data:; frame-src 'self' about:; base-uri 'none'; form-action 'none'; frame-ancestors 'none'; object-src 'none'";
    readonly WebView2 view=new() { Dock=DockStyle.Fill,DefaultBackgroundColor=Color.FromArgb(29,32,29) };
    CoreWebView2 Web=>view.CoreWebView2;
    readonly int[] picks;
    readonly LetterBody[] bodies;
    readonly string theme;
    bool compact=>theme.StartsWith("compact-");
    readonly Pictures pictures;
    readonly CancellationToken ct;
    readonly string scratch;
    readonly List<Snapshot> report=new();
    readonly Dictionary<int,ImageStatus> status=new();
    readonly Dictionary<string,string> files=typeof(Identity).Assembly.GetManifestResourceNames()
        .Where(s=>s.StartsWith("ui/")).ToDictionary(s=>Origin+s[3..].Replace('\\','/'),s=>s,StringComparer.Ordinal);
    int external=0, resourceCount=0, attempts=0, reading=-1;
    bool downloading=false;
    Exception? fault;
    internal int Result=1;
    internal string Scratch=>scratch;
    static string Encode(object? v)=>JsonSerializer.Serialize(v,Wire.Json);
    static string Script(string name)=>File.ReadAllText(Path.Combine(Env.Repo,"prototypes","inbox-check",name+".js"));
    protected override bool ShowWithoutActivation=>true;
    internal Reader(int[] picks,string theme,bool live,CancellationToken ct) {
        this.picks=picks;
        this.theme=theme;
        this.ct=ct;
        this.pictures=new Pictures(live);
        scratch=Path.Combine(Env.Temp,"wv-"+Guid.NewGuid().ToString("N"));
        bodies=picks.Select(k=>Env.Session.Load<LetterBody>("body-"+k)!).ToArray();
        if(bodies.Any(b=>b==null||b.Item.From.Name=="other"))throw new InvalidDataException();
        Text="Letter reader check";
        ShowInTaskbar=false;FormBorderStyle=FormBorderStyle.None;
        StartPosition=FormStartPosition.Manual;Location=new Point(-8000,-8000);
        ClientSize=compact?new Size(1200,800):new Size(1440,900); Opacity=0;
        Controls.Add(view);
        Shown+=async (_,_)=>{
            try{await Run();Result=0;}
            catch(Exception ex){Result=Runner.Failure(ex);}
            finally{view.Dispose();Close();}
        };
    }
    object Boot(){
        var active=new {account="preview",folder="inbox"};
        var prefs=new{theme=theme.Split('-')[^1],privatePictures=true,size=24,serif=true,singleLine=true,layout="side",
            listFraction=compact?400.0/964:535.0/1181,markRead=false,addresses=false,showCounts=false,
            pins=new[]{active},last=active,accounts=new {preview=new{alias="Personal",expanded=true,folderNames=new{},signatures=Array.Empty<object>(),defaultSignature=""}},drafts=new{}};
        return new {accounts=new[]{new Account("preview","local@example.invalid","Personal")},clientId="",prefs,version=typeof(Identity).Assembly.GetName().Version!.ToString(3)};
    }
    async void Receive(object? _, CoreWebView2WebMessageReceivedEventArgs e){
        try {
            if(e.Source!=Home)throw new InvalidOperationException("Wrong frame");
            var req=JsonSerializer.Deserialize<RpcRequest>(e.WebMessageAsJson,Wire.Json)!;
            object data=true;
            switch(req.Method){
                case "boot":data=Boot();break;
                case "folders":data=new[]{new Folder("inbox","Inbox","inbox",0,0),new Folder("archive","Archive","archive",0,0),new Folder("sent","Sent Items","sentitems",0,0),new Folder("drafts","Drafts","drafts",0,0),new Folder("junk","Junk Email","junkemail",0,0),new Folder("trash","Deleted Items","deleteditems",0,0)};break;
                case "messages":data=new Page(bodies.Select(b=>b.Item).ToArray(),null);break;
                case "messagePins":data=new PinPage([],[],[],false);break;
                case "checkForUpdates":data=new{};break;
                case "read":
                    reading=Array.FindIndex(bodies,b=>b.Item.Id==req.Args.GetProperty("id").GetString());
                    if(reading<0) throw new InvalidOperationException();
                    data=bodies[reading];break;
                case "pictures":
                    int row=reading;
                    if(row<0||downloading)throw new InvalidOperationException("Bad picture state");
                    var urls=req.Args.GetProperty("urls").Deserialize<string[]>()!;
                    if(urls.Length>20)throw new InvalidDataException();
                    downloading=true;
                    var result=await pictures.Download(urls,ct);
                    var poster=urls.FirstOrDefault(u=>Uri.TryCreate(u,UriKind.Absolute,out var x)&&x.Host.Equals(Env.PosterHost,StringComparison.OrdinalIgnoreCase));
                    var icon=urls.FirstOrDefault(u=>Uri.TryCreate(u,UriKind.Absolute,out var x)&&x.Host.Equals(Env.IconHost,StringComparison.OrdinalIgnoreCase));
                    status[row]=new ImageStatus(urls.Length,result.Images.Count,bodies[row].InlineImages.Count,
                        poster==null?null:result.Images.ContainsKey(poster),icon==null?null:result.Images.ContainsKey(icon));
                    data=result.Images;downloading=false;break;
                case "ready":case "theme":case "save":case "cancelPictures":break; // Local no-ops.
                default:attempts++;throw new InvalidOperationException("An unapproved command was rejected");
            }
            Web.PostWebMessageAsJson(Encode(new{id=req.Id,ok=true,data}));
        }catch(Exception ex){fault=ex;downloading=false;}
    }
    void Serve(object? _,CoreWebView2WebResourceRequestedEventArgs e){
        var browser=Web.Environment;
        if(e.Request.Method!="GET"||!files.TryGetValue(e.Request.Uri,out var file)){
            if(e.Request.Uri.StartsWith("http")&&!e.Request.Uri.StartsWith(Origin))external++;
            e.Response=browser.CreateWebResourceResponse(null,403,"Local content only","");return;
        }
        string mime=Path.GetExtension(file) switch {
            ".html"=>"text/html; charset=utf-8",".css"=>"text/css; charset=utf-8",".js"=>"text/javascript; charset=utf-8",
            ".woff2"=>"font/woff2",".svg"=>"image/svg+xml",_=>"application/octet-stream"};
        resourceCount++;
        e.Response=browser.CreateWebResourceResponse(typeof(Identity).Assembly.GetManifestResourceStream(file),200,"OK",
            $"Content-Type: {mime}\r\nContent-Security-Policy: {Csp}\r\nX-Content-Type-Options: nosniff\r\nCache-Control: no-store");
    }
    async Task<T> Js<T>(string script){
        if(fault!=null)throw fault;
        var res=await Web.ExecuteScriptWithResultAsync(script);
        if(!res.Succeeded){
            var err=res.Exception;
            Console.WriteLine($"Page error at line {err.LineNumber} col {err.ColumnNumber}, {Regex.Match(err.Name??"", @"^[A-Za-z]*Error$").Value}");
            throw new InvalidOperationException("Script error");
        }
        var s=res.ResultAsJson;
        return JsonSerializer.Deserialize<T>(s,new JsonSerializerOptions(Wire.Json){ MaxDepth=192 })!;
    }
    async Task Wait(Func<Task<bool>> predicate,int ms=15000) {
        var start=Stopwatch.StartNew();
        do{if(fault!=null)throw fault;if(await predicate())return;await Task.Delay(60,ct);}while(start.ElapsedMilliseconds<ms);
        var debug=await Js<JsonElement>("({ready:document.readyState,rows:document.querySelectorAll('.row-open').length, frames:document.querySelectorAll('iframe').length, errors:document.querySelectorAll('.alert').length})");
        Console.WriteLine($"Stage timeout {debug}; reading {reading}");
        throw new TimeoutException();
    }
    async Task<Bitmap> GrabView(){
        using var stream=new MemoryStream();
        await Web.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png,stream);
        stream.Position=0;
        using var image=new Bitmap(stream);
        if(image.Size!=ClientSize)throw new InvalidDataException($"Invalid capture dimensions");
        return new Bitmap(image);
    }
    async Task Run(){
        var options=new CoreWebView2EnvironmentOptions("--disable-background-networking --disable-component-update --no-first-run --disable-sync --disable-quic --host-resolver-rules=\"MAP * ~NOTFOUND\" --disable-renderer-backgrounding --disable-background-timer-throttling --disable-backgrounding-occluded-windows");
        var env=await CoreWebView2Environment.CreateAsync(null,scratch,options);
        await view.EnsureCoreWebView2Async(env);
        Web.Settings.AreDevToolsEnabled=false;
        Web.Settings.AreHostObjectsAllowed=false;Web.Settings.IsGeneralAutofillEnabled=false;
        Web.Settings.IsPasswordAutosaveEnabled=false;
        Web.Settings.IsStatusBarEnabled=false;Web.Settings.AreDefaultContextMenusEnabled=false;
        Web.NewWindowRequested+=(_,a)=>a.Handled=true;
        Web.PermissionRequested+=(_,a)=>a.State=CoreWebView2PermissionState.Deny;
        Web.DownloadStarting+=(_,a)=>a.Cancel=true;
        Web.NavigationStarting+=(_,a)=>a.Cancel=a.Uri!=Home;
        Web.FrameNavigationStarting+=(_,a)=>a.Cancel=a.Uri is not ("about:srcdoc" or "about:blank");
        Web.AddWebResourceRequestedFilter("*",CoreWebView2WebResourceContext.All,CoreWebView2WebResourceRequestSourceKinds.All);
        Web.WebResourceRequested+=Serve;Web.WebMessageReceived+=Receive;
        Web.Navigate(Home);
        await Wait(()=>Js<bool>("document.querySelectorAll('.message-list .row-open').length==="+picks.Length));
        Console.WriteLine($"Letter UI {typeof(Identity).Assembly.GetName().Version!.ToString(3)}, WebView2 {env.BrowserVersionString}; resources {resourceCount}");
        for(int n=0;n<picks.Length;n++){
            int k=picks[n];
            await Js<bool>($"(()=>{{document.querySelectorAll('.message-list .row-open')[{n}].click();return true}})()");
            await Wait(async ()=>reading==n && await Js<bool>("!!document.querySelector('iframe')?.contentDocument?.body?.textContent?.trim()"));
            await Task.Delay(550,ct);
            await Wait(async ()=>!downloading && await Js<bool>("Array.from(document.querySelector('iframe').contentDocument.images).every(i=>i.complete)"),50000);
            await Task.Delay(220,ct);
            await Collect(n,k);
        }
        Console.WriteLine($"Requests rejected by network filter {external}, invalid mailbox commands {attempts}");
        if(fault!=null)throw fault;
        if(attempts!=0)throw new InvalidOperationException();
        File.WriteAllText(Path.Combine(Env.Out,theme+"-source.json"),Encode(new{theme,version=typeof(Identity).Assembly.GetName().Version!.ToString(3),engine=env.BrowserVersionString,external,attempts,items=report}));
    }

    async Task Collect(int row,int k) {
        var names=Env.Session.Load<string[]>("redact-"+k)??[];
        int replacements=await Js<int>("("+Script("privacy")+")("+Encode(names)+")");
        await Task.Delay(170,ct);
        var result=await Js<JsonElement>("("+Script("transfer")+")()");
        if(result.ValueKind!=JsonValueKind.Object || !result.TryGetProperty("nodes",out var nodes))throw new InvalidDataException("Transfer failed");
        var mode=theme+"-"+k;
        Env.Session.Save("layer-"+mode,result.GetRawText());
        int Get(string field)=>result.GetProperty(field).GetInt32();
        int width=Get("width"),height=Get("height");
        if(width<240||width>850||height<10||height>40000)throw new InvalidDataException("Unexpected body");
        status.TryGetValue(row,out var state); state??=new ImageStatus(0,0,0,null,null);
        report.Add(new Snapshot(k,bodies[row].Item.From.Name,width,height,Get("words"),Get("elements"),Get("tables"),Get("visibleWidth"),Get("rasterCount"),state,theme,Get("zoom")));
        Console.WriteLine("Case "+k+" protected="+replacements+" "+Encode(report[^1]));
        using(var window=await GrabView()){
            window.Save(Path.Combine(Env.Out,mode+"-current-window.png"),ImageFormat.Png);
        }
        int left=0;
        using var body=new Bitmap(width,height,PixelFormat.Format32bppArgb);
        using var surface=Graphics.FromImage(body);
        surface.CompositingMode=System.Drawing.Drawing2D.CompositingMode.SourceCopy;
        while(left<height) {
            var scrolled=await Js<bool>("(()=>{const s=document.querySelector('#reading-pane .content-scroll'),r=document.querySelector('iframe').getBoundingClientRect();s.scrollTop+=Math.round(r.top-s.getBoundingClientRect().top)+"+left+"-2;return true})()");
            if(!scrolled)throw new InvalidOperationException("No viewport");
            await Task.Delay(130,ct);
            var b=await Js<int[]>("(()=>{const r=document.querySelector('iframe').getBoundingClientRect();return [Math.round(r.x),Math.round(r.y),Math.round(r.height)]})()");
            if(b[2]!=height||b[0]<0||b[0]+width>ClientSize.Width)throw new InvalidDataException("Content reflowed during capture");
            int top=b[1]+left;
            int count=Math.Min(height-left,ClientSize.Height-1-top);
            if(top<56||count<1)throw new InvalidOperationException("Scroll stalled");
            using(var shot=await GrabView()) {
                using var band=shot.Clone(new Rectangle(b[0],top,width,count),PixelFormat.Format32bppArgb);
                surface.DrawImageUnscaled(band,0,left);
            }
            left+=count;
        }
        body.Save(Path.Combine(Env.Out,mode+"-current.png"),ImageFormat.Png);
        await Js<bool>("(()=>{document.querySelector('#reading-pane .content-scroll').scrollTop=0;return true})()");
    }
}
