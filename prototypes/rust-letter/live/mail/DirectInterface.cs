using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;

namespace Letter;

// A direct opt-in applies to image HTTPS sockets only. The system default
// route may itself be a VPN. Never retry an image on an unbound socket.
internal sealed record DirectInterface(Guid Id, int Index, IPAddress Source)
{
    // Windows SDK netioapi.h, MIB_IF_ROW2 for the supported Windows x64 host.
    // Include the entire native output buffer, including the unused counters.
    [StructLayout(LayoutKind.Sequential)]
    internal unsafe struct InterfaceRow
    {
        public ulong Luid;
        public uint Index;
        public Guid Id;
        public fixed ushort Names[2 * 257];
        public uint PhysicalAddressLength;
        public fixed byte Addresses[2 * 32];
        public uint Mtu, Type, TunnelType, Medium, PhysicalMedium, AccessType, Direction;
        public byte Flags;
        public uint Status, AdminStatus, MediaState;
        public Guid Network;
        public uint ConnectionType;
        public fixed ulong Counters[20];
    }

    [DllImport("iphlpapi.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern uint GetIfEntry2(ref InterfaceRow row);

    internal static bool Hardware(InterfaceRow row)
    {
        // InterfaceAndOperStatusFlags: HardwareInterface, FilterInterface.
        return (row.Flags & 3) == 1 && row.TunnelType == 0 && row.Status == (uint)OperationalStatus.Up &&
            (NetworkInterfaceType)row.Type is not (NetworkInterfaceType.Tunnel or NetworkInterfaceType.Loopback or NetworkInterfaceType.Ppp);
    }

    internal bool Active()
    {
        if (Index <= 0 || Id == Guid.Empty) return false;
        var row = new InterfaceRow { Index = (uint)Index };
        return GetIfEntry2(ref row) == 0 && row.Id == Id && Hardware(row);
    }

    internal static DirectInterface[] Available()
    {
        var available = new List<DirectInterface>();
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up || !Guid.TryParse(nic.Id, out var id)) continue;
            try
            {
                var ip = nic.GetIPProperties();
                foreach (var address in ip.UnicastAddresses)
                {
                    var local = address.Address;
                    if (address.DuplicateAddressDetectionState != DuplicateAddressDetectionState.Preferred ||
                        IPAddress.IsLoopback(local) || !ip.GatewayAddresses.Any(g => g.Address.AddressFamily == local.AddressFamily))
                        continue;
                    bool v4 = local.AddressFamily == AddressFamily.InterNetwork;
                    if (!v4 && !DirectImages.Public(local)) continue;
                    int index = v4 ? ip.GetIPv4Properties().Index : ip.GetIPv6Properties().Index;
                    var binding = new DirectInterface(id, index, local);
                    if (binding.Active()) available.Add(binding);
                }
            }
            catch (NetworkInformationException) { } // Adapter changed during enumeration.
        }
        return available.ToArray();
    }

    internal void Bind(Socket socket)
    {
        if (socket.AddressFamily != Source.AddressFamily || !Active()) throw new IOException("Direct connection unavailable.");
        // IP_UNICAST_IF takes a network-order index. IPV6_UNICAST_IF uses host order.
        const SocketOptionName unicastInterface = (SocketOptionName)31;
        bool v4 = socket.AddressFamily == AddressFamily.InterNetwork;
        var level = v4 ? SocketOptionLevel.IP : SocketOptionLevel.IPv6;
        socket.SetSocketOption(level, unicastInterface, v4 ? IPAddress.HostToNetworkOrder(Index) : Index);
        if ((int)socket.GetSocketOption(level, unicastInterface)! != Index) throw new IOException("Interface selection failed.");
        socket.Bind(new IPEndPoint(Source, 0));
    }

    internal bool Matches(Socket socket) => socket.LocalEndPoint is IPEndPoint local && local.Address.Equals(Source) && Active();
}
