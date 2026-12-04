using System;
using System.Globalization;
using System.Net;
using System.Net.Sockets;

internal sealed class ProxyProfile
{
    internal readonly string Address;
    internal readonly int HttpPort, SocksPort;

    private ProxyProfile(IPAddress address, int httpPort, int socksPort)
    {
        Address = address.ToString();
        HttpPort = httpPort;
        SocksPort = socksPort;
    }

    internal static ProxyProfile Parse(string address, string httpPort, string socksPort)
    {
        IPAddress parsed;
        int http, socks;
        address = address.Trim();
        if (!IPAddress.TryParse(address, out parsed) || parsed.AddressFamily != AddressFamily.InterNetwork ||
            parsed.ToString() != address || IPAddress.IsLoopback(parsed) || parsed.Equals(IPAddress.Any))
            throw new ArgumentException("Укажите выданный IPRoyal IPv4-адрес, например 203.0.113.10.");
        if (!TryPort(httpPort, out http) || !TryPort(socksPort, out socks))
            throw new ArgumentException("Укажите порты HTTP и SOCKS5 от 1 до 65535.");
        return new ProxyProfile(parsed, http, socks);
    }

    internal static ProxyProfile Read(string value)
    {
        string[] parts = value == null ? new string[0] : value.Split('|');
        if (parts.Length != 3) return null;
        try { return Parse(parts[0], parts[1], parts[2]); }
        catch (ArgumentException) { return null; }
    }

    internal string Format()
    {
        return String.Format(CultureInfo.InvariantCulture, "{0}|{1}|{2}", Address, HttpPort, SocksPort);
    }

    private static bool TryPort(string text, out int port)
    {
        return Int32.TryParse(text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out port) &&
            port >= 1 && port <= 65535;
    }
}
