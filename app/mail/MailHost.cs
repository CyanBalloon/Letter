using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
namespace Letter;

public static class MailHost
{
    static MailEngine? session;
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    public static int Post(nint pointer, int length, nint output) => Bridge(pointer, length, output, ref session, MailEngine.Create);
    internal static unsafe int Bridge(nint pointer, int length, nint output, ref MailEngine? host, Func<MailEngine> create)
    {
        // The call is synchronous only for copying input into owned memory.
        // No managed span or unmanaged pointer outlives that transfer.
        try
        {
            if (length == 0) { host?.Stop(); return 0; }
            if (pointer == 0 || length < 1 || length > 6 * 1024 * 1024 || output == 0) return -1;
            var request = JsonSerializer.Deserialize<Request>(new ReadOnlySpan<byte>(pointer.ToPointer(), length), MailEngine.Json);
            if (request == null || request.N < 1 || string.IsNullOrEmpty(request.Op)) return -2;
            host ??= create();
            _ = host.Post(request, text =>
            {
                var bytes = Encoding.UTF8.GetBytes(text);
                var callback = (delegate* unmanaged[Cdecl]<byte*, int, void>)output;
                fixed (byte* data = bytes) callback(data, bytes.Length);
            });
            return 0;
        }
        catch { return -3; }
    }
}
