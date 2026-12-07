using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Net;
using System.Runtime.InteropServices;

internal sealed class TunRoutes : IDisposable
{
    internal const string Address4 = "198.18.239.1", Gateway4 = "198.18.239.2";
    internal const string Address6 = "fd80:4c2b:239::1", Gateway6 = "fd80:4c2b:239::2";
    private readonly List<RouteRow> created = new List<RouteRow>();

    internal void Install(int interface4, int interface6, IEnumerable<IPAddress> peers)
    {
        foreach (Prefix prefix in SessionPrefixes(peers))
        {
            bool ipv4 = prefix.Bytes.Length == 4;
            var row = new RouteRow();
            InitializeIpForwardEntry(ref row);
            row.Index = ipv4 ? interface4 : interface6;
            uint resolved = ConvertInterfaceIndexToLuid(row.Index, out row.Luid);
            if (resolved != 0) throw new Win32Exception((int)resolved);
            row.Destination = new AddressPrefix { Address = SockAddress.From(prefix.Bytes), Length = (byte)prefix.Length };
            row.NextHop = SockAddress.From(IPAddress.Parse(ipv4 ? Gateway4 : Gateway6).GetAddressBytes());
            row.Metric = 0;
            row.Protocol = 3; // MIB_IPPROTO_NETMGMT. This IP Helper entry belongs to the active routing table.
            uint status = CreateIpForwardEntry2(ref row);
            if (status != 0) throw new Win32Exception((int)status);
            created.Add(row);
        }
    }

    internal static IEnumerable<Prefix> SessionPrefixes(IEnumerable<IPAddress> peers)
    {
        var excluded = new List<Prefix> {
            Prefix.Parse("0.0.0.0/8"), Prefix.Parse("10.0.0.0/8"),
            Prefix.Parse("100.64.0.0/10"), Prefix.Parse("127.0.0.0/8"),
            Prefix.Parse("169.254.0.0/16"), Prefix.Parse("172.16.0.0/12"),
            Prefix.Parse("192.168.0.0/16"), Prefix.Parse("224.0.0.0/3")
        };
        foreach (IPAddress peer in peers) excluded.Add(new Prefix(peer, peer.GetAddressBytes().Length * 8));
        return PublicRoutes(excluded);
    }

    internal static IEnumerable<Prefix> PublicRoutes(IEnumerable<Prefix> exclusions)
    {
        var prefixes = new List<Prefix> { Prefix.Parse("0.0.0.0/1"), Prefix.Parse("128.0.0.0/1"), Prefix.Parse("2000::/3") };
        foreach (Prefix exclusion in exclusions)
        {
            var next = new List<Prefix>();
            foreach (Prefix prefix in prefixes) Subtract(prefix, exclusion, next);
            prefixes = next;
        }
        return prefixes;
    }

    private static void Subtract(Prefix prefix, Prefix exclusion, List<Prefix> result)
    {
        if (exclusion.Contains(prefix)) return;
        if (!prefix.Contains(exclusion)) { result.Add(prefix); return; }
        byte[] other = (byte[])prefix.Bytes.Clone();
        other[prefix.Length / 8] |= (byte)(0x80 >> (prefix.Length % 8));
        Subtract(new Prefix(new IPAddress(prefix.Bytes), prefix.Length + 1), exclusion, result);
        Subtract(new Prefix(new IPAddress(other), prefix.Length + 1), exclusion, result);
    }

    public void Dispose()
    {
        for (int i = created.Count - 1; i >= 0; i--)
        {
            var route = created[i];
            DeleteIpForwardEntry2(ref route);
        }
        created.Clear();
    }

    internal static void CheckLayout()
    {
        if (Marshal.SizeOf(typeof(RouteRow)) != 104 || Marshal.SizeOf(typeof(SockAddress)) != 28 ||
            Marshal.OffsetOf(typeof(RouteRow), "NextHop").ToInt32() != 44)
            throw new InvalidOperationException("Invalid Windows route ABI.");
    }

    internal sealed class Prefix
    {
        internal readonly byte[] Bytes;
        internal readonly int Length;
        internal Prefix(IPAddress address, int length)
        {
            Bytes = address.GetAddressBytes();
            Length = length;
        }
        internal static Prefix Parse(string cidr)
        {
            var values = cidr.Split('/');
            return new Prefix(IPAddress.Parse(values[0]), Int32.Parse(values[1]));
        }
        internal bool Contains(Prefix other)
        {
            if (Bytes.Length != other.Bytes.Length || Length > other.Length) return false;
            for (int i = 0; i < Length; i++)
                if (((Bytes[i / 8] ^ other.Bytes[i / 8]) & (0x80 >> (i % 8))) != 0) return false;
            return true;
        }
        public override string ToString() { return new IPAddress(Bytes) + "/" + Length; }
    }

    [StructLayout(LayoutKind.Explicit, Size = 28, Pack = 4)]
    private struct SockAddress
    {
        [FieldOffset(0)] public ushort Family;
        [FieldOffset(4)] public uint V4;
        [FieldOffset(8)] public ulong V6Low;
        [FieldOffset(16)] public ulong V6High;

        internal static SockAddress From(byte[] bytes)
        {
            return bytes.Length == 4 ? new SockAddress { Family = 2, V4 = BitConverter.ToUInt32(bytes, 0) } :
                new SockAddress { Family = 23, V6Low = BitConverter.ToUInt64(bytes, 0), V6High = BitConverter.ToUInt64(bytes, 8) };
        }
    }
    [StructLayout(LayoutKind.Sequential)] private struct AddressPrefix { public SockAddress Address; public byte Length; }
    [StructLayout(LayoutKind.Sequential)]
    private struct RouteRow
    {
        public ulong Luid;
        public int Index;
        public AddressPrefix Destination;
        public SockAddress NextHop;
        public byte SitePrefixLength;
        public uint ValidLifetime, PreferredLifetime, Metric, Protocol;
        public byte Loopback, Autoconfigure, Publish, Immortal;
        public uint Age, Origin;
    }
    [DllImport("iphlpapi.dll", ExactSpelling = true)] private static extern void InitializeIpForwardEntry(ref RouteRow row);
    [DllImport("iphlpapi.dll")] private static extern uint ConvertInterfaceIndexToLuid(int index, out ulong luid);
    [DllImport("iphlpapi.dll")] private static extern uint CreateIpForwardEntry2(ref RouteRow row);
    [DllImport("iphlpapi.dll")] private static extern uint DeleteIpForwardEntry2(ref RouteRow row);
}
