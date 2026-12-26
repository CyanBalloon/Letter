using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Microsoft.Identity.Client;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace Letter;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        // A single-file runtime still needs this exact image after startup.
        using var image = File.OpenRead(Environment.ProcessPath!);
        if (args.FirstOrDefault() == "--apply-update") { UpdateInstaller.Run(args); return; }
        ApplicationConfiguration.Initialize();
        using var instance = new InstanceSignal(@"Local\LetterDesktop.5BEFB108");
        if (!instance.First) return;

        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LetterMail");
        try
        {
            using var window = new MainWindow(new Vault(root), startInTray: args.Contains("--tray"));
            instance.Listen(window);
            Application.Run(window);
        }
        catch (Exception)
        {
            MessageBox.Show("Letter could not open its local files. Check access to the LetterMail folder in Local AppData and try again.",
                "Letter", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

}

internal sealed partial class MainWindow : Form
{
    private const string Origin = "https://letter.local/";
    private const string Home = Origin + "index.html";
    private const string Csp = "default-src 'none'; script-src 'self'; style-src 'self' 'unsafe-inline'; font-src 'self'; img-src 'self' data:; frame-src 'self' about:; base-uri 'none'; form-action 'none'; frame-ancestors 'none'; object-src 'none'";
    private readonly Vault vault;
    private readonly Identity identity;
    private readonly AppUpdates updates = new();
    private bool installing;
    private int mailWrites;
    private readonly MessageCursors cursors = new();
    private readonly Func<HttpClient>? testPictureClient;
    private CancellationTokenSource? pictureRequest;
    private readonly CancellationTokenSource life = new();
    private readonly HttpClient http = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
        { Timeout = TimeSpan.FromSeconds(30), MaxResponseContentBufferSize = 64 * 1024 * 1024 };
    internal readonly WebView2 View = new() { Dock = DockStyle.Fill, DefaultBackgroundColor = Color.FromArgb(252, 249, 243) };
    private CoreWebView2? browser;
    private readonly Dictionary<string,string> assets = typeof(MainWindow).Assembly.GetManifestResourceNames()
        .Where(n => n.StartsWith("ui/", StringComparison.Ordinal))
        .ToDictionary(n => Origin + n[3..].Replace('\\','/'), n => n, StringComparer.Ordinal);

    internal MainWindow(Vault store, bool installTray = true, bool startInTray = false, Func<HttpClient>? pictureClientFactory = null)
    {
        vault = store;
        if (pictureClientFactory == null) _ = Task.Run(PictureWorker.Prepare);
        testPictureClient = pictureClientFactory;
        identity = new Identity(vault);
        Text = "Letter";
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = View.DefaultBackgroundColor;
        var area = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0,0,1440,900);
        float scale = DeviceDpi / 96f;
        MinimumSize = new Size((int)(660 * scale), (int)(510 * scale));
        // Allow the automatic reading pane to fit inside the window frame
        // when there is room, without covering the whole desktop.
        Size = new Size(Math.Min((int)(1440*scale), (int)(area.Width * .93)), Math.Min((int)(910*scale), (int)(area.Height * .92)));
        Controls.Add(View);
        InstallTray(installTray);
        if (startInTray)
        {
            Opacity = 0;
            ShowInTaskbar = false;
            Shown += (_, _) =>
            {
                HideToTray();
                ShowInTaskbar = true;
                Opacity = installTray ? 1 : 0;
            };
        }
        Shown += Start;
        FormClosed += (_,_) => { ReleaseTray(); life.Cancel(); http.Dispose(); life.Dispose(); };
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);
    private void Tint(bool dark)
    {
        int useDark = dark ? 1 : 0;
        int color = dark ? 0x1D201D : 0xF3F9FC;
        DwmSetWindowAttribute(Handle, 20, ref useDark, 4);
        DwmSetWindowAttribute(Handle, 35, ref color, 4);
        View.DefaultBackgroundColor = dark ? Color.FromArgb(29, 32, 29) : Color.FromArgb(252, 249, 243);
    }

    private async void Start(object? sender, EventArgs e)
    {
        try
        {
            if (!assets.ContainsKey(Home)) throw new InvalidOperationException("Build the frontend before compiling Letter.");
            var env = await CoreWebView2Environment.CreateAsync(null, Path.Combine(vault.Root,"Browser"));
            if (IsDisposed) return;
            await View.EnsureCoreWebView2Async(env);
            browser = View.CoreWebView2;
            var settings = browser.Settings;
            settings.AreHostObjectsAllowed = false;
            settings.AreDevToolsEnabled = false;
            settings.AreBrowserAcceleratorKeysEnabled = false;
            settings.IsGeneralAutofillEnabled = false;
            settings.IsPasswordAutosaveEnabled = false;
            settings.IsStatusBarEnabled = false;
            settings.IsZoomControlEnabled = false;
            settings.IsWebMessageEnabled = true;
            settings.AreDefaultContextMenusEnabled = false;
            browser.NewWindowRequested += (_, args) => args.Handled = true;
            browser.PermissionRequested += (_, args) => args.State = CoreWebView2PermissionState.Deny;
            browser.DownloadStarting += (_, args) => args.Cancel = true;
            browser.NavigationStarting += (_, args) => args.Cancel = args.Uri != Home;
            browser.FrameNavigationStarting += (_, args) => args.Cancel = args.Uri != "about:srcdoc" && args.Uri != "about:blank";
            browser.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All, CoreWebView2WebResourceRequestSourceKinds.All);
            browser.WebResourceRequested += Serve;
            browser.WebMessageReceived += Receive;
            browser.Navigate(Home);
        }
        catch (Exception ex) when (!IsDisposed)
        {
            var reason = ex is WebView2RuntimeNotFoundException ? "Install Microsoft Edge WebView2 Runtime and reopen Letter." :
                "The reading window could not open. Update Microsoft Edge WebView2 and try again.";
            MessageBox.Show(this, reason, "Letter", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            QuitLetter();
        }
    }

    private void Serve(object? sender, CoreWebView2WebResourceRequestedEventArgs e)
    {
        var env = View.CoreWebView2.Environment;
        if (e.Request.Method != "GET" || !assets.TryGetValue(e.Request.Uri, out var name))
        {
            e.Response = env.CreateWebResourceResponse(null, 404, "Not Found", "");
            return;
        }
        string type = Path.GetExtension(name) switch
        {
            ".html" => "text/html; charset=utf-8", ".css" => "text/css; charset=utf-8",
            ".js" => "text/javascript; charset=utf-8", ".woff2" => "font/woff2", ".svg" => "image/svg+xml",
            _ => "application/octet-stream"
        };
        var stream = typeof(MainWindow).Assembly.GetManifestResourceStream(name);
        e.Response = env.CreateWebResourceResponse(stream, 200, "OK",
            $"Content-Type: {type}\r\nContent-Security-Policy: {Csp}\r\nX-Content-Type-Options: nosniff\r\nCache-Control: no-store");
    }

    private async void Receive(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (browser?.Source != Home || e.Source != Home || IsDisposed) return;
        int id = -1;
        string method = "";
        bool writing = false;
        try
        {
            var message = e.WebMessageAsJson;
            if (message.Length > 12_000_000) throw new LetterException("This message is too large for Letter.");
            if (JsonSerializer.Deserialize<RpcRequest>(message, Wire.Json) is not { } request) return;
            id = request.Id;
            method = request.Method;
            writing = method is "send" or "move" or "update" or "download" or "connect" or "disconnect";
            if (writing) mailWrites++;
            if (installing && writing) throw new LetterException("Letter is restarting for an update.", "update");
            Action<string,string>? progress = null;
            if (method == "pictures")
            {
                var ui = SynchronizationContext.Current!;
                progress = (url,src) =>
                {
                    var json=JsonSerializer.Serialize(new { id, picture=new { url,src } },Wire.Json);
                    ui.Post(_=>{
                        if (!IsDisposed && !Disposing && browser?.Source == Home)
                            browser.PostWebMessageAsJson(json);
                    },null);
                };
            }
            var value = await Dispatch(request.Method, request.Args, life.Token, progress);
            Post(new { id, ok = true, data = value });
        }
        catch (Exception error)
        {
            var (message, code) = DescribeError(error, method);
            Post(new { id, ok = false, error = message, code });
        }
        finally { if (writing) mailWrites--; }
    }

    internal static (string Message, string Code) DescribeError(Exception error, string method) => error switch
    {
        LetterException ex => (ex.Message, ex.Code),
        GraphError ex => (ex.Message, ex.Status switch { 401 => "auth", 404 => "missing", 429 => "busy", _ => "graph" }),
        MsalException ex => ($"Microsoft sign-in could not finish ({ex.ErrorCode}). Check the client ID, account types and desktop redirect URI.", "auth"),
        HttpRequestException or HttpIOException or OperationCanceledException => ("Could not reach Outlook. Check the connection and refresh.", "offline"),
        FileLoadException or BadImageFormatException or FileNotFoundException when method != "download" =>
            ("Letter couldn’t load a local file. Quit Letter with Ctrl+Q and reopen it.", "restart"),
        IOException or UnauthorizedAccessException when method is "save" or "saveDemo" =>
            ("Letter couldn’t save your changes on this PC. Check available space and file permissions.", "file"),
        IOException or UnauthorizedAccessException when method is "folders" or "messages" or "messagePins" or "read" =>
            ("Letter couldn’t refresh this mailbox. Retry, or quit with Ctrl+Q and reopen Letter.", "sync"),
        IOException or UnauthorizedAccessException => ("Letter couldn’t complete that action. Quit with Ctrl+Q and reopen Letter if this continues.", "io"),
        _ => ("Letter could not complete that action. Please try refreshing.", "error")
    };

    private void Post(object response)
    {
        if (!IsDisposed && !Disposing && browser?.Source == Home)
            browser.PostWebMessageAsJson(JsonSerializer.Serialize(response, Wire.Json));
    }

    private static void Launch(string url, bool trusted, Form owner)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") ||
            !string.IsNullOrEmpty(uri.UserInfo) || uri.IsLoopback || uri.IsUnc || url.Any(char.IsControl))
            throw new LetterException("This link cannot be opened from Letter.");
        if (!trusted && MessageBox.Show(owner, "Open this link in your browser?\r\n\r\n" + uri.AbsoluteUri[..Math.Min(uri.AbsoluteUri.Length,500)],
            "Open link", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
        Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
    }

    internal async Task<object?> Dispatch(string method, JsonElement args, CancellationToken ct,
        Action<string,string>? progress = null)
    {
        string Param(string key) => args.TryGetProperty(key, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString()! : "";
        bool? Flag(string key) => args.TryGetProperty(key, out var f) ? f.GetBoolean() : null;
        var account = Param("account");
        var item = Param("id");

        switch (method)
        {
            case "ready":
                SetReaderReady(); return true;
            case "quit":
                BeginInvoke(QuitLetter); return true;
            case "boot":
                return new { identity.Profiles.ClientId, identity.Profiles.Accounts, prefs = vault.Load<JsonElement?>("settings"),
                    demo = vault.Load<JsonElement?>("sample"), version = AppUpdates.Current.ToString(),
                    updateResult = UpdateInstaller.Confirm(Environment.GetCommandLineArgs().Skip(1).ToArray()) };
            case "checkForUpdates":
                return await updates.Check(Flag("online") == true, ct);
            case "downloadUpdate":
                return await updates.Download(Param("version"), ct);
            case "installUpdate":
                if (installing || mailWrites != 0) throw new LetterException("Wait for mail actions to finish, then try again.", "update");
                installing = true;
                try
                {
                    await updates.Prepare(Param("version"));
                    BeginInvoke(QuitLetter);
                    return true;
                }
                catch { installing = false; throw; }
            case "save":
                vault.Save("settings", args.GetProperty("prefs")); return true;
            case "saveDemo":
                vault.Save("sample", args.GetProperty("demo")); return true;
            case "theme":
                Tint(Flag("dark") == true); return true;
            case "connect":
                return await identity.Connect(Param("clientId"), Param("expectedAccount"), key => new GraphMailbox(http, key, ct).Profile(), ct);
            case "cancelSignIn":
                identity.Cancel(); return true;
            case "disconnect":
                await identity.Remove(account); cursors.Forget(account); return true;
            case "setup":
                Launch(Param("target") == "guide" ? "https://learn.microsoft.com/en-us/entra/identity-platform/quickstart-register-app" :
                    "https://entra.microsoft.com/#view/Microsoft_AAD_RegisteredApps/ApplicationsListBlade", true, this);
                return true;
            case "open":
                Launch(Param("url"), false, this); return true;
            case "cancelPictures":
                pictureRequest?.Cancel();
                return true;
            case "pictures":
            {
                var urls=(args.GetProperty("urls").Deserialize<string[]>() ?? [])
                    .Where(MailPictures.Allowed).Distinct().Take(20).ToArray();
                if (urls.Length==0) return new Dictionary<string,string>();
                pictureRequest?.Cancel();
                using var batch=CancellationTokenSource.CreateLinkedTokenSource(ct);
                pictureRequest=batch;
                try
                {
                    if (testPictureClient==null)
                        return await PictureWorker.Fetch(urls,batch.Token,progress);
                    using var client=testPictureClient();
                    return await MailPictures.Fetch(client,urls,batch.Token,progress);
                }
                finally { if(pictureRequest==batch) pictureRequest=null; }
            }
        }

        var mailbox = new GraphMailbox(http, await identity.Access(account, ct), ct, account, cursors);
        switch (method)
        {
            case "folders": return await mailbox.Folders();
            case "messages": return await mailbox.Messages(Param("folder"), Param("search"), Param("next"));
            case "messagePins":
                return await mailbox.MessagePins(Param("folder"), args.GetProperty("ids").Deserialize<string[]>() ?? [], Flag("discover") == true);
            case "read": return await mailbox.Read(item);
            case "update": await mailbox.Update(item, Flag("read"), Flag("flagged")); return true;
            case "move": return await mailbox.Move(item, Param("source"), Param("destination"));
            case "send":
                await mailbox.Send(args.GetProperty("outgoing").Deserialize<Outgoing>(Wire.Json) ?? throw new LetterException("Check the email."));
                return true;
            case "download":
                return await Download(mailbox, item, Param("attachment"), Param("name"));
            default: throw new LetterException("Unknown mail action.");
        }
    }

    private async Task<bool> Download(GraphMailbox mailbox, string message, string attachment, string name)
    {
        string clean = new(Path.GetFileName(name).Where(c => !Path.GetInvalidFileNameChars().Contains(c) &&
            !char.IsControl(c) && c is not (>= '\u202A' and <= '\u202E') and not (>= '\u2066' and <= '\u2069')).ToArray());
        using var dialog = new SaveFileDialog
        {
            FileName = string.IsNullOrWhiteSpace(clean) ? "attachment" : clean,
            Title = "Save attachment", Filter = "All files|*.*", OverwritePrompt = true, RestoreDirectory = true
        };
        if (dialog.ShowDialog(this) != DialogResult.OK) return false;
        var bytes = await mailbox.Download(message, attachment);
        try { await File.WriteAllBytesAsync(dialog.FileName, bytes); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new LetterException("Letter couldn’t save this attachment. Check available space or choose another folder.", "file");
        }
        // Mark downloaded content as coming from the Internet on NTFS.
        try { File.WriteAllText(dialog.FileName + ":Zone.Identifier", "[ZoneTransfer]\r\nZoneId=3\r\n", Encoding.ASCII); }
        catch (Exception ex) when (ex is IOException or NotSupportedException or UnauthorizedAccessException) { }
        return true;
    }
}
