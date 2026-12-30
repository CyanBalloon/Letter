using System;
using System.IO;
using System.Runtime.InteropServices;

namespace LetterSetup
{
    // Use the system's folder picker. The application always gets a dedicated directory.
    internal static class FolderPicker
    {
        [ComImport, Guid("DC1C5A9C-E88A-4DDE-A5A1-60F82A20AEF7")]
        class FileOpenDialog { }

        [ComImport, Guid("42f85136-db7e-439c-85f1-e4075d135fc8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IFileDialog
        {
            [PreserveSig] int Show(IntPtr owner);
            void SetFileTypes(); void SetFileTypeIndex(); void GetFileTypeIndex();
            void Advise(); void Unadvise();
            void SetOptions(uint options); void GetOptions(out uint options);
            void SetDefaultFolder(IShellItem folder); void SetFolder(IShellItem folder);
            void GetFolder(); void GetCurrentSelection(); void SetFileName(); void GetFileName();
            void SetTitle([MarshalAs(UnmanagedType.LPWStr)] string title);
            void SetOkButtonLabel([MarshalAs(UnmanagedType.LPWStr)] string label);
            void SetFileNameLabel(); void GetResult(out IShellItem item);
        }

        [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IShellItem
        {
            void BindToHandler(); void GetParent();
            void GetDisplayName(uint format, [MarshalAs(UnmanagedType.LPWStr)] out string name);
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        static extern int SHCreateItemFromParsingName(string path, IntPtr bindContext, ref Guid iid, out IShellItem item);

        internal static string Pick(IntPtr owner, string current)
        {
            var picker = (IFileDialog)new FileOpenDialog();
            IShellItem folder = null, selected = null;
            try
            {
                picker.GetOptions(out uint options);
                // FOLDERS, FORCEFILESYSTEM, PATHMUSTEXIST and DONTADDTORECENT.
                picker.SetOptions(options | 0x20 | 0x40 | 0x800 | 0x02000000);
                picker.SetTitle("Choose where to create the Letter folder");
                picker.SetOkButtonLabel("Choose folder");
                var guid = typeof(IShellItem).GUID;
                var start = Path.GetDirectoryName(current);
                if (Directory.Exists(start) && SHCreateItemFromParsingName(start, IntPtr.Zero, ref guid, out folder) == 0)
                    picker.SetFolder(folder);
                var result = picker.Show(owner);
                if (result == unchecked((int)0x800704C7)) return current;
                Marshal.ThrowExceptionForHR(result);
                picker.GetResult(out selected);
                selected.GetDisplayName(0x80058000, out var path);
                return ForParent(path);
            }
            finally
            {
                if (selected != null) Marshal.ReleaseComObject(selected);
                if (folder != null) Marshal.ReleaseComObject(folder);
                Marshal.ReleaseComObject(picker);
            }
        }

        internal static string ForParent(string parent)
        {
            var dir = new DirectoryInfo(parent);
            return dir.Name.Equals("Letter", StringComparison.OrdinalIgnoreCase) ? dir.FullName : Path.Combine(dir.FullName, "Letter");
        }
    }
}
