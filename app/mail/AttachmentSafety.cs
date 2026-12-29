using System.Runtime.InteropServices;

namespace Letter;

internal static class AttachmentSafety
{
    internal const int Limit = LocalAttachments.Limit;
    static readonly char[] Invalid = Path.GetInvalidFileNameChars();
    static readonly HashSet<string> Active = new(
        (".exe .com .scr .pif .cpl .msi .msp .mst .msix .appx .appinstaller .dll .sys .jar .hta .chm .lnk .url .scf " +
        ".bat .cmd .ps1 .psm1 .psd1 .reg .inf .vbs .vbe .js .jse .wsf .wsh .sct .xll .iso .img .vhd .vhdx .application").Split(' '),
        StringComparer.OrdinalIgnoreCase);
    static readonly HashSet<string> Documents = new(
        ".txt .pdf .rtf .doc .docx .xls .xlsx .ppt .pptx .csv .jpg .jpeg .png .gif .webp .bmp .zip".Split(' '),
        StringComparer.OrdinalIgnoreCase);

    internal static string SuggestedName(string name)
    {
        string clean = new string(name.Where(c => !char.IsControl(c) && !MailSafety.Disguised(c) &&
            !Invalid.Contains(c)).ToArray()).Trim(' ', '.');
        if (clean == "") return "attachment";
        if (clean.Length <= 155) return clean;
        string extension = Path.GetExtension(clean);
        // Preserve the real suffix even if the display name is truncated.
        if (extension.Length > 32) return "attachment.download";
        return MailDocument.Clean(clean, 154 - extension.Length) + "…" + extension;
    }

    internal static string Warning(Attachment file)
    {
        if (file.Name.Any(c => MailSafety.Disguised(c) || char.IsControl(c)) ||
            file.Name.IndexOfAny(Invalid) >= 0)
            return "The original filename contains hidden or invalid characters.";
        string name = file.Name.TrimEnd(' ', '.');
        string ext = Path.GetExtension(name).ToLowerInvariant();
        string prior = Path.GetExtension(Path.GetFileNameWithoutExtension(name).TrimEnd());
        if (Active.Contains(prior) || Documents.Contains(prior) && (Active.Contains(ext) || Documents.Contains(ext) && ext != prior))
            return "Double extension. Check the final " + ext + " before opening.";
        if (Active.Contains(ext)) return "This file can run software or open other content.";
        if (ext is ".docm" or ".xlsm" or ".pptm" or ".dotm" or ".xlam" or ".xlsb" or ".ppam")
            return "This Office file can contain macros.";
        if (ext is ".html" or ".htm" or ".svg" or ".mht" or ".mhtml")
            return "This file can load web content or run scripts.";
        if (file.ContentType.ToLowerInvariant().Split(';')[0].Trim() is "application/x-msdownload" or
            "application/x-msdos-program" or "application/x-msi" or "application/x-dosexec" or "application/x-ms-shortcut" or
            "application/javascript" or "text/javascript" or "text/html")
            return "The sender marked this as executable or web content.";
        return "";
    }

    internal static object Describe(Attachment file, int index) => new
    {
        index, name = SuggestedName(file.Name), file.Size, warning = Warning(file),
        canSave = file.CanSave && file.Size is >= 0 and <= Limit
    };

    // Save only. Letter never calls Execute, launches a preview, or passes a
    // sender-controlled URL or Microsoft mailbox identifier to the shell.
    [ComImport, Guid("4125dd96-e03a-4103-8f70-e0597d803b9c")]
    class AttachmentServices { }

    [ComImport, Guid("73db1241-1e85-4581-8e4f-a81e1d0f8c57"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAttachmentExecute
    {
        void SetClientTitle([MarshalAs(UnmanagedType.LPWStr)] string title);
        void SetClientGuid(in Guid guid);
        void SetLocalPath([MarshalAs(UnmanagedType.LPWStr)] string path);
        void SetFileName([MarshalAs(UnmanagedType.LPWStr)] string name);
        void SetSource([MarshalAs(UnmanagedType.LPWStr)] string source);
        void SetReferrer([MarshalAs(UnmanagedType.LPWStr)] string referrer);
        [PreserveSig] int CheckPolicy();
        void Prompt(nint window, int prompt, out int action);
        [PreserveSig] int Save();
    }

    static void WindowsSave(string path)
    {
        var service = (IAttachmentExecute)new AttachmentServices();
        try
        {
            service.SetClientGuid(new Guid("d92b2caa-5793-4f59-a82b-af0996625509"));
            service.SetLocalPath(path);
            // Windows' email attachment contract uses the default restricted
            // zone. Save performs the configured checks without opening the file.
            if (service.Save() != 0) throw Blocked();
        }
        finally { Marshal.FinalReleaseComObject(service); }
    }

    static Task Inspect(string path, Action<string>? inspect)
    {
        // Attachment Services is apartment-threaded. Do not create its COM
        // object on the pool thread that completed the Microsoft download.
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var worker = new Thread(() =>
        {
            try { (inspect ?? WindowsSave)(path); done.SetResult(); }
            catch (Exception e) { done.SetException(e); }
        }) { IsBackground = true, Name = "Letter attachment check" };
        worker.SetApartmentState(ApartmentState.STA);
        worker.Start();
        return done.Task;
    }

    static LetterException Blocked() => new("Windows blocked the attachment or couldn’t check it. The destination was left unchanged.", "attachment");
    const string Zone = ":Zone.Identifier";
    const string Internet = "[ZoneTransfer]\r\nZoneId=3\r\n";

    internal static async Task Save(string target, byte[] data, CancellationToken ct, Action<string>? inspect = null)
    {
        using var stream = new MemoryStream(data,writable:false);
        await Save(target,stream,data.Length,ct,inspect);
    }

    internal static async Task Save(string target, Stream data, long length, CancellationToken ct, Action<string>? inspect = null)
    {
        if (length is < 0 or > Limit) throw new LetterException("This attachment is too large to save here.");
        string path = Path.GetFullPath(target);
        string name = Path.GetFileName(path);
        if (name.Length == 0 || name != name.TrimEnd(' ', '.') || name.Any(MailSafety.Disguised) ||
            name.IndexOfAny(Invalid) >= 0 || File.Exists(path) || Directory.Exists(path))
            throw new LetterException("Choose a new filename for this attachment.");
        // Stage with the final name and extension on the same volume. Moving
        // without replacement publishes the file and its zone together, only
        // after Windows has accepted it. Never delete an existing destination.
        string folder = Path.Combine(Path.GetDirectoryName(path)!, ".letter-" + Guid.NewGuid().ToString("N"));
        string pending = Path.Combine(folder, name);
        bool created = false;
        Directory.CreateDirectory(folder);
        try
        {
            await using (var output = new FileStream(pending, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                created = true;
                await File.WriteAllTextAsync(pending + Zone, Internet, ct);
                long received=0;
                byte[] buffer=new byte[81920];
                int n;
                while ((n=await data.ReadAsync(buffer,ct)) != 0)
                {
                    received+=n;
                    if (received>length) throw new LetterException("The download did not match the expected size.");
                    await output.WriteAsync(buffer.AsMemory(0,n),ct);
                }
                if (received!=length) throw new LetterException("That download was incomplete.");
            }
            ct.ThrowIfCancellationRequested();
            try
            {
                await Inspect(pending, inspect);
                var info = new FileInfo(pending);
                if (!info.Exists || info.Length != length || info.Attributes.HasFlag(FileAttributes.ReparsePoint))
                    throw Blocked();
                // Preserve a more restrictive Windows mark. Some policies or
                // scanners remove the stream, so ensure at least Internet zone.
                bool marked;
                try { marked = File.ReadLines(pending + Zone).Any(line => line is "ZoneId=3" or "ZoneId=4"); }
                catch (FileNotFoundException) { marked = false; }
                if (!marked)
                    await File.WriteAllTextAsync(pending + Zone, Internet, ct);
            }
            catch (Exception e) when (e is COMException or InvalidCastException or UnauthorizedAccessException or IOException) { throw Blocked(); }
            ct.ThrowIfCancellationRequested();
            File.Move(pending, path, overwrite: false);
            created = false;
        }
        finally
        {
            try { if (created) File.Delete(pending); Directory.Delete(folder); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }
}
