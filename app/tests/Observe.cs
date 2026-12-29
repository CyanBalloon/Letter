using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;

namespace Letter;

// Observe the Windows TCP rows of the dedicated test processes only. IPs never leave memory.
internal static class Observe
{
    [DllImport("iphlpapi.dll")]
    static extern uint GetExtendedTcpTable(IntPtr data,ref int length,bool sort,int family,int type,uint reserved);
    internal sealed record Row(int Owner,IPAddress Local,IPAddress Peer,int State);
    internal static IReadOnlyList<Row> Tcp(HashSet<int> owners)
    {
        var output=new List<Row>();
        foreach(int family in new[]{2,23})
        {
            bool v6=family==23;
            int step=v6?56:24;
            int length=0;
            const int tcpTableOwnerPidConnections=4;
            var result=GetExtendedTcpTable(IntPtr.Zero,ref length,false,family,tcpTableOwnerPidConnections,0);
            if(result is not(0 or 122))throw new InvalidOperationException("TCP table unavailable: "+result);
            for(int attempt=0;attempt<4;attempt++){
                if(length<=0||length>64*1024*1024)throw new InvalidOperationException("Invalid TCP table size");
                var ptr=Marshal.AllocHGlobal(length);
                try{
                    result=GetExtendedTcpTable(ptr,ref length,false,family,tcpTableOwnerPidConnections,0);
                    if(result==122)continue;
                    if(result!=0)throw new InvalidOperationException("TCP data unavailable: "+result);
                    int rows=Marshal.ReadInt32(ptr);
                    if(rows<0||rows>(length-4)/step)throw new InvalidOperationException("Malformed TCP table");
                    for(int i=0;i<rows;i++){
                        var r=ptr+4+i*step;
                        int owner=Marshal.ReadInt32(r,v6?52:20);
                        if(!owners.Contains(owner))continue;
                        var rawPort=(short)Marshal.ReadInt32(r,v6?44:16);
                        int port=(ushort)IPAddress.NetworkToHostOrder(rawPort);
                        if(port!=443) continue;
                        int state=Marshal.ReadInt32(r,v6?48:0);
                        IPAddress Read(int offset){
                            byte[] bytes=new byte[v6?16:4];Marshal.Copy(r+offset,bytes,0,bytes.Length);
                            var addr=new IPAddress(bytes);
                            return addr.IsIPv4MappedToIPv6?addr.MapToIPv4():addr;
                        }
                        var local=Read(v6?0:4);
                        var remote=Read(v6?24:12);
                        if(!IPAddress.IsLoopback(remote))output.Add(new(owner,local,remote,state));
                    }
                    break;
                }finally{Marshal.FreeHGlobal(ptr);}
            }
        }
        return output;
    }
    internal sealed class Sample
    {
        readonly HashSet<int> Owners;
        readonly Dictionary<IPAddress,string> Classes=new();
        readonly HashSet<Row> Rows=new();
        internal Sample(IEnumerable<int> owners, ExpressVpn active)
        {
            Owners=new(owners);
            foreach(var net in NetworkInterface.GetAllNetworkInterfaces().Where(x=>x.OperationalStatus==OperationalStatus.Up)){
                string group=net.Id==active.Id?"vpn":
                    net.NetworkInterfaceType is NetworkInterfaceType.Ethernet or NetworkInterfaceType.Wireless80211?"ethernet-or-wifi":"other";
                foreach(var local in net.GetIPProperties().UnicastAddresses){
                    if(Classes.TryGetValue(local.Address,out var prior)&&prior!=group)Classes[local.Address]="ambiguous";
                    else Classes[local.Address]=group;
                }
            }
        }
        internal async Task Track(CancellationToken ct)
        {
            while(!ct.IsCancellationRequested){
                foreach(var row in Tcp(Owners))Rows.Add(row);
                try{await Task.Delay(12,ct);}catch(OperationCanceledException){break;}
            }
        }
        internal string[] Categories(IPAddress? peer,bool established=true) =>
            Rows.Where(r=>(peer==null||peer.Equals(r.Peer))&&(!established||r.State==5))
                .Select(r=>Classes.GetValueOrDefault(r.Local,"unknown")).Distinct().Order().ToArray();
        internal int MatchingWorkers(IPAddress? peer)=>Rows.Where(r=>r.State==5&&(peer==null||peer.Equals(r.Peer)))
                .Select(r=>r.Owner).Distinct().Count();
    }
}
