using System.Buffers.Binary;
using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace Letter;

// Minimal DNS A query for an already validated IDN hostname. A connected UDP
// socket to the tunnel resolver is the only transport. No search suffixes,
// local hosts file, multicast or automatic retry on another network.
internal static class ImageDns
{
    internal static byte[] Query(string host)
    {
        host=host.TrimEnd('.');
        if (host.Length is <1 or >253) throw new IOException("Invalid hostname.");
        using var buffer=new MemoryStream();
        buffer.Write(RandomNumberGenerator.GetBytes(2));
        buffer.Write([1,0,0,1,0,0,0,0,0,0]);
        foreach (var label in host.Split('.'))
        {
            if (label.Length is <1 or >63 || label.Any(c=>!char.IsAsciiLetterOrDigit(c) && c!='-'))
                throw new IOException("Invalid DNS label.");
            buffer.WriteByte((byte)label.Length);
            buffer.Write(Encoding.ASCII.GetBytes(label));
        }
        buffer.Write([0,0,1,0,1]);
        return buffer.ToArray();
    }

    private static int Short(ReadOnlySpan<byte> bytes) => BinaryPrimitives.ReadUInt16BigEndian(bytes);

    // Skip names without ever following compression pointers. Only addresses
    // in the answer section are considered, and TLS still verifies the host.
    private static bool SkipName(ref ReadOnlySpan<byte> bytes)
    {
        while (!bytes.IsEmpty)
        {
            int size=bytes[0];
            bytes=bytes[1..];
            if (size==0) return true;
            if ((size&192)==192 && !bytes.IsEmpty) { bytes=bytes[1..]; return true; }
            if (size>63 || size>bytes.Length) return false;
            bytes=bytes[size..];
        }
        return false;
    }

    internal static IPAddress[] Answers(ReadOnlySpan<byte> query,ReadOnlySpan<byte> response)
    {
        if (query.Length<17 || response.Length<query.Length || Short(response)!=Short(query) ||
            (response[2]&0xfa)!=0x80 || (response[3]&15)!=0 || Short(response[4..])!=1 ||
            !response[12..query.Length].SequenceEqual(query[12..])) return [];
        int count=Short(response[6..]);
        var data=response[query.Length..];
        var ips=new List<IPAddress>();
        for (int i=0;i<count;i++)
        {
            if (!SkipName(ref data) || data.Length<10) return [];
            int length=Short(data[8..]);
            if (data.Length<10+length) return [];
            if (Short(data)==1 && Short(data[2..])==1 && length==4)
                ips.Add(new IPAddress(data.Slice(10,4)));
            data=data[(10+length)..];
        }
        return ips.Distinct().ToArray();
    }
}
