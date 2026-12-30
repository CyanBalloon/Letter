using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;
using Shape = System.Windows.Shapes.Path;
using Size = System.Windows.Size;

namespace LetterSetup
{
    internal static class Program
    {
        [STAThread]
        static int Main()
        {
            try
            {
                var app = new Application();
#if PREVIEW
                return Preview.Render();
#else
                using var guard = new Mutex(true, @"Local\Letter.Windows.Setup", out var first);
                if (!first)
                {
                    MessageBox.Show("Letter Setup is already open.", "Letter Setup", MessageBoxButton.OK, MessageBoxImage.Information);
                    return 0;
                }
                var setup = new SetupWindow();
                return app.Run(setup.Frame());
#endif
            }
            catch (Exception ex)
            {
#if PREVIEW
                Console.Error.WriteLine(ex);
#else
                Debug.WriteLine(ex.GetType().Name);
                MessageBox.Show("Letter Setup couldn’t open. Check that you’re running the Windows x64 version and try a fresh copy.",
                    "Letter Setup", MessageBoxButton.OK, MessageBoxImage.Error);
#endif
                return 1;
            }
        }
    }

    internal sealed class SetupWindow
    {
        internal readonly Grid Root = Art.Element<Grid>("Window.xaml");
        internal T Get<T>(string name) where T : FrameworkElement =>
            Root.FindName(name) as T ?? throw new InvalidOperationException("Control not found: " + name);
        TextBlock Text(string name) => Get<TextBlock>(name);
        Button Button(string name) => Get<Button>(name);
        CheckBox Check(string name) => Get<CheckBox>(name);
        void Show(string name, bool visible) => Get<FrameworkElement>(name).Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        enum Page { Welcome, Progress, Complete, Error, Installed, Restart }
        Page page;
        string location = Bundle.DefaultLocation;
        bool existingWorker;
        readonly bool needRuntime;
        CancellationTokenSource pending;
        Window window;

        public SetupWindow(bool? runtimePresent = null)
        {
            Get<ContentControl>("Postcard").Content = Art.Scene();
            Get<Image>("Mark").Source = Art.Icon();
            Text("VersionLine").Text = "Version " + Release.Version + "    ·    Windows x64";
            needRuntime = !(runtimePresent ?? Bundle.HasRuntime());
            Check("Helper").Checked += OptionsChanged;
            Check("Helper").Unchecked += OptionsChanged;
            Button("Browse").Click += Choose;
            Button("Primary").Click += Act;
            Button("Cancel").Click += (s, e) => CancelOrClose();
            Button("Exit").Click += (s, e) => CancelOrClose();
            Button("Minimize").Click += (s, e) => window.WindowState = WindowState.Minimized;
            Welcome();
#if !PREVIEW
            var installed = Bundle.Installed;
            if (!string.IsNullOrWhiteSpace(installed))
            {
                location = installed;
                if (File.Exists(Bundle.Launcher(location)))
                    Finish(false, false, true);
                else
                    Failure("Windows has a record of Letter but the app is missing. Uninstall Letter in Windows Settings and run setup again.");
            }
#endif
        }

        public Window Frame()
        {
            var space = SystemParameters.WorkArea;
            var scale = Math.Min(1, Math.Min((space.Width - 20) / Root.Width, (space.Height - 20) / Root.Height));
            window = new Window {
                Title = "Letter Setup", Icon = Art.Icon(), WindowStartupLocation = WindowStartupLocation.CenterScreen,
                Width = Root.Width * scale, Height = Root.Height * scale,
                WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.CanMinimize,
                Background = Root.Background, Content = new Viewbox { Stretch = Stretch.Uniform, Child = Root }
            };
            WindowChrome.SetWindowChrome(window, new WindowChrome {
                CaptionHeight = 0, UseAeroCaptionButtons = false,
                GlassFrameThickness = new Thickness(0), ResizeBorderThickness = new Thickness(0)
            });
            window.SourceInitialized += (s, e) =>
            {
                int round = 2;
                DwmSetWindowAttribute(new WindowInteropHelper(window).Handle, 33, ref round, sizeof(int));
            };
            window.MouseLeftButtonDown += (s, e) =>
            {
                var p = e.GetPosition(Root);
                if ((p.X < 284 || p.Y < 47) && e.LeftButton == MouseButtonState.Pressed) window.DragMove();
            };
            window.PreviewKeyDown += (s, e) =>
            {
                if (e.Key == Key.Escape) { CancelOrClose(); e.Handled = true; }
            };
            window.Closing += (s, e) => {
                if (page == Page.Progress) { e.Cancel = true; CancelOrClose(); }
            };
            return window;
        }

        [DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr hwnd, int property, ref int value, int size);

        void SetPage(Page next, string primary, string secondary)
        {
            page = next;
            Show("Options", next == Page.Welcome);
            Show("Status", next != Page.Welcome);
            Show("Track", next == Page.Progress);
            Show("Detail", false);
            Show("Primary", primary.Length > 0);
            Show("Cancel", secondary.Length > 0);
            Show("Disk", next == Page.Welcome || next == Page.Progress);
            Show("Arrow", next == Page.Welcome || next == Page.Complete || next == Page.Installed);
            Button("Cancel").IsEnabled = true;
            Button("Cancel").Content = secondary;
            Text("ActionText").Text = primary;
            AutomationProperties.SetName(Button("Primary"), next == Page.Welcome ? "Install Letter" : primary);
        }

        internal void Welcome()
        {
            SetPage(Page.Welcome, "Install", "Cancel");
            Show("RuntimeNote", needRuntime);
            bool hasHelper = File.Exists(Bundle.ImagePath);
            existingWorker = hasHelper && Bundle.Matches(Bundle.ImagePath, Release.WorkerHash);
            Check("Helper").IsEnabled = !hasHelper;
            if (hasHelper) Check("Helper").IsChecked = existingWorker;
            Check("Helper").Content = existingWorker ? "Use the installed VPN image helper" : "Install the VPN image helper";
            Check("Helper").ToolTip = "Letter checks the helper at " + Bundle.ImagePath + " before loading images. Setup does not edit your VPN settings.";
            if (File.Exists(Bundle.DesktopLink))
            {
                Check("Desktop").IsChecked = false;
                Check("Desktop").IsEnabled = false;
                Check("Desktop").Content = "Keep the existing desktop shortcut";
            }
            OptionsChanged(null, null);
            SetFolder(location);
        }

        Choices Options() => new Choices {
            Location = location,
            Shortcut = Check("Desktop").IsEnabled && Check("Desktop").IsChecked == true,
            Images = Check("Helper").IsEnabled && Check("Helper").IsChecked == true
        };

        void OptionsChanged(object sender, RoutedEventArgs e)
        {
            var options = Options();
            Text("Disk").Text = Math.Ceiling(options.Required / 1048576d) + " MB required";
            Text("HelperNote").Text = existingWorker || options.Images
                ? "Requires split tunneling in ExpressVPN."
                : Check("Helper").IsEnabled ? "VPN image loading will stay off."
                : "A different helper is already present. Setup will leave it alone.";
        }

        internal void SetFolder(string path)
        {
            location = path;
            var field = Text("Folder");
            field.Text = path;
            Button("Browse").ToolTip = path;
            AutomationProperties.SetHelpText(Button("Browse"), path);
            // Preserve the destination name, even when a user chooses a deep directory.
            double Measure(string line) => new FormattedText(line, System.Globalization.CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight, new Typeface(field.FontFamily, field.FontStyle, field.FontWeight, field.FontStretch),
                field.FontSize, field.Foreground, 1).WidthIncludingTrailingWhitespace;
            if (Measure(path) <= 329) return;
            var parts = path.Split('\\');
            for (int i = 1; i < parts.Length - 1; i++)
            {
                var shortName = parts[0] + @"\…\" + string.Join(@"\", parts, i + 1, parts.Length - i - 1);
                if (Measure(shortName) <= 329) { field.Text = shortName; return; }
            }
        }

        void Choose(object sender, RoutedEventArgs e)
        {
            try { SetFolder(FolderPicker.Pick(new WindowInteropHelper(window).Handle, location)); }
            catch (Exception ex) when (ex is COMException or IOException or ArgumentException)
            { Failure("Windows couldn’t open this folder. Use the suggested location or select another folder."); }
        }

        void CancelOrClose()
        {
            if (page != Page.Progress) { window.Close(); return; }
            if (pending == null || pending.IsCancellationRequested) return;
            pending.Cancel();
            Button("Cancel").IsEnabled = false;
            Text("Summary").Text = "Stopping setup safely…";
        }

        internal void Progress(double amount, string message)
        {
            SetPage(Page.Progress, "", "Cancel");
            Text("Heading").Text = "Installing Letter";
            Text("Summary").Text = message;
            Text("Disk").Text = Math.Round(amount * 100) + "%";
            SetIcon("M10 0 V14 M4 8 L10 14 L16 8 M0 15 V19 Q0 21 2 21 H18 Q20 21 20 19 V15");
            Get<Border>("Fill").Width = amount * 416;
        }

        void SetIcon(string path, bool warn = false)
        {
            Get<Border>("Badge").Background = new SolidColorBrush(warn ? Color.FromRgb(249,237,215) : Color.FromRgb(229,238,226));
            var icon = Get<Shape>("StatusIcon");
            icon.Stroke = new SolidColorBrush(warn ? Color.FromRgb(131,80,28) : Color.FromRgb(37,85,60));
            icon.Data = Geometry.Parse(path);
        }

        internal void Finish(bool restart, bool images, bool installed = false)
        {
            SetPage(restart ? Page.Restart : installed ? Page.Installed : Page.Complete,
                restart ? "Done" : "Open Letter", restart ? "" : "Close");
            Text("Heading").Text = restart ? "Restart to finish" : installed ? "Letter is installed" : "Letter is ready";
            Text("Summary").Text = restart ? "Restart Windows when you’re ready, then open Letter from the Start menu."
                : installed ? "Open Letter to check for updates in Settings."
                : "Sign in with Microsoft or explore the sample inbox.";
            if (images && !restart)
            {
                Show("Detail", true);
                Text("Detail").Text = "For automatic images, use ExpressVPN split tunneling for\n" + Bundle.ImagePath;
            }
            SetIcon("M0 10 L7 17 L21 2");
        }

        internal void Failure(string message)
        {
            SetPage(Page.Error, "Back", "Close");
            Text("Heading").Text = "Setup needs attention";
            Text("Summary").Text = message;
            SetIcon("M10 0 L21 19 H-1 Z M10 7 L10 11 M10 15 L10 15.2", true);
        }

        async void Act(object sender, RoutedEventArgs e)
        {
            if (page == Page.Error) { Welcome(); return; }
            if (page == Page.Restart) { window.Close(); return; }
            if (page == Page.Installed || page == Page.Complete)
            {
                try
                {
                    Process.Start(new ProcessStartInfo(Bundle.Launcher(location)) { UseShellExecute = false, WorkingDirectory = location });
                    window.Close();
                }
                catch (Exception ex) when (ex is Win32Exception or IOException or UnauthorizedAccessException)
                { Failure("Letter couldn’t open. Check the installation folder and try again."); }
                return;
            }
            if (page != Page.Welcome) return;
            var settings = Options();
            pending = new CancellationTokenSource();
            Progress(0, "Preparing setup…");
            try
            {
                var token = pending.Token;
                void Update(double amount, string label) => Root.Dispatcher.Invoke(() =>
                {
                    if (!token.IsCancellationRequested) Progress(amount, label);
                });
                bool restart = await Task.Run(() => Bundle.Install(settings, Update, token));
                Finish(restart, settings.Images);
            }
            catch (OperationCanceledException) { Welcome(); }
            catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) { Welcome(); }
            catch (SetupProblem ex) { Failure(ex.Message); }
            catch (UnauthorizedAccessException) { Failure("Windows denied access. Choose a folder you can write to and try again."); }
            catch (Exception) { Failure("Setup couldn’t finish. Check the folder permissions and available disk space, then try again."); }
            finally { pending.Dispose(); pending = null; }
        }
    }
}
