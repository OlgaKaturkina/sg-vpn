using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Net;
using System.Runtime.InteropServices;

internal sealed class TunSessionGuard : IDisposable
{
    private static readonly Guid Connect4 = new Guid("c38d57d1-05a7-4c33-904f-7fbceee60e82");
    private static readonly Guid Connect6 = new Guid("4a72393b-319f-44bc-84c3-ba54dcb3b6b4");
    private static readonly Guid InterfaceIndex = new Guid("667fd755-d695-434a-8af5-d3835a1259bc");
    private static readonly Guid RemotePort = new Guid("c35a604d-d22b-4e1a-91b4-68f674ee674b");
    private static readonly Guid RemoteAddress = new Guid("b235ae9a-1d64-49b8-a44c-5ff3d9095045");
    private static readonly Guid Protocol = new Guid("3971ef2b-623e-4f9a-8cb1-6e79b806b9a7");
    private static readonly Guid AppId = new Guid("d78e1e87-8644-4ea5-9437-d809ecefc971");
    private const uint Permit = 0x1002, Block = 0x1001;
    private IntPtr engine;

    internal TunSessionGuard(int index4, int index6, string carrierEngine, string tunnelEngine, int proxyPort,
        IEnumerable<IPAddress> carrierPeers, int direct4, int direct6, int embeddedPort = 0, bool carrierUsesUdp = true,
        TunnelEndpoint ipv6Exit = null, bool directApps = false)
    {
        CheckLayout();
        var session = new Session { Flags = 1, Timeout = 4500, Display = new Display { Name = "SG VPN Kill Switch session" } };
        Check(FwpmEngineOpen0(IntPtr.Zero, 10, IntPtr.Zero, ref session, out engine));
        try
        {
            Check(FwpmTransactionBegin0(engine, 0));
            var sublayer = new Sublayer { Key = Guid.NewGuid(), Display = new Display { Name = "SG VPN Kill Switch" }, Weight = 65000 };
            Check(FwpmSubLayerAdd0(engine, ref sublayer, IntPtr.Zero));
            using (var buffers = new RuleBuffers())
            {
                var carrier = buffers.Process(carrierEngine);
                var tunnel = buffers.Process(tunnelEngine);
                Add(sublayer.Key, Connect4, "TUN IPv4", Permit, 15, Number(InterfaceIndex, 3, index4));
                Add(sublayer.Key, Connect6, "TUN IPv6", Permit, 15, Number(InterfaceIndex, 3, index6));
                AllowDirectSites(sublayer.Key, Connect4, direct4, tunnel);
                AllowDirectSites(sublayer.Key, Connect6, direct6, tunnel);
                if (directApps)
                {
                    AllowDirectApps(sublayer.Key, Connect4, direct4, tunnel);
                    AllowDirectApps(sublayer.Key, Connect6, direct6, tunnel);
                }
                var loopback = buffers.Network("127.0.0.1/32");
                var localPort = Number(RemotePort, 2, proxyPort);
                Add(sublayer.Key, Connect4, "SG VPN to local carrier", Permit, 15, loopback, localPort, tunnel);
                Add(sublayer.Key, Connect4, "Local carrier reserved for SG VPN", Block, 13, loopback, localPort);
                foreach (IPAddress peer in carrierPeers)
                {
                    bool v6 = peer.GetAddressBytes().Length == 16;
                    var address = buffers.Network(peer + (v6 ? "/128" : "/32"));
                    if (embeddedPort == 0)
                        Add(sublayer.Key, v6 ? Connect6 : Connect4, "Amnezia transport", Permit, 14,
                            carrier, address, Number(Protocol, 1, 6));
                    else
                        AllowEmbeddedPeer(sublayer.Key, carrier, address, v6, embeddedPort, carrierUsesUdp, direct4, direct6);
                }
                if (ipv6Exit != null)
                    AllowEmbeddedPeer(sublayer.Key, carrier, buffers.Network(ipv6Exit.Address + "/32"), false,
                        ipv6Exit.Port, ipv6Exit.UsesUdp, direct4, direct6);

                foreach (var family in new[] { Connect4, Connect6 })
                {
                    foreach (int port in new[] { 53, 853 })
                        Add(sublayer.Key, family, "No public DNS outside SG VPN", Block, 12, Number(RemotePort, 2, port));
                    Add(sublayer.Key, family, "Block outside supported paths", Block, 1);
                }
                foreach (string network in new[] { "10.0.0.0/8", "100.64.0.0/10", "127.0.0.0/8", "169.254.0.0/16",
                    "172.16.0.0/12", "192.168.0.0/16", "224.0.0.0/24", "255.255.255.255/32",
                    "::1/128", "fc00::/7", "fe80::/10", "ff02::/16" })
                    Add(sublayer.Key, network.Contains(":") ? Connect6 : Connect4, "Local network", Permit, 8, buffers.Network(network));
            }
            Check(FwpmTransactionCommit0(engine));
        }
        catch { Dispose(); throw; }
    }

    private void AllowEmbeddedPeer(Guid scope, Condition carrier, Condition address, bool v6, int port, bool udp,
        int direct4, int direct6)
    {
        Add(scope, v6 ? Connect6 : Connect4, "Встроенный туннель SG VPN", Permit, 14,
            carrier, address, Number(Protocol, 1, udp ? 17 : 6), Number(RemotePort, 2, port),
            Number(InterfaceIndex, 3, v6 ? direct6 : direct4));
    }

    private void AllowDirectApps(Guid scope, Guid layer, int index, Condition tunnel)
    {
        // The TUN engine matches the original executable. Never grant a physical-interface
        // exemption to that executable itself. DNS blocks (weight 12) still take precedence.
        if (index == 0) return;
        foreach (int protocol in new[] { 6, 17 })
            Add(scope, layer, "Direct application relay", Permit, 10, tunnel,
                Number(InterfaceIndex, 3, index), Number(Protocol, 1, protocol));
    }

    private void AllowDirectSites(Guid scope, Guid layer, int index, Condition tunnel)
    {
        if (index == 0) return;
        var nic = Number(InterfaceIndex, 3, index);
        foreach (int port in SiteExclusions.WebPorts)
            Add(scope, layer, "Direct sites TCP", Permit, 14, nic, tunnel, Number(RemotePort, 2, port), Number(Protocol, 1, 6));
        Add(scope, layer, "Direct sites QUIC", Permit, 14, nic, tunnel, Number(RemotePort, 2, 443), Number(Protocol, 1, 17));
    }

    private static Condition Number(Guid field, uint type, int value)
    {
        return new Condition { Field = field, Value = new Value { Type = type, Data = new IntPtr(value) } };
    }

    private void Add(Guid scope, Guid layer, string name, uint action, byte priority, params Condition[] values)
    {
        IntPtr conditions = values.Length == 0 ? IntPtr.Zero : Marshal.AllocHGlobal(40 * values.Length);
        try
        {
            for (int i = 0; i < values.Length; i++)
                Marshal.StructureToPtr(values[i], IntPtr.Add(conditions, 40 * i), false);
            var filter = new Filter { Key = Guid.NewGuid(), Layer = layer, Sublayer = scope,
                Display = new Display { Name = "SG VPN: " + name },
                Weight = new Value { Type = 1, Data = new IntPtr(priority) },
                Count = (uint)values.Length, Conditions = conditions, Action = new Action { Type = action } };
            ulong id;
            Check(FwpmFilterAdd0(engine, ref filter, IntPtr.Zero, out id));
        }
        finally { Marshal.FreeHGlobal(conditions); }
    }

    private sealed class RuleBuffers : IDisposable
    {
        private readonly List<IntPtr> arrays = new List<IntPtr>(), blobs = new List<IntPtr>();

        internal Condition Process(string image)
        {
            IntPtr blob;
            Check(FwpmGetAppIdFromFileName0(image, out blob));
            blobs.Add(blob);
            return new Condition { Field = AppId, Value = new Value { Type = 12, Data = blob } };
        }

        internal Condition Network(string cidr)
        {
            var prefix = TunRoutes.Prefix.Parse(cidr);
            bool v6 = prefix.Bytes.Length == 16;
            IntPtr data = Marshal.AllocHGlobal(v6 ? 17 : 8);
            arrays.Add(data);
            if (v6)
            {
                Marshal.Copy(prefix.Bytes, 0, data, 16);
                Marshal.WriteByte(data, 16, (byte)prefix.Length);
            }
            else
            {
                uint address = 0;
                foreach (byte unit in prefix.Bytes) address = (address << 8) | unit;
                uint mask = UInt32.MaxValue << (32 - prefix.Length);
                Marshal.WriteInt32(data, unchecked((int)(address & mask)));
                Marshal.WriteInt32(data, 4, unchecked((int)mask));
            }
            return new Condition { Field = RemoteAddress, Value = new Value { Type = v6 ? 0x101u : 0x100u, Data = data } };
        }

        public void Dispose()
        {
            foreach (IntPtr array in arrays) Marshal.FreeHGlobal(array);
            foreach (IntPtr blob in blobs)
            {
                IntPtr pointer = blob;
                FwpmFreeMemory0(ref pointer);
            }
        }
    }

    internal static void CheckLayout()
    {
        if (Marshal.SizeOf(typeof(Condition)) != 40 || Marshal.SizeOf(typeof(Filter)) != 200 ||
            Marshal.SizeOf(typeof(Sublayer)) != 72 || Marshal.SizeOf(typeof(Session)) != 72)
            throw new InvalidOperationException("Invalid Windows Filtering Platform ABI.");
    }

    private static void Check(uint result)
    {
        if (result != 0) throw new Win32Exception(unchecked((int)result), "WFP 0x" + result.ToString("x8"));
    }

    public void Dispose()
    {
        if (engine == IntPtr.Zero) return;
        FwpmEngineClose0(engine);
        engine = IntPtr.Zero;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] private struct Display { public string Name, Description; }
    [StructLayout(LayoutKind.Sequential)] private struct Session {
        public Guid Key; public Display Display; public uint Flags, Timeout, ProcessId;
        public IntPtr Sid, UserName; public int KernelMode;
    }
    [StructLayout(LayoutKind.Sequential)] private struct Blob { public uint Length; public IntPtr Data; }
    [StructLayout(LayoutKind.Sequential)] private struct Value { public uint Type; public IntPtr Data; }
    [StructLayout(LayoutKind.Sequential)] private struct Condition { public Guid Field; public uint Match; public Value Value; }
    [StructLayout(LayoutKind.Sequential)] private struct Action { public uint Type; public Guid Callout; }
    [StructLayout(LayoutKind.Explicit, Size = 16)] private struct FilterContext { [FieldOffset(0)] public ulong Raw; }
    [StructLayout(LayoutKind.Sequential)] private struct Sublayer {
        public Guid Key; public Display Display; public uint Flags; public IntPtr Provider; public Blob ProviderData; public ushort Weight;
    }
    [StructLayout(LayoutKind.Sequential)] private struct Filter {
        public Guid Key; public Display Display; public uint Flags; public IntPtr Provider; public Blob ProviderData;
        public Guid Layer, Sublayer; public Value Weight; public uint Count; public IntPtr Conditions;
        public Action Action; public FilterContext Context; public IntPtr Reserved; public ulong FilterId; public Value EffectiveWeight;
    }
    [DllImport("fwpuclnt.dll")] private static extern uint FwpmEngineOpen0(IntPtr server, uint auth, IntPtr identity, ref Session session, out IntPtr result);
    [DllImport("fwpuclnt.dll")] private static extern uint FwpmEngineClose0(IntPtr engine);
    [DllImport("fwpuclnt.dll")] private static extern uint FwpmTransactionBegin0(IntPtr engine, uint flags);
    [DllImport("fwpuclnt.dll")] private static extern uint FwpmTransactionCommit0(IntPtr engine);
    [DllImport("fwpuclnt.dll")] private static extern uint FwpmSubLayerAdd0(IntPtr engine, ref Sublayer scope, IntPtr descriptor);
    [DllImport("fwpuclnt.dll")] private static extern uint FwpmFilterAdd0(IntPtr engine, ref Filter filter, IntPtr descriptor, out ulong index);
    [DllImport("fwpuclnt.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint FwpmGetAppIdFromFileName0(string fileName, out IntPtr app);
    [DllImport("fwpuclnt.dll")] private static extern void FwpmFreeMemory0(ref IntPtr pointer);
}
