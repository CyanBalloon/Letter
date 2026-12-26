using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;

namespace Letter;

// A batch belongs to one VPN session. Never switch interfaces, use a system
// proxy or fall back to the system DNS resolver, even during a reconnect.
internal sealed record ExpressVpn(string Id, int Index, IPAddress Local, IPAddress Resolver)
{
    internal static bool Recognized(string description)
    {
        var name=description.Split(" #")[0];
        return name is "ExpressVPN TUN Driver" or "ExpressVPN TAP Adapter" or
            "OpenVPN Data Channel Offload for ExpressVPN";
    }

    internal static bool TunnelAddress(IPAddress address)
    {
        if (address.AddressFamily!=AddressFamily.InterNetwork) return false;
        var b=address.GetAddressBytes();
        return b[0]==10 || (b[0]==172 && b[1] is >=16 and <=31) ||
            (b[0]==192 && b[1]==168) || (b[0]==100 && b[1] is >=64 and <=127);
    }

    internal static ExpressVpn? Active()
    {
        ExpressVpn? result=null;
        foreach (var card in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (!Recognized(card.Description) || card.OperationalStatus!=OperationalStatus.Up ||
                !card.Supports(NetworkInterfaceComponent.IPv4)) continue;
            var ip=card.GetIPProperties();
            var address=ip.UnicastAddresses.FirstOrDefault(x=>
                x.DuplicateAddressDetectionState==DuplicateAddressDetectionState.Preferred && TunnelAddress(x.Address));
            var dns=ip.DnsAddresses.FirstOrDefault(TunnelAddress);
            var index=ip.GetIPv4Properties().Index;
            if (result!=null || address==null || dns==null || index<=0) return null;
            result=new ExpressVpn(card.Id,index,address.Address,dns);
        }
        return result;
    }

    internal static bool Public(IPAddress address)
    {
        if (address.AddressFamily!=AddressFamily.InterNetwork || TunnelAddress(address)) return false;
        var b=address.GetAddressBytes();
        return b[0] is not (0 or 127 or >=224) && !(b[0]==169 && b[1]==254) &&
            !(b[0]==192 && (b[1]==0 || b[1]==88 && b[2]==99)) &&
            !(b[0]==198 && (b[1] is 18 or 19 || b[1]==51 && b[2]==100)) &&
            !(b[0]==203 && b[1]==0 && b[2]==113);
    }

    internal void EnsureActive()
    {
        if (this!=Active()) throw new IOException("ExpressVPN session changed.");
    }

    // Windows IP_UNICAST_IF takes a network-order interface index. Bind the
    // source address too. This applies to both UDP DNS and TCP HTTPS sockets.
    internal static void Pin(Socket socket, int index, IPAddress source)
    {
        const SocketOptionName ipUnicastIf=(SocketOptionName)31;
        if (index<=0 || source.AddressFamily!=AddressFamily.InterNetwork || source.Equals(IPAddress.Any))
            throw new IOException("Missing network interface.");
        int value=IPAddress.HostToNetworkOrder(index);
        socket.SetSocketOption(SocketOptionLevel.IP,ipUnicastIf,value);
        // Windows reads this option back in host order.
        if ((int)socket.GetSocketOption(SocketOptionLevel.IP,ipUnicastIf)! != index)
            throw new IOException("Interface binding failed.");
        socket.Bind(new IPEndPoint(source,0));
    }

    private async Task<Socket> Connect(IPAddress to,int port,bool dns,CancellationToken ct)
    {
        EnsureActive();
        if (dns ? port!=53 || !to.Equals(Resolver) : port!=443 || !Public(to))
            throw new IOException("Disallowed image destination.");
        var socket=new Socket(AddressFamily.InterNetwork,dns?SocketType.Dgram:SocketType.Stream,
            dns?ProtocolType.Udp:ProtocolType.Tcp);
        try
        {
            Pin(socket,Index,Local);
            await socket.ConnectAsync(new IPEndPoint(to,port),ct);
            if (socket.LocalEndPoint is not IPEndPoint bound || !bound.Address.Equals(Local))
                throw new IOException("Unexpected source address.");
            EnsureActive();
            return socket;
        }
        catch { socket.Dispose(); throw; }
    }

    private async Task<IPAddress[]> Resolve(string host,CancellationToken ct)
    {
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        using var socket=await Connect(Resolver,53,true,timeout.Token);
        var query=ImageDns.Query(host);
        await socket.SendAsync(query,SocketFlags.None,timeout.Token);
        var answer=new byte[512];
        int count=await socket.ReceiveAsync(answer,SocketFlags.None,timeout.Token);
        return ImageDns.Answers(query,answer.AsSpan(0,count));
    }

    private async ValueTask<Stream> Open(SocketsHttpConnectionContext context,CancellationToken ct)
    {
        var url=context.InitialRequestMessage.RequestUri;
        if (url==null || !MailPictures.Allowed(url.AbsoluteUri) || context.DnsEndPoint.Port!=443)
            throw new HttpRequestException("Unexpected image URL.");
        var addresses=await Resolve(url.IdnHost,ct);
        foreach (var ip in addresses.Where(Public).Take(3))
        {
            try
            {
                var socket=await Connect(ip,443,false,ct);
                return new NetworkStream(socket,ownsSocket:true);
            }
            catch (SocketException) { EnsureActive(); }
        }
        throw new HttpRequestException("No public image server on the VPN.");
    }

    internal HttpClient NewClient()
    {
        var handler=new SocketsHttpHandler
        {
            UseProxy=false, UseCookies=false, AllowAutoRedirect=false,
            ConnectCallback=Open, ConnectTimeout=TimeSpan.FromSeconds(12),
            MaxResponseHeadersLength=32
        };
        handler.SslOptions.CertificateChainPolicy=new X509ChainPolicy
        {
            DisableCertificateDownloads=true, RevocationMode=X509RevocationMode.NoCheck,
            ApplicationPolicy={new System.Security.Cryptography.Oid("1.3.6.1.5.5.7.3.1")}
        };
        return new HttpClient(handler);
    }
    internal async Task MonitorTunnel(CancellationTokenSource life)
    {
        try
        {
            using var timer=new PeriodicTimer(TimeSpan.FromMilliseconds(300));
            while (await timer.WaitForNextTickAsync(life.Token)) EnsureActive();
        }
        catch (OperationCanceledException) when (life.IsCancellationRequested) { }
        catch (Exception) { await life.CancelAsync(); }
    }
}
