using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace LetterSetup
{
    internal static class WindowsInstaller
    {
        const uint Error = 0x01000000, Progress = 0x0A000000;
        const int Ok = 1, Cancel = 2;
        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        delegate int Handler(IntPtr context, uint message, uint record);

        [DllImport("msi.dll", CharSet = CharSet.Unicode)]
        static extern uint MsiInstallProduct(string package, string properties);
        [DllImport("msi.dll")]
        static extern uint MsiSetInternalUI(uint level, IntPtr parentWindow);
        [DllImport("msi.dll")]
        static extern uint MsiSetExternalUIRecord(Handler handler, uint filter, IntPtr context, IntPtr previousHandler);
        [DllImport("msi.dll")]
        static extern int MsiRecordGetInteger(uint record, uint field);

        public static bool Apply(string package, Choices choice, Action<double, string> report, CancellationToken cancel)
        {
            int total = 0, position = 0, last = 0, error = 0;
            bool reverse = false;
            // Windows Installer sends tick counts for each phase, including rollback.
            Handler callback = (context, message, record) =>
            {
                uint kind = message & 0xff000000;
                if (kind == Error)
                {
                    error = MsiRecordGetInteger(record, 1);
                    return 0;
                }
                if (kind != Progress) return 0;
                if (cancel.IsCancellationRequested) return Cancel;
                int code = MsiRecordGetInteger(record, 1), ticks = MsiRecordGetInteger(record, 2);
                if (code == 0)
                {
                    total = ticks;
                    reverse = MsiRecordGetInteger(record, 3) == 1;
                    position = reverse ? total : 0;
                }
                else if (code == 2 && total > 0)
                {
                    position += reverse ? -ticks : ticks;
                    int pct = Math.Min(94, 32 + (int)(62.0 * position / total));
                    if (pct > last)
                    {
                        last = pct;
                        report(pct / 100.0, pct < 85 ? "Copying application files…" : "Creating shortcuts and registering Letter…");
                    }
                }
                else if (code == 3 && ticks > 0) total += ticks;
                return Ok;
            };

            uint level = MsiSetInternalUI(2, IntPtr.Zero);
            try
            {
                uint ui = MsiSetExternalUIRecord(callback, (1u << 10) | (1u << 1), IntPtr.Zero, IntPtr.Zero);
                if (ui != 0) throw new SetupProblem("Windows Installer is busy. Wait a moment and try again.");
                string properties = "REBOOT=ReallySuppress ADDLOCAL=" + choice.Features +
                    " INSTALLFOLDER=\"" + choice.Location + "\"";
                var result = MsiInstallProduct(package, properties);
                GC.KeepAlive(callback);
                switch (result)
                {
                    case 0: return false;
                    case 3010: return true;
                    case 1602: throw new OperationCanceledException();
                    case 1618: throw new SetupProblem("Another installation is running. Wait for it to finish, then try again.");
                    case 1638: throw new SetupProblem("Another version of Letter is already installed. Open Installed apps to manage it.");
                    case 1625: throw new SetupProblem("Windows policy blocks this installation. Check with your administrator.");
                    case 1601: throw new SetupProblem("Windows Installer is unavailable. Restart Windows, then try again.");
                    case 1603 when choice.Images:
                        throw new SetupProblem("Windows couldn’t finish setup. Check the installation folder or try again without the optional VPN helper.");
                    default:
                        var info = error > 0 ? result + "/" + error : result.ToString();
                        throw new SetupProblem("Windows Installer returned error " + info + ". Check that you can write to the selected folder and try again.");
                }
            }
            finally
            {
                MsiSetExternalUIRecord(null, 0, IntPtr.Zero, IntPtr.Zero);
                MsiSetInternalUI(level, IntPtr.Zero);
            }
        }
    }
}
