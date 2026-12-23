namespace Letter;

// A hidden WinForms window has no visible main window handle. A second launch
// signals the original process even when it is minimized into the tray.
internal sealed class InstanceSignal : IDisposable
{
    private readonly EventWaitHandle open;
    private readonly Mutex mutex;
    private RegisteredWaitHandle? listener;
    public bool First { get; }

    public InstanceSignal(string name)
    {
        open = new EventWaitHandle(false, EventResetMode.AutoReset, name+".Open");
        mutex = new Mutex(true, name, out var first);
        First = first;
        if (!first) open.Set();
    }

    public void Listen(MainWindow window)
    {
        _ = window.Handle;
        listener = ThreadPool.RegisterWaitForSingleObject(open, (_, _) =>
        {
            try { if (!window.IsDisposed) window.BeginInvoke(window.OpenLetter); }
            catch (InvalidOperationException) { /* closing */ }
        }, null, Timeout.Infinite, false);
    }

    public void Dispose()
    {
        listener?.Unregister(null);
        open.Dispose();
        if (First) mutex.ReleaseMutex();
        mutex.Dispose();
    }
}

internal sealed partial class MainWindow
{
    private readonly System.Windows.Forms.Timer trayTimer = new() { Interval = 60_000 };
    private NotifyIcon? tray;
    private ContextMenuStrip? trayMenu;
    private FormWindowState lastState = FormWindowState.Normal;
    private bool quitting, readerReady, composePending, restoring;

    internal void InstallTray(bool visible)
    {
        trayMenu = new ContextMenuStrip { ShowImageMargin = false };
        trayMenu.Items.Add("Open Letter", null, (_, _) => OpenLetter());
        trayMenu.Items.Add("Compose", null, (_, _) => ComposeFromTray());
        trayMenu.Items.Add("Refresh", null, (_, _) => RefreshFromTray());
        trayMenu.Items.Add(new ToolStripSeparator());
        trayMenu.Items.Add("Quit Letter", null, (_, _) => QuitLetter());
        tray = new NotifyIcon
        {
            Icon = Icon ?? SystemIcons.Application,
            Text = "Letter",
            ContextMenuStrip = trayMenu,
            Visible = visible
        };
        tray.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) OpenLetter(); };
        trayTimer.Tick += (_, _) => { if (!Visible) RefreshFromTray(); };

        Resize += (_, _) =>
        {
            if (!Visible || quitting || restoring) return;
            if (WindowState == FormWindowState.Minimized) HideToTray();
            else lastState = WindowState;
        };
        FormClosing += (_, e) =>
        {
            if (quitting || e.CloseReason != CloseReason.UserClosing) return;
            e.Cancel = true;
            HideToTray();
        };
    }

    private void HideToTray()
    {
        Hide();
        trayTimer.Start();
    }

    internal void OpenLetter()
    {
        if (quitting || IsDisposed) return;
        trayTimer.Stop();
        restoring = true;
        try
        {
            if (!Visible) Show();
            if (WindowState == FormWindowState.Minimized) WindowState = lastState;
            BringToFront();
            Activate();
            View.Focus();
        }
        finally { restoring = false; }
        if (readerReady) Post(new { command = "restore" });
    }

    internal void ComposeFromTray()
    {
        OpenLetter();
        if (readerReady) Post(new { command = "compose" });
        else composePending = true;
    }

    internal void RefreshFromTray()
    {
        if (readerReady && !quitting) Post(new { command = "refresh" });
    }

    private void SetReaderReady()
    {
        readerReady = true;
        if (composePending) ComposeFromTray();
        composePending = false;
    }

    internal bool BackgroundRefresh => trayTimer.Enabled;
    internal string[] MenuEntries => trayMenu?.Items.OfType<ToolStripMenuItem>().Select(item => item.Text ?? "").ToArray() ?? [];

    internal void QuitLetter()
    {
        quitting = true;
        Close();
    }

    private void ReleaseTray()
    {
        trayTimer.Stop();
        trayTimer.Dispose();
        if (tray != null) { tray.Visible = false; tray.Dispose(); }
        trayMenu?.Dispose();
    }
}
