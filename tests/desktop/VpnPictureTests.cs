using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using Letter;

namespace LetterChecks;

internal static partial class Tests
{
    private static async Task TestVpnPictures()
    {
        Check(ExpressVpn.Recognized("ExpressVPN TUN Driver") &&
              ExpressVpn.Recognized("ExpressVPN TAP Adapter #2") &&
              ExpressVpn.Recognized("OpenVPN Data Channel Offload for ExpressVPN"),"ExpressVPN Windows adapters");
        Check(!ExpressVpn.Recognized("Intel Wi-Fi-ExpressVPN Packet Filter Driver-0000") &&
              !ExpressVpn.Recognized("Ethernet") && !ExpressVpn.Recognized("Other TUN Driver"),
              "physical NIC filters and other VPNs cannot qualify");
        foreach (var address in new[]{"0.0.0.0","127.0.0.1","10.1.2.3","172.16.0.1","192.168.0.1",
            "100.64.0.1","169.254.169.254","192.0.2.1","198.18.0.1","198.51.100.1","203.0.113.9",
            "224.0.0.1","255.255.255.255","::1","::ffff:127.0.0.1"})
            Check(!ExpressVpn.Public(IPAddress.Parse(address)),"blocked image destination "+address);
        Check(ExpressVpn.Public(IPAddress.Parse("8.8.8.8")),"public IPv4 image address");
        Check(ExpressVpn.TunnelAddress(IPAddress.Parse("100.64.12.34")) &&
              !ExpressVpn.TunnelAddress(IPAddress.Loopback),"VPN resolver ranges exclude loopback");

        var query=ImageDns.Query("pictures.example.invalid");
        byte[] packet=[..query,192,12,0,1,0,1,0,0,0,20,0,4,8,8,8,8];
        packet[2]=129;packet[3]=128;packet[7]=1;
        Check(ImageDns.Answers(query,packet).Single().Equals(IPAddress.Parse("8.8.8.8")),"valid DNS answer");
        Check(Enumerable.Range(0,packet.Length).All(n=>ImageDns.Answers(query,packet.AsSpan(0,n)).Length==0),
            "short DNS answers rejected");
        foreach(int offset in new[]{0,2,3,14})
        {
            var changed=packet.ToArray();
            changed[offset]^=(byte)(offset==2?2:1);
            Check(ImageDns.Answers(query,changed).Length==0,"mismatched or invalid DNS answer refused");
        }

        int index=NetworkInterface.LoopbackInterfaceIndex;
        foreach (bool dns in new[]{true,false})
        {
            using var socket=new Socket(AddressFamily.InterNetwork,dns?SocketType.Dgram:SocketType.Stream,
                dns?ProtocolType.Udp:ProtocolType.Tcp);
            ExpressVpn.Pin(socket,index,IPAddress.Loopback);
            Check(socket.LocalEndPoint is IPEndPoint local && local.Address.Equals(IPAddress.Loopback)
                && (int)socket.GetSocketOption(SocketOptionLevel.IP,(SocketOptionName)31)! == index,
                "Windows socket restricted to both interface index and source address");
        }

        var gone=new ExpressVpn("missing-session",index,IPAddress.Loopback,IPAddress.Loopback);
        using var stop=new CancellationTokenSource();
        using var http=gone.NewClient();
        const string url="https://pictures.example.invalid/test";
        Check((await MailPictures.Fetch(http,[url],stop.Token)).Count==0,"missing VPN rejects request before DNS");
        await gone.MonitorTunnel(stop).WaitAsync(TimeSpan.FromSeconds(3));
        Check(stop.IsCancellationRequested,"loss of the pinned VPN session cancels in-flight work");

        var folder=Directory.CreateTempSubdirectory("LetterImages-");
        string path=Path.Combine(folder.FullName,PictureWorker.Name);
        try
        {
            using var source=typeof(PictureWorker).Assembly.GetManifestResourceStream(PictureWorker.Name)!;
            using (var image=PictureWorker.Open(folder.FullName))
            {
                image.Position=0;
                Check(SHA256.HashData(source).SequenceEqual(SHA256.HashData(image)),"helper matches embedded release");
            }
            File.WriteAllText(path,"unexpected file");
            try
            {
                using var unexpected=PictureWorker.Open(folder.FullName);
                throw new Exception("Unverified helper allowed.");
            }
            catch(IOException) { Check(File.ReadAllText(path)=="unexpected file","unrecognized binary left untouched"); }
        }
        finally { File.Delete(path);folder.Delete(); }

        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(10));
        if (ExpressVpn.Active()==null)
            Check((await PictureWorker.Fetch([url],timeout.Token,null)).Count==0,
                "the real helper returns no image with VPN disconnected");
        using var cancelled=new CancellationTokenSource();
        cancelled.Cancel();
        try { await PictureWorker.Fetch([url],cancelled.Token,null); throw new Exception("Cancellation ignored."); }
        catch(OperationCanceledException) { Check(true,"cancelled images do not spawn a process"); }
    }
}
