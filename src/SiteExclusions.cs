using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;

internal static class SiteExclusions
{
    private const int MaxSites = 128;
    internal const int MaxTextLength = 32768;
    internal const string DirectDomainSuffix = ".ru";
    internal static readonly int[] WebPorts = { 80, 443 };
    private static readonly char[] UrlDelimiters = { '/', '?', '#' };
    internal static readonly string DirectoryPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SG VPN Public");
    private static readonly string ListPath = Path.Combine(DirectoryPath, "SiteExclusions.txt");
    internal static readonly string CachePath = Path.Combine(DirectoryPath, "SiteAddresses.db");

    internal static string ReadText()
    {
        if (!File.Exists(ListPath)) return "";
        if (new FileInfo(ListPath).Length > MaxTextLength * 4L) throw new IOException("Site list is too large.");
        return File.ReadAllText(ListPath, Encoding.UTF8);
    }

    internal static void Save(string[] domains)
    {
        SaveList(ListPath, domains);
    }

    internal static void SaveList(string path, string[] lines)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllLines(temp, lines, new UTF8Encoding(false));
            if (File.Exists(path)) File.Replace(temp, path, null);
            else File.Move(temp, path);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    internal static string[] Parse(string text)
    {
        if (text.Length > MaxTextLength) throw new ProxyFailure("Список исключений слишком длинный.");
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var entries = new List<string>();
        var overrides = new Dictionary<string, IPAddress>(StringComparer.OrdinalIgnoreCase);
        string[] lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            string entry = lines[i].Trim();
            if (entry.Length == 0 || entry.Equals(DirectDomainSuffix, StringComparison.OrdinalIgnoreCase) ||
                entry.Equals("*" + DirectDomainSuffix, StringComparison.OrdinalIgnoreCase)) continue;
            string target;
            int separator = entry.IndexOf('=');
            int urlDelimiter = entry.IndexOfAny(UrlDelimiters);
            if (separator >= 0 && (urlDelimiter < 0 || separator < urlDelimiter))
            {
                string name = entry.Substring(0, separator).Trim();
                if (Uri.CheckHostName(name) != UriHostNameType.Dns) throw InvalidSite(i);
                string domain = ParseDomain(name, i);
                IPAddress address;
                if (!TryInternalAddress(entry.Substring(separator + 1).Trim(), out address))
                    throw new ProxyFailure("В строке " + (i + 1) + " укажите внутренний IPv4 или IPv6 без порта и маски.");
                IPAddress previous;
                if (overrides.TryGetValue(domain, out previous) && !address.Equals(previous))
                    throw new ProxyFailure("В строке " + (i + 1) + " для этого домена уже указан другой внутренний IP.");
                overrides[domain] = address;
                target = domain + " = " + address;
            }
            else
            {
                TunRoutes.Prefix prefix;
                target = TryAddressRange(entry, out prefix) ? prefix.ToString() : ParseDomain(entry, i);
            }
            if (seen.Add(target)) entries.Add(target);
            if (entries.Count > MaxSites) throw new ProxyFailure("Можно добавить до " + MaxSites + " исключений.");
        }
        return entries.ToArray();
    }

    internal static Dictionary<string, IPAddress> InternalAddresses(IEnumerable<string> entries)
    {
        // Parse has already normalized and checked the saved overrides.
        var addresses = new Dictionary<string, IPAddress>(StringComparer.OrdinalIgnoreCase);
        foreach (string entry in entries)
        {
            int separator = entry.IndexOf('=');
            if (separator >= 0)
                addresses[entry.Substring(0, separator).TrimEnd()] = IPAddress.Parse(entry.Substring(separator + 1).Trim());
        }
        return addresses;
    }

    private static bool TryInternalAddress(string value, out IPAddress address)
    {
        if (value.IndexOf('%') >= 0 || !IPAddress.TryParse(value, out address))
        {
            address = null;
            return false;
        }
        byte[] bytes = address.GetAddressBytes();
        if (address.AddressFamily == AddressFamily.InterNetworkV6) return (bytes[0] & 0xfe) == 0xfc;
        return value == address.ToString() &&
            (bytes[0] == 10 || (bytes[0] == 172 && bytes[1] >= 16 && bytes[1] <= 31) ||
            (bytes[0] == 192 && bytes[1] == 168));
    }

    private static string ParseDomain(string entry, int index)
    {
        if (entry.StartsWith("*.", StringComparison.Ordinal)) entry = entry.Substring(2);
        if (entry.IndexOf("://", StringComparison.Ordinal) < 0) entry = "https://" + entry;
        Uri uri;
        if (!Uri.TryCreate(entry, UriKind.Absolute, out uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) ||
            uri.UserInfo.Length != 0 || uri.HostNameType != UriHostNameType.Dns)
            throw InvalidSite(index);
        if (!WebPorts.Contains(uri.Port))
            throw new ProxyFailure("В строке " + (index + 1) + " указан нестандартный порт. Поддерживаются порты 80 и 443.");
        string domain;
        try { domain = new IdnMapping { UseStd3AsciiRules = true }.GetAscii(uri.DnsSafeHost.TrimEnd('.')).ToLowerInvariant(); }
        catch (ArgumentException) { throw InvalidSite(index); }
        if (domain.IndexOf('.') < 0 || domain.Length > 253) throw InvalidSite(index);
        if (domain == HttpRelay.CheckHost) throw new ProxyFailure("Адрес " + HttpRelay.CheckHost + " используется для проверки IP через SG VPN.");
        return domain;
    }

    internal static bool IsDirect(string[] domains, Uri target)
    {
        if (!WebPorts.Contains(target.Port)) return false;
        if (target.HostNameType == UriHostNameType.IPv4 || target.HostNameType == UriHostNameType.IPv6)
        {
            TunRoutes.Prefix address;
            if (!TryAddressRange(target.DnsSafeHost, out address) || address.ToString() == SystemTunnel.CheckAddress + "/32")
                return false;
            return domains.Any(item => IsAddressRange(item) && TunRoutes.Prefix.Parse(item).Contains(address));
        }
        if (target.HostNameType != UriHostNameType.Dns) return false;
        string host;
        try { host = target.IdnHost.TrimEnd('.'); }
        catch (UriFormatException) { return false; }
        return !host.Equals(HttpRelay.CheckHost, StringComparison.OrdinalIgnoreCase) &&
            (host.EndsWith(DirectDomainSuffix, StringComparison.OrdinalIgnoreCase) || domains.Any(domain =>
                host.Equals(domain, StringComparison.OrdinalIgnoreCase) || host.EndsWith("." + domain, StringComparison.OrdinalIgnoreCase)));
    }

    internal static bool IsAddressRange(string entry) { return entry.IndexOf('/') >= 0; }

    private static bool TryAddressRange(string entry, out TunRoutes.Prefix prefix)
    {
        prefix = null;
        int slash = entry.IndexOf('/');
        string host = (slash < 0 ? entry : entry.Substring(0, slash)).Trim('[', ']');
        IPAddress address;
        if ((host.IndexOf('.') < 0 && host.IndexOf(':') < 0) || host.IndexOf('%') >= 0 ||
            !IPAddress.TryParse(host, out address)) return false;
        int maxLength = address.AddressFamily == AddressFamily.InterNetwork ? 32 : 128;
        int length = maxLength;
        if (slash >= 0 && (!Int32.TryParse(entry.Substring(slash + 1), NumberStyles.None, CultureInfo.InvariantCulture, out length) ||
            length > maxLength)) return false;
        byte[] network = address.GetAddressBytes();
        for (int bit = length; bit < maxLength; bit++)
            network[bit / 8] &= (byte)~(0x80 >> (bit % 8));
        prefix = new TunRoutes.Prefix(new IPAddress(network), length);
        return true;
    }

    private static ProxyFailure InvalidSite(int index)
    {
        return new ProxyFailure("Проверьте строку " + (index + 1) + ". Укажите домен или IP-адрес.");
    }
}
