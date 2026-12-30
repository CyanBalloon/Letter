#if PREVIEW
using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace LetterSetup
{
    // This entry point is compiled into the test executable only.
    internal static class Preview
    {
        static readonly string Output = Environment.GetEnvironmentVariable("LETTER_SETUP_PREVIEW");
        internal static int Render()
        {
            if (string.IsNullOrWhiteSpace(Output)) throw new InvalidOperationException("Preview folder required.");
            Directory.CreateDirectory(Output);
            ValidateChoices();
            var ui = new SetupWindow(true);
            ui.SetFolder(@"C:\Users\Alex\AppData\Local\Programs\Letter");
            Draw(ui, "install");
            Draw(ui, "install-125", 1.25);
            Draw(ui, "install-150", 1.5);
            Draw(ui, "install-200", 2);
            ui.Get<CheckBox>("Helper").IsChecked = false;
            ui.Get<CheckBox>("Desktop").IsChecked = false;
            ui.SetFolder(@"D:\Long example folder name with spaces\Another folder\One more folder\Programs\Letter");
            Draw(ui, "optional");
            if (!ui.Get<TextBlock>("Folder").Text.EndsWith(@"\Programs\Letter") ||
                ui.Get<TextBlock>("Disk").Text != Math.Ceiling(Release.Size / 1048576d) + " MB required")
                throw new InvalidDataException("Folder shortening or optional disk space is incorrect.");
            ui.Progress(.61, "Copying application files…");
            Draw(ui, "progress");
            ui.Finish(false, true);
            Draw(ui, "done");
            ui.Finish(false, false);
            Draw(ui, "no-helper");
            ui.Finish(false, false, true);
            Draw(ui, "installed");
            ui.Finish(true, false);
            Draw(ui, "restart");
            ui.Failure("This Letter folder already contains files. Choose another location to keep them safe.");
            Draw(ui, "error");
            var noRuntime = new SetupWindow(false);
            noRuntime.SetFolder(@"C:\Users\Alex\AppData\Local\Programs\Letter");
            Draw(noRuntime, "runtime");
            Console.WriteLine("Rendered all states. No window opened and no installation was started.");
            return 0;
        }

        static void ValidateChoices()
        {
            if (FolderPicker.ForParent(@"D:\Mail") != @"D:\Mail\Letter" ||
                FolderPicker.ForParent(@"D:\Mail\Letter") != @"D:\Mail\Letter")
                throw new InvalidDataException("Folder selection failed.");
            var options = new Choices();
            if (options.Features != "Letter") throw new InvalidDataException("Unexpected optional feature.");
            options.Shortcut = true;
            if (options.Features != "Letter,Shortcut") throw new InvalidDataException("Shortcut selection failed.");
            options.Images = true;
            if (options.Features != "Letter,Shortcut,Images") throw new InvalidDataException("Helper selection failed.");
            options.Shortcut = false;
            if (options.Features != "Letter,Images") throw new InvalidDataException("Shortcut exclusion failed.");
            foreach (string invalid in new[] { @"C:\Letter", @"C:\Other", @"\\server\share\Letter", @"C:\Mail\..\Letter" })
            {
                try { Bundle.CheckDestination(invalid, 0); }
                catch (SetupProblem) { continue; }
                throw new InvalidDataException("Unsafe location accepted.");
            }
            Console.WriteLine("Checked install options, location handling and runtime detection. .NET 10 installed = " + Bundle.HasRuntime());
        }

        static void Draw(SetupWindow frame, string name, double scale = 1)
        {
            var root = frame.Root;
            var extent = new Size(root.Width, root.Height);
            root.Measure(extent);
            root.Arrange(new Rect(extent));
            root.UpdateLayout();
            var bmp = new RenderTargetBitmap((int)(extent.Width * scale), (int)(extent.Height * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
            bmp.Render(root);
            var image = new PngBitmapEncoder();
            image.Frames.Add(BitmapFrame.Create(bmp));
            using var file = File.Create(Path.Combine(Output, name + ".png"));
            image.Save(file);
            var panel = frame.Get<FrameworkElement>("Options");
            if (panel.Visibility == Visibility.Visible)
            {
                var bottom = panel.TranslatePoint(new Point(0, panel.ActualHeight), root).Y;
                if (bottom > 393) throw new InvalidDataException("Options overflow available space: " + bottom);
            }
            var status = frame.Get<FrameworkElement>("Status");
            if (status.Visibility == Visibility.Visible)
            {
                var top = status.TranslatePoint(new Point(),root).Y;
                if (top < 40 || top + status.ActualHeight > 393)
                    throw new InvalidDataException("Status panel overlaps window controls or footer.");
            }
            var disk = frame.Get<TextBlock>("Disk");
            var cancel = frame.Get<Button>("Cancel");
            if (disk.Visibility == Visibility.Visible && cancel.Visibility == Visibility.Visible &&
                disk.TranslatePoint(new Point(disk.DesiredSize.Width,0),root).X + 10 > cancel.TranslatePoint(new Point(),root).X)
                throw new InvalidDataException("Insufficient room for the action buttons.");
        }
    }
}
#endif
