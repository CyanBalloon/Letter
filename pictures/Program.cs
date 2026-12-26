using System.Text;

namespace Letter;

internal static class Program
{
    // One private pipe per open message. No HTTP listener, command-line URLs,
    // mailbox credentials, settings or cache. Only the parent receives data.
    private static async Task<int> Main(string[] args)
    {
        if (args is not ["--pictures"] || !Console.IsInputRedirected || !Console.IsOutputRedirected)
            return 1;
        try
        {
            Console.InputEncoding=new UTF8Encoding(false);
            Console.OutputEncoding=new UTF8Encoding(false);
            using var life=new CancellationTokenSource(TimeSpan.FromSeconds(38));
            var urls=new List<string>();
            while (await Console.In.ReadLineAsync(life.Token) is { } value)
            {
                if (urls.Count==20 || !MailPictures.Allowed(value)) return 1;
                urls.Add(value);
            }
            if (urls.Count==0) return 0;
            var vpn=ExpressVpn.Active();
            if (vpn==null) return 2;
            using var http=vpn.NewClient();
            var monitor=vpn.MonitorTunnel(life);
            try
            {
                await MailPictures.Fetch(http,urls.ToArray(),life.Token,(url,data)=>{
                    if (!life.IsCancellationRequested) Console.WriteLine($"{urls.IndexOf(url)} {data}");
                });
            }
            finally
            {
                await life.CancelAsync();
                await monitor;
            }
            return 0;
        }
        catch (Exception) { return 2; }
    }
}
