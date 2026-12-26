using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Letter;
using Microsoft.Web.WebView2.Core;

namespace LetterChecks;

internal static partial class Tests
{
    static int assertions;
    static void Check(bool value, string description)
    {
        if (!value) throw new Exception("FAIL: " + description);
        assertions++;
    }

    [STAThread]
    static int Main(string[] args)
    {
        if (args.Length == 2 && args[0] == "--reopen-test" && Guid.TryParse(args[1], out var key))
        {
            using var other = new InstanceSignal(@"Local\LetterTest." + key);
            return other.First ? 2 : 0;
        }
        try
        {
            TestUpdates();
            if (args is ["--updates"])
            {
                Console.WriteLine($"PASS - {assertions} checks for updates, rollback and error reporting.");
                return 0;
            }
            TestMailbox().GetAwaiter().GetResult();
            TestPictures().GetAwaiter().GetResult();
            TestNative();
            Console.WriteLine($"PASS - {assertions} checks covering Microsoft Graph, storage and the Windows shell.");
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error);
            return 1;
        }
    }

    static async Task TestMailbox()
    {
        var server = new MockOutlook();
        using var http = new HttpClient(server);
        var mailbox = new GraphMailbox(http, "test-mailbox", CancellationToken.None);
        var personal = new GraphMailbox(http, "personal", CancellationToken.None);
        var profile = await mailbox.Profile();
        Check(profile.Address == "test@example.invalid", "own Outlook profile");
        var folders = await mailbox.Folders();
        Check(folders.First().Id == "In+Box" && folders.First().Role == "inbox", "inbox from special lookup");
        Check(folders.Single(f=>f.Role=="archive").Id == "Arch=" && folders.Single(f=>f.Role=="archive").Name=="Archiv", "localized one-click archive");
        Check(folders.Single(f=>f.Name=="Archive").Role=="folder","custom folder called Archive is separate");
        Check(folders.Single(f=>f.Id=="nested").Depth==1,"nested folder");
        Check(folders.Single(f=>f.Id=="outbox").Role=="system" && !folders.Any(f=>f.Id=="syncissues"),"visible built-ins stay separate and hidden folders stay hidden");
        Check((await mailbox.Messages("In+Box","",null)).Items.Single().Folder=="In+Box","folder scoped list excludes other folder messages");
        Check((await mailbox.Read("constant")).Text=="Hi there","read body");
        var formatted=await mailbox.Read("rich");
        Check(formatted.Html?.Contains("cid:Logo") == true && formatted.Text=="" && !formatted.MissingFiles,"received original HTML");
        Check(formatted.InlineImages["logo"]=="data:image/png;base64,SGk=" && formatted.Files.Length==0,"inline content when hasAttachments is false");
        var pinned=await mailbox.MessagePins("In+Box",["constant","gone","otherPlace","constant"],true);
        Check(pinned.Saved.Single().Id=="constant" && pinned.Missing.SequenceEqual(["gone","otherPlace"]) && !pinned.Partial, "pin lookup verifies IDs and folder");
        Check(pinned.Outlook?.Single().Id=="from-outlook" && !pinned.Outlook.Single().Flagged, "Exchange pin date is distinct from a flag");
        Check(server.ValidPinLookup && server.PinBatches==1, "scoped immutable pin queries");
        server.ExactPins=true;
        var exact=await mailbox.MessagePins("In+Box",[],true);
        Check(exact.Outlook?.Single().Id=="exact" && server.Query.Contains("0x0F01"),"alternate pin hint query if time comparisons are unsupported");
        server.ExactPins=false;
        server.RejectPins=true;
        var local=await mailbox.MessagePins("In+Box",Enumerable.Range(0,23).Select(i=>"pin-"+i).ToArray(),true);
        Check(server.PinBatches==3 && local.Outlook==null && local.Saved.Length==23,"older pins survive unsupported property and use batches of 20");
        server.RejectPins=false;
        var result = await mailbox.Move("constant","In+Box","Arch=");
        Check(result.Id=="constant" && result.Folder=="Arch=" && server.Position=="Arch=","move to server archive by immutable ID");
        Check((await mailbox.Messages("Arch=","",null)).Items.Length==1, "visible in Archive after move");
        Check((await mailbox.Messages("In+Box","",null)).Items.Length==0, "removed from Inbox after move");
        Check((await personal.Messages("In+Box","",null)).Items.Length==1, "second mailbox untouched despite identical IDs");

        server.Position = "In+Box";
        Check((await mailbox.Messages("In+Box","",null)).Items.Length==1,"Outlook restored message");
        server.Position = "Arch=";
        Check((await mailbox.Messages("In+Box","",null)).Items.Length==0 && (await mailbox.Messages("Arch=","",null)).Items.Length==1,
            "Outlook archive reflected on refresh");
        await mailbox.Move("constant","Arch=","In+Box");
        Check(server.Position=="In+Box","restore from Letter");
        server.LoseResponse = true;
        int moves=server.Moves;
        var verified=await mailbox.Move("constant","In+Box","Arch=");
        Check(verified.Folder=="Arch=" && server.Moves==moves+1,"lost response resolved without replay");
        server.Position = "another";
        try { await mailbox.Move("constant","In+Box","Arch="); throw new Exception("Failed to reject conflict"); }
        catch (LetterException ex) { Check(ex.Code=="conflict" && server.Position=="another","no clobber after external move"); }
        foreach (var url in new[]{"https://attacker.invalid/v1.0/me/messages","https://graph.microsoft.com/v1.0/me/mailFolders/wrong/messages?$skip=50"})
        {
            try { await mailbox.Messages("In+Box","",url); throw new Exception("Invalid cursor accepted"); }
            catch(LetterException){Check(true,"cursor isolated");}
        }
        var cursors=new MessageCursors();
        GraphMailbox Session(string account)=>new(http,"test-mailbox",CancellationToken.None,account,cursors);
        server.Position="In+Box";
        server.NextLink="https://graph.microsoft.com/v1.0/me/mailfolders('In%2BBox')/messages?$top=50&$skiptoken=a%2Bb%2Fz%3D%3D";
        var firstPage=await Session("work").Messages("In+Box","",null);
        Check(firstPage.Next?.Length==32 && !firstPage.Next.Contains("http"),"page link stays in desktop memory");
        foreach(var (accountId,folderId,search) in new[]{("other","In+Box",""),("work","Arch=",""),("work","In+Box","different")})
        {
            try { await Session(accountId).Messages(folderId,search,firstPage.Next);throw new Exception("Cross-scope page link accepted"); }
            catch(LetterException ex){Check(ex.Code=="pageExpired","cursor scoped to account, folder and search");}
        }
        server.NextLink=null;
        var secondPage=await Session("work").Messages("In+Box","",firstPage.Next);
        Check(server.Query=="?$top=50&$skiptoken=a%2Bb%2Fz%3D%3D" && server.LastPath=="/me/mailfolders('In+Box')/messages","service nextLink followed unmodified across requests");
        Check(secondPage.Next==null && secondPage.Items.Single().Id=="older","next page excludes mail outside the original folder");
        server.NextLink="https://graph.microsoft.com/v1.0/me/mailFolders/In%2BBox/messages?$skip=50";
        var searchPage=await Session("work").Messages("In+Box","test",null);
        server.NextLink=null;
        _ = await Session("work").Messages("In+Box","test",searchPage.Next);
        Check(server.Query=="?$skip=50","retain numeric skip when supplied by Outlook");
        server.NextLink="https://graph.microsoft.com/v1.0/me/mailFolders/In%2BBox/messages?$skiptoken=expired";
        var expiring=await Session("work").Messages("In+Box","",null);
        server.NextLink=null;
        try { await Session("work").Messages("In+Box","",expiring.Next);throw new Exception("Expired link succeeded"); }
        catch(LetterException ex){Check(ex.Code=="pageExpired","an expired Graph page can be renewed with Retry");}
        server.NextLink="https://attacker.invalid/v1.0/me/messages";
        var badPage=await Session("work").Messages("In+Box","",null);
        server.NextLink=null;
        try { await Session("work").Messages("In+Box","",badPage.Next);throw new Exception("Page off Graph origin accepted"); }
        catch(LetterException){Check(true,"non-Graph page rejected before sending credentials");}
        cursors.Forget("work");
        try { await Session("work").Messages("In+Box","",firstPage.Next);throw new Exception("Page survived disconnect"); }
        catch(LetterException ex){Check(ex.Code=="pageExpired","disconnected account loses old pages");}
        _ = await mailbox.Messages("In+Box","design & build",null);
        Check(server.Query.Contains("$search=") && !server.Query.Contains("$orderby") && server.Query.Contains("%26"),"isolated search text");
        await mailbox.Update("constant",true,true);
        Check(server.Last?["isRead"]?.GetValue<bool>() == true && server.Last?["flag"]?["flagStatus"]?.ToString()=="flagged","read and flag");
        var example = new Outgoing("new",null,"Working","Hello\n\nA. Reed",["one@example.invalid"],["two@example.invalid"],[],
            [new Upload("notes.txt","text/plain","SGk=")]);
        await mailbox.Send(example);
        Check(server.LastPath.EndsWith("/me/sendMail") && server.Last?["saveToSentItems"]?.GetValue<bool>()==true,"send saves a copy");
        Check(server.Last?["message"]?["body"]?["content"]?.ToString()=="Hello\n\nA. Reed" &&
            server.Last?["message"]?["attachments"]?[0]?["contentBytes"]?.ToString()=="SGk=", "signature and attachment");
        foreach (var mode in new[]{"reply","replyAll","forward"})
        {
            await mailbox.Send(example with {Mode=mode,Original="constant"});
            Check(server.LastPath.EndsWith("/me/messages/constant/"+mode) && server.Last?["comment"]?.ToString()==example.Text, mode+" thread");
        }
        try { await mailbox.Send(example with { To=["bad"] }); throw new Exception("invalid address accepted"); }
        catch(LetterException){ Check(true,"invalid recipient blocked"); }
        server.FailSend=true;
        int sends=server.Sends;
        try { await mailbox.Send(example); throw new Exception("failed send reported success"); }
        catch(LetterException ex) { Check(ex.Code=="uncertain" && server.Sends==sends+1,"no duplicate send on network loss"); }
        Check(server.CorrectHeaders, "immutable identifiers, delegated account and formatted mail requested");
    }

    static async Task TestPictures()
    {
        foreach(string address in new[]{"127.0.0.1","192.168.0.1","169.254.0.1","0.0.0.0","10.0.0.1","172.16.4.8",
            "[::ffff:127.0.0.1]","[::1]","[fe80::1]","[fc00::1]","[2001:db8::1]","8.8.8.8","[2606:4700:4700::1111]",
            "localhost","printer","printer.local","test.localhost","test.onion","test.exit.","test.internal","test.home.arpa"})
            Check(!MailPictures.Allowed($"https://{address}/x"),"isolated picture destination "+address);
        await TestVpnPictures();
        const string root="https://pictures.example.invalid/";
        var transport=new MockPictures();
        using var http=new HttpClient(transport);
        var images=await MailPictures.Fetch(http,[root+"logo",root+"logo",root+"file",root+"big",root+"moved",
            "file:///C:/images","http://example.invalid/picture","https://intranet.local/pic","https://localhost/picture",
            "https://user@example.invalid/image","https://192.168.1.1/image","https://example.invalid:8080/"],CancellationToken.None);
        Check(images.Count==1 && images[root+"logo"].StartsWith("data:image/png;base64,"),"only approved raster content returned");
        Check(transport.Requests==4 && !transport.SentPrivateInfo,"no credentials or referrer and no requests to disallowed URLs");
    }

    static void TestNative()
    {
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        string dir=Path.GetFullPath(Path.Combine("artifacts","native-tests"));
        Directory.CreateDirectory(dir);
        var vault = new Vault(Path.Combine(dir,Guid.NewGuid().ToString("N")));
        vault.Save("test",new {display="private local draft"});
        var bytes=File.ReadAllBytes(Path.Combine(vault.Root,"test.bin"));
        Check(!Encoding.UTF8.GetString(bytes).Contains("private local draft"),"vault does not store plaintext");
        Check(vault.Load<JsonElement>("test").GetProperty("display").GetString()=="private local draft","protect and recover");
        using var pictureTransport=new MockPictures();
        using var window = new MainWindow(vault, installTray:false, startInTray:true,
            pictureClientFactory:()=>new HttpClient(pictureTransport,disposeHandler:false))
            {Opacity=0,ShowInTaskbar=false,ClientSize=new Size(1340,830)};
        var key=Guid.NewGuid();
        using var instance = new InstanceSignal(@"Local\LetterTest." + key);
        instance.Listen(window);
        Exception? failure=null;
        window.Shown+=async (_,_)=>{
            try
            {
                using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(20));
                async Task Wait(string script)
                {
                    while(!timeout.IsCancellationRequested)
                    {
                        if(window.View.CoreWebView2!=null && await window.View.ExecuteScriptAsync(script)=="true") return;
                        await Task.Delay(90);
                    }
                    string extra= window.View.CoreWebView2 is null ? "no webview" : await window.View.ExecuteScriptAsync("[location.href,document.title,document.body.innerText.slice(0,200)]");
                    throw new Exception("Windows UI did not become ready for " + script + ": " + extra);
                }
                async Task Click(string selector) => await window.View.ExecuteScriptAsync($"document.querySelector({JsonSerializer.Serialize(selector)}).click()");
                async Task Capture(string name)
                {
                    await Task.Delay(180);
                    using var image=File.Create(Path.Combine(dir,name+".png"));
                    await window.View.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png,image);
                }
                await Wait("document.querySelector('h1')?.innerText.trim()==='The first proof'");
                Check(!window.Visible && window.BackgroundRefresh,"tray-only startup loads the app without showing a window");
                window.ShowInTaskbar=false;
                window.OpenLetter();
                Check(window.View.CoreWebView2.Source=="https://letter.local/index.html","packaged WinForms shell loaded");
                await Wait("document.fonts.status==='loaded'");
                await Capture("reader");
                await Click(".theme-toggle");
                await Wait("document.documentElement.dataset.theme==='dark'");
                await Capture("dark");
                var former=window.ClientSize;
                window.ClientSize=new Size((int)(1510 * window.DeviceDpi / 96f), (int)(870 * window.DeviceDpi / 96f));
                await Wait("!!document.querySelector('.side-by-side .mail-row.current') && !!document.querySelector('.reader-page .letter-view')");
                Check(await window.View.ExecuteScriptAsync("document.querySelector('.reader-page').getBoundingClientRect().left > document.querySelector('.list-page').getBoundingClientRect().right")=="true","native reading pane is on the right");
                Check(await window.View.ExecuteScriptAsync("document.querySelector('.reader-tools .archive-button').title==='Archive (A)' && document.querySelector('.row-actions .message-pin').title==='Pin message (P)'")=="true","native shortcut tooltips in list and reader");
                await Capture("side-dark");
                await Click(".reader-window .icon");
                await Wait("!document.querySelector('.list-page') && !!document.querySelector('.reader-page')");
                await window.View.ExecuteScriptAsync("document.dispatchEvent(new KeyboardEvent('keydown',{key:'Escape'}))");
                await Wait("!!document.querySelector('.side-by-side .mail-row.current')");
                await window.View.ExecuteScriptAsync("document.dispatchEvent(new KeyboardEvent('keydown',{key:'j'}))");
                await Wait("document.querySelector('.reader-page h1')?.innerText.trim()==='Paper samples'");
                Check(await window.View.ExecuteScriptAsync("document.querySelector('.mail-row.current .row-title').innerText==='Paper samples'")=="true","native keyboard selection matches preview");
                await Click(".single-line-toggle");
                await Wait("!!document.querySelector('.single-line .mail-row.current')");
                Check(await window.View.ExecuteScriptAsync("""
                    (()=>{
                        const el=document.querySelector('.mail-row.current')
                        el.querySelector('.row-actions button').focus()
                        const row=el.getBoundingClientRect(), view=el.closest('.content-scroll')
                        const gutter=row.left-view.getBoundingClientRect().left-view.clientLeft
                        const first=el.querySelector('.row-author').getBoundingClientRect()
                        const last=el.querySelector('.row-actions button:last-child svg').getBoundingClientRect()
                        return Math.abs(view.clientWidth-row.width-2*gutter)<1 &&
                            Math.abs((first.left-row.left)-(row.right-last.right))<1 &&
                            el.querySelector('.row-title').getBoundingClientRect().right<el.querySelector('.row-actions').getBoundingClientRect().left
                    })()
                    """)=="true","native single-line rows balance outer margins, sender and action insets");
                await Capture("single-line-dark");
                await Click(".single-line-toggle");
                await Wait("!document.querySelector('.single-line')");
                Check(await window.View.ExecuteScriptAsync("""
                    (()=>{
                        const el=document.querySelector('.mail-row.unread')
                        el.querySelector('.row-actions button').focus()
                        const row=el.getBoundingClientRect()
                        const dot=el.querySelector('.unread-mark').getBoundingClientRect()
                        const archive=el.querySelector('.row-actions button:last-child svg').getBoundingClientRect()
                        const center=rect=>rect.top+rect.height/2
                        return Math.abs((dot.left-row.left)-(row.right-archive.right))<.1 &&
                            Math.abs(center(dot)-center(archive))<.1 &&
                            Math.abs(center(row)-center(el.querySelector('.row-title').getBoundingClientRect()))<.1
                    })()
                    """)=="true","native stacked preview balances the unread dot and archive action around the centered subject");
                await Capture("preview-unread-dark");
                await Click(".reader-tools .archive-button");
                await Wait("document.querySelector('.reader-page h1')?.innerText.trim()==='Client lunch'");
                Check(await window.View.ExecuteScriptAsync("document.querySelector('.mail-row.current .row-title').innerText==='Client lunch'")=="true","native archive selects the next message");
                await Click(".toast .inline");
                await Wait("document.querySelector('.message-list')?.innerText.includes('Paper samples') && document.querySelector('.toast')?.innerText.includes('undone')");
                await window.View.ExecuteScriptAsync("document.dispatchEvent(new KeyboardEvent('keydown',{key:'Delete'}))");
                await Wait("document.querySelector('.reader-page h1')?.innerText.trim()==='Site visit'");
                Check(await window.View.ExecuteScriptAsync("document.querySelector('.mail-row.current .row-title').innerText==='Site visit'")=="true","native Delete selects the next message");
                await Click(".toast .inline");
                await Wait("document.querySelector('.message-list')?.innerText.includes('Client lunch') && document.querySelector('.toast')?.innerText.includes('undone')");
                await Click(".row-open");
                await Wait("document.querySelector('.reader-page h1')?.innerText.trim()==='The first proof'");
                window.ClientSize=former;
                await Wait("!document.querySelector('.list-page') && !!document.querySelector('.reader-page')");
                Check(await window.View.ExecuteScriptAsync("document.querySelector('.reader-page h1').innerText.trim()==='The first proof'")=="true","returning to a narrower window keeps the message");
                await Click(".archive-button");
                await Wait("!!document.querySelector('.list-view') && !!document.querySelector('.toast')");
                await Click(".pins button:nth-child(2)");
                await Wait("document.querySelector('.message-list')?.innerText.includes('The first proof')");
                await Capture("archive");
                await window.View.ExecuteScriptAsync("Array.from(document.querySelectorAll('.row-open')).find(e=>e.innerText.includes('A new app connected')).click()");
                await Wait("document.querySelector('iframe')?.contentDocument?.querySelector('a.action')?.innerText==='Manage your apps'");
                Check(await window.View.ExecuteScriptAsync("document.querySelector('iframe').contentDocument.querySelector('a.action').getAttribute('href')==='#'")=="true","rich mail links isolated in native renderer");
                Check(pictureTransport.Requests==0,"sample mail stays offline");
                await window.View.ExecuteScriptAsync("""
                    window.imageEvents=[];
                    chrome.webview.addEventListener("message",({data})=>{
                        if(data.id===-42)window.imageEvents.push(data);
                    });
                    const url="https://pictures.example.invalid/logo";
                    chrome.webview.postMessage({id:-42,method:"pictures",args:{urls:[url,url,"http://example.invalid/ignore"]}});
                    """);
                await Wait("window.imageEvents?.length===2");
                Check(await window.View.ExecuteScriptAsync("""
                    imageEvents[0].picture.url==="https://pictures.example.invalid/logo" &&
                    imageEvents[0].picture.src.startsWith("data:image/png;base64,") &&
                    imageEvents[1].ok && Object.keys(imageEvents[1].data).length===0
                    """)=="true","the WebView receives image data before the final reply");
                Check(pictureTransport.Requests==1 && !pictureTransport.SentPrivateInfo,
                    "native picture command still filters duplicates and insecure URLs and sends no credentials");
                await Click(".message-pin");
                await Wait("document.querySelector('.message-pin')?.ariaPressed==='true'");
                await Capture("html-dark");
                await Click("[aria-label='Back to folder']");
                await Wait("document.querySelector('.day')?.innerText==='Pinned'");
                Check(await window.View.ExecuteScriptAsync("document.querySelector('.row-open').innerText.includes('A new app connected')")=="true","native pinned message rises above newest mail");
                await Click(".account-name");
                await Click(".custom-folders");
                await Wait("!!document.querySelector('.custom-children')");
                await Capture("pinned");
                await Click(".settings");
                await Wait("!!document.querySelector('dialog[open]')");
                await Click(".section-title .primary");
                await Wait("!!document.querySelector('.connect')");
                Check(await window.View.ExecuteScriptAsync("document.querySelector('.connect-actions button').disabled")=="true","invalid app ID prevented");
                await Capture("setup");
                var prefs=vault.Load<JsonElement>("settings");
                Check(prefs.GetProperty("theme").GetString()=="dark","native persisted theme from UI");
                Check(prefs.GetProperty("last").GetProperty("folder").GetString()=="archive","native persisted folder selection");
                var work=prefs.GetProperty("accounts").GetProperty("id:sample-work");
                Check(work.GetProperty("messagePins").GetProperty("id:archive").GetProperty("id:mail-11").GetBoolean(),"pin saved by account, folder and ID");
                Check(work.GetProperty("customOpen").GetBoolean() && work.GetProperty("expanded").GetBoolean(),"custom folder toggle persisted in native vault");
                Check(vault.Load<JsonElement>("sample").GetProperty("sample-work").GetProperty("mail")[0].GetProperty("item").GetProperty("folder").GetString()=="archive",
                    "sample archive persisted through bridge");
                Check(!File.Exists(Path.Combine(vault.Root,"profiles.bin")),"test never signed in to real mail");
                await Click("dialog .sheet-title button:last-child");
                await Wait("!document.querySelector('dialog')");
                Check(window.MenuEntries.SequenceEqual(["Open Letter","Compose","Refresh","Quit Letter"]),"tray actions");
                window.Close();
                Check(!window.IsDisposed && !window.Visible && window.BackgroundRefresh,"title bar close keeps app running");
                window.RefreshFromTray();
                Check(!window.Visible,"background refresh doesn't reopen the app");
                window.OpenLetter();
                Check(window.Visible && !window.BackgroundRefresh,"tray click restores app");
                window.WindowState=FormWindowState.Minimized;
                await Task.Delay(140);
                Check(!window.Visible && window.BackgroundRefresh,"minimize keeps app in tray");
                window.ComposeFromTray();
                await Wait("!!document.querySelector('.is-new')");
                Check(window.Visible && window.WindowState!=FormWindowState.Minimized,"compose restores and opens writer");
                await window.View.ExecuteScriptAsync("const editor=document.querySelector('.is-new textarea');Object.getOwnPropertyDescriptor(HTMLTextAreaElement.prototype,'value').set.call(editor,'Keep this draft');editor.dispatchEvent(new Event('input',{bubbles:true}))");
                await Wait("document.querySelector('.is-new textarea').value==='Keep this draft'");
                window.Close();
                using var duplicate=System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                    Environment.ProcessPath!, "--reopen-test "+key) { UseShellExecute=false, CreateNoWindow=true })!;
                await duplicate.WaitForExitAsync(timeout.Token);
                Check(duplicate.ExitCode==0,"second process found original instance");
                for(int i=0;!window.Visible && i<60;i++)await Task.Delay(30);
                await Wait("document.querySelector('.is-new textarea')?.value==='Keep this draft'");
                Check(window.Visible,"second launch restores the same writer and draft");

                // Reload only this isolated sample vault with fixed-width mail.
                // Exercise real WebView2 image decode, CSS and pane resizing.
                var demo=vault.Load<JsonNode>("sample")!;
                var report=demo["sample-work"]!["mail"]![0]!;
                using var logo=new Bitmap(120,104);
                using(var graphics=Graphics.FromImage(logo))graphics.Clear(Color.SeaGreen);
                using var logoBytes=new MemoryStream();
                logo.Save(logoBytes,System.Drawing.Imaging.ImageFormat.Png);
                report["inlineImages"]=new JsonObject { ["logo"]="data:image/png;base64,"+Convert.ToBase64String(logoBytes.ToArray()) };
                report["html"]="""
                    <html><head><style>
                    .mark { max-width:28px; border-radius:50%; margin-right:8px }
                    .tile { border-radius:42px; background:#edf1f6; padding:24px }
                    </style></head><body>
                    <table width="658" style="min-width:658px" cellspacing="0" cellpadding="0">
                    <tr><td><img class="mark" height="24" src="cid:logo">Weekly report</td></tr>
                    <tr><td><div class="tile">This week</div></td></tr>
                    <tr><td align="right" class="last">Sunday</td></tr></table>
                    </body></html>
                    """;
                vault.Save("sample",demo);
                window.ClientSize=new Size((int)(1510 * window.DeviceDpi / 96f), (int)(870 * window.DeviceDpi / 96f));
                window.View.CoreWebView2.Reload();
                await Wait("document.querySelector('.side-by-side .message-list')?.innerText.includes('The first proof')");
                await window.View.ExecuteScriptAsync("Array.from(document.querySelectorAll('.row-open')).find(e=>e.innerText.includes('The first proof')).click()");
                await Wait("document.querySelector('iframe')?.contentDocument?.querySelector('.mark')?.naturalWidth===120");
                const string reportDoc="document.querySelector('iframe').contentDocument";
                await Wait($"Number({reportDoc}.body.style.zoom)>0 && Number({reportDoc}.body.style.zoom)<1");
                Check(await window.View.ExecuteScriptAsync($"((d)=>d.querySelector('.mark').offsetHeight===24 && d.defaultView.getComputedStyle(d.querySelector('.tile')).borderTopLeftRadius==='42px')({reportDoc})")=="true","native HTML preserves logo height and card corners");
                Check(await window.View.ExecuteScriptAsync($"((d)=>d.documentElement.scrollWidth<=d.documentElement.clientWidth && d.querySelector('.last').getBoundingClientRect().right<=d.documentElement.clientWidth+1)({reportDoc})")=="true","native fixed-width newsletter fits across the pane");
                await window.View.ExecuteScriptAsync("document.dispatchEvent(new KeyboardEvent('keydown',{key:'Enter'}))");
                await Wait($"!document.querySelector('.list-page') && {reportDoc}.querySelector('.mark').getBoundingClientRect().height===24");
                Check(await window.View.ExecuteScriptAsync($"{reportDoc}.querySelector('.mark').getBoundingClientRect().width<=28")=="true","native full-page layout restores logo size");
            }
            catch(Exception ex) { failure=ex; }
            finally { window.QuitLetter(); }
        };
        Application.Run(window);
        Check(window.IsDisposed,"explicit quit releases hidden window");
        if(failure!=null) throw failure;
    }
}

internal sealed class MockPictures : HttpMessageHandler
{
    public int Requests;
    public bool SentPrivateInfo;
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
    {
        Interlocked.Increment(ref Requests);
        if(request.Headers.Authorization!=null || request.Headers.Contains("Cookie") || request.Headers.Referrer!=null)SentPrivateInfo=true;
        var reply=new HttpResponseMessage(HttpStatusCode.OK);
        reply.Content=request.RequestUri!.AbsolutePath switch
        {
            "/logo"=>new ByteArrayContent([137,80,78,71,13,10,26,10]),
            "/big"=>new ByteArrayContent(new byte[2*1024*1024+1]),
            _=> new StringContent("<html>No picture</html>")
        };
        if(request.RequestUri.AbsolutePath=="/moved")reply.StatusCode=HttpStatusCode.Moved;
        return Task.FromResult(reply);
    }
}

internal sealed class MockOutlook : HttpMessageHandler
{
    internal string? NextLink;
    internal bool CorrectHeaders=true, LoseResponse, FailSend, RejectPins, ExactPins, ValidPinLookup=true;
    internal int Moves, Sends, PinBatches;
    internal string Position="In+Box", LastPath="", Query="";
    internal JsonNode? Last;
    private static HttpResponseMessage Output(object data,HttpStatusCode code=HttpStatusCode.OK)
        => new(code){Content=new StringContent(JsonSerializer.Serialize(data), Encoding.UTF8,"application/json")};
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
    {
        var bearer=request.Headers.Authorization;
        string prefs=string.Join(",",request.Headers.GetValues("Prefer"));
        CorrectHeaders &= bearer?.Scheme=="Bearer" && bearer.Parameter is "test-mailbox" or "personal" &&
            prefs.Contains("IdType=\"ImmutableId\"") && prefs.Contains("body-content-type=\"html\"") &&
            request.RequestUri!.Host=="graph.microsoft.com";
        string pos=bearer!.Parameter=="personal"?"In+Box":Position;
        var path=LastPath=Uri.UnescapeDataString(request.RequestUri!.AbsolutePath)["/v1.0".Length..];
        Query=request.RequestUri.Query;
        Last=request.Content==null?null:JsonNode.Parse(await request.Content.ReadAsStringAsync(ct));
        var item=new {id="constant",parentFolderId=pos,subject="A proof",body=new {content="Hi there",contentType="text"}};
        if(path=="/me") return Output(new{mail="test@example.invalid",displayName="Test"});
        if(path=="/$batch")
        {
            if (Last!["requests"]![0]!["url"]!.ToString().Contains("/messages/"))
            {
                PinBatches++;
                var batch=Last!["requests"]!.AsArray();
                ValidPinLookup &= batch.Count <= 20;
                var rows=batch.Select(r=>{
                    string id=r!["id"]!.ToString(), route=Uri.UnescapeDataString(r["url"]!.ToString());
                    string message=route.Split('?')[0].Split('/').Last();
                    ValidPinLookup &= r["headers"]!["Prefer"]!.ToString()=="IdType=\"ImmutableId\"" && route.StartsWith("/me/mailFolders/In+Box/messages/") && r["method"]!.ToString()=="GET" && !route.Contains(",body,");
                    return new {id,status=message=="gone"?404:200,body=new{id=message,parentFolderId=message=="otherPlace"?"Arch=":pos}};
                });
                return Output(new {responses=rows});
            }
            var result=Last!["requests"]!.AsArray().Select(r=>{
                string id=r!["id"]!.ToString();
                return new {id,status=200,body=new{id=id=="archive"?"Arch=":id=="inbox"?"In+Box":id,displayName=id=="archive"?"Archiv":id,unreadItemCount=1,childFolderCount=0}};
            });
            return Output(new {responses=result});
        }
        if(path=="/me/mailFolders") return Output(new{value=new[]{new{id="custom",displayName="Archive",childFolderCount=1},new{id="outbox",displayName="Postausgang",childFolderCount=0}}});
        if(path.EndsWith("/childFolders"))return Output(new {value=new[]{new{id="nested",displayName="Saved"}}});
        if(path.EndsWith("/messages") && Query.Contains("$filter="))
        {
            if(RejectPins)return Output(new {},HttpStatusCode.BadRequest);
            if(ExactPins)
            {
                if (!Uri.UnescapeDataString(Query).Contains("p/value eq '4500-09-01T00:00:00Z'"))return Output(new{},HttpStatusCode.BadRequest);
                return Output(new{value=new[]{new{id="exact",parentFolderId=pos,singleValueExtendedProperties=new[]{new{id="SystemTime 0x0F01",value="4500-09-01T00:00:00Z"}}}}});
            }
            ValidPinLookup &= Query.Contains("$expand=") && Uri.UnescapeDataString(Query).Contains("SystemTime 0x0F02") &&
                Uri.UnescapeDataString(Query).Contains("p/value ge '4500-09-01T00:00:00Z'") && request.Method==HttpMethod.Get;
            object Pin(string id,string parentFolderId,string value) => new {id,parentFolderId,singleValueExtendedProperties=new[]{new{id="SystemTime 0xf02",value}}};
            return Output(new{value=new[]{Pin("from-outlook",pos,"4500-09-01T01:02:03Z"),Pin("normal",pos,"2024-01-01T00:00:00Z"),Pin("other","wrong","4500-09-01T00:00:01Z")}});
        }
        if(path.EndsWith("/messages") && request.Method==HttpMethod.Get)
        {
            if(Query=="?$skiptoken=expired")return Output(new{},HttpStatusCode.Gone);
            if(NextLink!=null) return Output(new Dictionary<string,object>{{"value",new[]{item}},{"@odata.nextLink",NextLink}});
            if(Query.Contains("$skiptoken=")) return Output(new{value=new[]{new{id="older",parentFolderId=pos},new{id="not-here",parentFolderId="Arch="}}});
            return Output(new{value=new[]{item}});
        }
        if(path.EndsWith("/move"))
        {
            Moves++;
            if(!path.Contains("/mailFolders/"+Position+"/messages/constant/")) return Output(new{},HttpStatusCode.NotFound);
            Position=Last!["destinationId"]!.ToString();
            if(LoseResponse){LoseResponse=false;throw new HttpRequestException("lost response");}
            return Output(new{id="constant",parentFolderId=Position},HttpStatusCode.Created);
        }
        if(path=="/me/messages/constant") return Output(item);
        if(path=="/me/messages/rich")return Output(new {id="rich",parentFolderId=pos,hasAttachments=false,body=new{contentType="HTML",content="<img src='cid:Logo'>"}});
        if(path=="/me/messages/rich/attachments")return Output(JsonNode.Parse("""{"value":[{"id":"part","@odata.type":"#microsoft.graph.fileAttachment","isInline":true,"size":2,"contentType":"image/png"}]}""")!);
        if(path=="/me/messages/rich/attachments/part")return Output(new {contentId="<Logo>",contentBytes="SGk="});
        if(path=="/me/sendMail"||path.StartsWith("/me/messages/constant/"))
        {
            Sends++;
            if(FailSend)throw new HttpRequestException("offline");
            return Output(new{},HttpStatusCode.Accepted);
        }
        throw new Exception("Unexpected mock request: "+path);
    }
}
