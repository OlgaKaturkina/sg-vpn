using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

internal sealed class ProxyFailure : Exception
{
    internal ProxyFailure(string message, Exception inner = null) : base(message, inner) { }
}

internal sealed class HttpRelay : IDisposable
{
    internal static string UpstreamAddress { get { return Credentials.Profile.Address; } }
    internal static int UpstreamPort { get { return Credentials.Profile.HttpPort; } }
    internal const int PreferredLocalPort = 18791;
    internal const string CheckHost = "www.cloudflare.com";
    internal const string CheckUrl = "https://" + CheckHost + "/cdn-cgi/trace";

    private const int MaxConnections = 128;
    private static readonly Encoding HeaderEncoding = Encoding.GetEncoding(28591);
    private readonly TcpListener listener;
    private readonly IPEndPoint upstream;
    private readonly NetworkCredential credentials;
    private readonly string[] excludedSites;
    private readonly Dictionary<string, IPAddress> internalAddresses;
    private readonly Func<TcpClient, Uri, Task> connectDirect;
    private readonly object gate = new object();
    private readonly HashSet<TcpClient> clients = new HashSet<TcpClient>();
    private bool disposed;

    internal int Port { get; private set; }
    internal string Address { get { return "127.0.0.1:" + Port.ToString(CultureInfo.InvariantCulture); } }

    internal HttpRelay(NetworkCredential credentials, string[] excludedSites = null)
        : this(credentials, new IPEndPoint(IPAddress.Parse(UpstreamAddress), UpstreamPort), PreferredLocalPort, excludedSites) { }

    internal HttpRelay(NetworkCredential credentials, IPEndPoint upstream, int preferredPort, string[] excludedSites = null,
        Func<TcpClient, Uri, Task> connectDirect = null)
    {
        if (credentials == null) throw new ArgumentNullException("credentials");
        this.credentials = credentials;
        this.upstream = upstream;
        this.excludedSites = excludedSites ?? new string[0];
        internalAddresses = SiteExclusions.InternalAddresses(this.excludedSites);
        this.connectDirect = connectDirect ?? ((client, uri) => client.ConnectAsync(uri.IdnHost, uri.Port));
        try { listener = OpenListener(preferredPort); }
        catch (SocketException error)
        {
            if (preferredPort == 0 || (error.SocketErrorCode != SocketError.AddressAlreadyInUse &&
                error.SocketErrorCode != SocketError.AccessDenied)) throw;
            listener = OpenListener(0);
        }
        Port = ((IPEndPoint)listener.LocalEndpoint).Port;
        AcceptClients();
    }

    private static TcpListener OpenListener(int port)
    {
        var socket = new TcpListener(IPAddress.Loopback, port);
        socket.ExclusiveAddressUse = true;
        try { socket.Start(); return socket; }
        catch { socket.Stop(); throw; }
    }

    private async void AcceptClients()
    {
        while (true)
        {
            TcpClient client;
            try { client = await listener.AcceptTcpClientAsync().ConfigureAwait(false); }
            catch (ObjectDisposedException) { return; }
            catch (SocketException) { return; }

            lock (gate)
            {
                if (disposed || clients.Count >= MaxConnections * 2) { client.Close(); continue; }
                clients.Add(client);
            }
            StartServe(client);
        }
    }

    private void StartServe(TcpClient client)
    {
        Serve(client).ContinueWith(t => GC.KeepAlive(t.Exception), TaskContinuationOptions.OnlyOnFaulted);
    }

    private async Task Serve(TcpClient client)
    {
        TcpClient remote = null;
        NetworkStream localStream = null, upstreamStream = null;
        try
        {
            Socket clientSocket = client.Client;
            if (clientSocket == null) return;
            clientSocket.NoDelay = true;
            localStream = new NetworkStream(clientSocket, false);
            Header request;
            using (var limit = new CancellationTokenSource(TimeSpan.FromSeconds(12)))
            using (limit.Token.Register(client.Close))
                request = await Header.Read(localStream).ConfigureAwait(false);
            if (request == null) return;

            string[] line = request.Lines[0].Split(' ');
            bool tunnel = line.Length == 3 && line[0] == "CONNECT";
            Uri destination = null;
            bool valid = line.Length == 3 && (line[2] == "HTTP/1.0" || line[2] == "HTTP/1.1") &&
                (tunnel ? TryAuthority(line[1], out destination) : Uri.TryCreate(line[1], UriKind.Absolute, out destination) &&
                    destination.Scheme == Uri.UriSchemeHttp && destination.UserInfo.Length == 0 && destination.Host.Length != 0);
            if (!valid)
            {
                await Reply(localStream, "400 Bad Request").ConfigureAwait(false);
                return;
            }

            IPAddress internalAddress = null;
            if (destination.HostNameType == UriHostNameType.Dns && SiteExclusions.WebPorts.Contains(destination.Port))
                internalAddresses.TryGetValue(destination.IdnHost.TrimEnd('.'), out internalAddress);
            bool direct = internalAddress != null || SiteExclusions.IsDirect(excludedSites, destination);
            remote = new TcpClient(direct && Socket.OSSupportsIPv6 ? AddressFamily.InterNetworkV6 : upstream.AddressFamily);
            Socket remoteSocket = remote.Client;
            if (direct && remoteSocket.AddressFamily == AddressFamily.InterNetworkV6) remoteSocket.DualMode = true;
            lock (gate)
            {
                if (disposed) return;
                clients.Add(remote);
            }
            Header response = null;
            try
            {
                using (var limit = new CancellationTokenSource(TimeSpan.FromSeconds(9)))
                using (limit.Token.Register(remote.Close))
                {
                    if (internalAddress != null) await remote.ConnectAsync(internalAddress, destination.Port).ConfigureAwait(false);
                    else if (direct) await connectDirect(remote, destination).ConfigureAwait(false);
                    else await remote.ConnectAsync(upstream.Address, upstream.Port).ConfigureAwait(false);
                    remoteSocket.NoDelay = true;
                    upstreamStream = new NetworkStream(remoteSocket, false);
                    if (!tunnel || !direct)
                        await SendRequest(upstreamStream, request, line, tunnel, direct ? destination : null).ConfigureAwait(false);
                    if (tunnel && !direct)
                        response = await Header.Read(upstreamStream).ConfigureAwait(false);
                }
            }
            catch (Exception error)
            {
                if (!IsConnectionError(error)) throw;
                if (upstreamStream != null) upstreamStream.Dispose();
                upstreamStream = null;
            }
            if (upstreamStream == null)
            {
                await Reply(localStream, direct ? "502 Direct Site Unavailable" : "503 Upstream Proxy Unavailable").ConfigureAwait(false);
                return;
            }

            if (tunnel)
            {
                if (!direct)
                {
                    int status = response == null ? 0 : response.StatusCode;
                    if (status < 200 || status >= 300)
                    {
                        string rejection = status == 407 || status == 401 ? "407 Proxy Authentication Required"
                            : status == 403 ? "403 Upstream Proxy Denied" : "502 Upstream Tunnel Failed";
                        await Reply(localStream, rejection).ConfigureAwait(false);
                        return;
                    }
                }
                await Write(localStream, "HTTP/1.1 200 Connection Established\r\n\r\n").ConfigureAwait(false);
                if (!direct) await response.WriteRemainder(localStream).ConfigureAwait(false);
            }

            await request.WriteRemainder(upstreamStream).ConfigureAwait(false);
            var outgoing = Copy(localStream, upstreamStream, remoteSocket);
            var incoming = Copy(upstreamStream, localStream, clientSocket);
            // The upstream response ending closes this session. Client EOF still permits a response.
            await incoming.ConfigureAwait(false);
            client.Close();
            remote.Close();
            await outgoing.ConfigureAwait(false);
        }
        catch (Exception) { }
        finally
        {
            client.Close();
            if (remote != null) remote.Close();
            if (localStream != null) localStream.Dispose();
            if (upstreamStream != null) upstreamStream.Dispose();
            lock (gate)
            {
                clients.Remove(client);
                if (remote != null) clients.Remove(remote);
            }
        }
    }

    private static bool TryAuthority(string authority, out Uri uri)
    {
        uri = null;
        int colon = authority.LastIndexOf(':');
        int port;
        return colon > 0 && Int32.TryParse(authority.Substring(colon + 1), NumberStyles.None, CultureInfo.InvariantCulture, out port)
            && port > 0 && port <= 65535 && authority.IndexOfAny(new[] { '/', '\\', '?', '#', '@' }) < 0
            && Uri.TryCreate("http://" + authority + "/", UriKind.Absolute, out uri)
            && uri.UserInfo.Length == 0 && uri.Host.Length != 0;
    }

    private async Task SendRequest(Stream stream, Header request, string[] line, bool tunnel, Uri directTarget)
    {
        var head = new StringBuilder();
        if (tunnel)
        {
            head.Append("CONNECT ").Append(line[1]).Append(" HTTP/1.1\r\nHost: ").Append(line[1]).Append("\r\n");
        }
        else
        {
            if (directTarget == null) head.Append(request.Lines[0]).Append("\r\n");
            else
            {
                head.Append(line[0]).Append(' ').Append(directTarget.PathAndQuery).Append(' ').Append(line[2])
                    .Append("\r\nHost: ").Append(directTarget.IdnHost);
                if (!directTarget.IsDefaultPort) head.Append(':').Append(directTarget.Port);
                head.Append("\r\n");
            }
            foreach (string field in request.Lines.Skip(1))
            {
                int separator = field.IndexOf(':');
                if (separator < 1 || Char.IsWhiteSpace(field[0])) throw new IOException();
                string name = field.Substring(0, separator);
                if (name.Equals("Proxy-Authorization", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("Proxy-Connection", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("Connection", StringComparison.OrdinalIgnoreCase) ||
                    (directTarget != null && name.Equals("Host", StringComparison.OrdinalIgnoreCase))) continue;
                head.Append(field).Append("\r\n");
            }
            head.Append("Connection: close\r\n");
        }

        if (directTarget != null)
        {
            await Write(stream, head.Append("\r\n").ToString()).ConfigureAwait(false);
            return;
        }

        byte[] raw = Encoding.UTF8.GetBytes(credentials.UserName + ":" + credentials.Password);
        byte[] wire = null;
        try
        {
            head.Append("Proxy-Authorization: Basic ").Append(Convert.ToBase64String(raw)).Append("\r\n\r\n");
            wire = HeaderEncoding.GetBytes(head.ToString());
            await stream.WriteAsync(wire, 0, wire.Length).ConfigureAwait(false);
        }
        finally
        {
            Array.Clear(raw, 0, raw.Length);
            if (wire != null) Array.Clear(wire, 0, wire.Length);
        }
    }

    private static bool IsConnectionError(Exception error)
    {
        return error is IOException || error is SocketException || error is ObjectDisposedException ||
            error is OperationCanceledException || error is InvalidOperationException;
    }

    private static async Task Copy(Stream source, Stream destination, Socket destinationSocket)
    {
        try { await source.CopyToAsync(destination, 16384).ConfigureAwait(false); }
        catch (Exception error) { if (!IsConnectionError(error)) throw; }
        try { destinationSocket.Shutdown(SocketShutdown.Send); }
        catch (Exception error) { if (!IsConnectionError(error)) throw; }
    }

    private static Task Reply(Stream stream, string status)
    {
        return Write(stream, "HTTP/1.1 " + status + "\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
    }

    private static Task Write(Stream stream, string value)
    {
        byte[] bytes = HeaderEncoding.GetBytes(value);
        return stream.WriteAsync(bytes, 0, bytes.Length);
    }

    internal async Task CheckAuthentication(CancellationToken cancellationToken)
    {
        using (var socket = new TcpClient(AddressFamily.InterNetwork))
        using (var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
        using (limit.Token.Register(socket.Close))
        {
            limit.CancelAfter(TimeSpan.FromSeconds(13));
            int status;
            try
            {
                await socket.ConnectAsync(IPAddress.Loopback, Port).ConfigureAwait(false);
                var stream = socket.GetStream();
                const string entry = "www.cloudflare.com:443";
                await Write(stream, "CONNECT " + entry + " HTTP/1.1\r\nHost: " + entry + "\r\n\r\n").ConfigureAwait(false);
                var response = await Header.Read(stream).ConfigureAwait(false);
                status = response == null ? 0 : response.StatusCode;
            }
            catch (Exception error)
            {
                if (!IsConnectionError(error)) throw;
                cancellationToken.ThrowIfCancellationRequested();
                throw new ProxyFailure("Нет ответа от прокси IPRoyal. Проверьте интернет и доступность сервера.", error);
            }

            switch (status)
            {
                case 200: return;
                case 401:
                case 407: throw new ProxyFailure("IPRoyal отклонил логин или пароль (HTTP " + status + "). Проверьте данные заказа.");
                case 403: throw new ProxyFailure("IPRoyal запретил подключение (HTTP 403). Проверьте состояние заказа и доступ.");
                case 503: throw new ProxyFailure("Прокси IPRoyal недоступен (HTTP 503). Проверьте интернет и повторите попытку.");
                default: throw new ProxyFailure(status == 0 ? "Прокси закрыл соединение без ответа HTTP." :
                    "Прокси IPRoyal не открыл HTTPS-туннель для проверки IP (HTTP " + status + ").");
            }
        }
    }

    internal async Task<ExitInfo> CheckExit(CancellationToken cancellationToken, ConnectionLog log = null)
    {
        if (log != null) log.Step("Проверка авторизации IPRoyal");
        await CheckAuthentication(cancellationToken).ConfigureAwait(false);
        if (log != null) log.Step("Проверка внешнего IP через HTTP-прокси");
        var request = (HttpWebRequest)WebRequest.Create(CheckUrl);
        request.Proxy = new WebProxy("http://" + Address, false);
        request.AllowAutoRedirect = false;
        request.KeepAlive = false;
        using (var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
        using (limit.Token.Register(request.Abort))
        {
            limit.CancelAfter(TimeSpan.FromSeconds(12));
            try
            {
                using (var response = (HttpWebResponse)await request.GetResponseAsync().ConfigureAwait(false))
                using (var reader = new StreamReader(response.GetResponseStream()))
                {
                    string address = null, country = null;
                    for (int i = 0; i < 40; i++)
                    {
                        string line = await reader.ReadLineAsync().ConfigureAwait(false);
                        if (line == null) break;
                        if (line.StartsWith("ip=", StringComparison.Ordinal)) address = line.Substring(3).Trim();
                        if (line.StartsWith("loc=", StringComparison.Ordinal)) country = line.Substring(4).Trim();
                    }
                    IPAddress parsed;
                    if (!IPAddress.TryParse(address, out parsed))
                        throw new ProxyFailure("Сервис проверки не вернул внешний IP. Повторите попытку.");
                    return new ExitInfo(parsed.ToString(), country);
                }
            }
            catch (Exception error)
            {
                if (!(error is WebException) && !IsConnectionError(error)) throw;
                cancellationToken.ThrowIfCancellationRequested();
                throw new ProxyFailure("HTTPS-туннель открыт, но сервис проверки IP недоступен. Повторите попытку.", error);
            }
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
            listener.Stop();
            foreach (var client in clients) client.Close();
            clients.Clear();
        }
    }

    private sealed class Header
    {
        private const int MaxBytes = 32768;
        private readonly byte[] buffer;
        private readonly int offset, count;
        internal readonly string[] Lines;

        private Header(byte[] buffer, int end, int length)
        {
            this.buffer = buffer;
            offset = end + 4;
            count = length - offset;
            Lines = HeaderEncoding.GetString(buffer, 0, end).Split(new[] { "\r\n" }, StringSplitOptions.None);
        }

        internal int StatusCode
        {
            get
            {
                string[] line = Lines[0].Split(' ');
                int status;
                return line.Length >= 2 && line[0].StartsWith("HTTP/", StringComparison.Ordinal)
                    && Int32.TryParse(line[1], NumberStyles.None, CultureInfo.InvariantCulture, out status) ? status : 0;
            }
        }

        internal static async Task<Header> Read(Stream stream)
        {
            var buffer = new byte[MaxBytes];
            int length = 0, position = 0;
            while (length < buffer.Length)
            {
                int count = await stream.ReadAsync(buffer, length, buffer.Length - length).ConfigureAwait(false);
                if (count == 0) return null;
                length += count;
                for (; position <= length - 4; position++)
                    if (buffer[position] == 13 && buffer[position + 1] == 10 &&
                        buffer[position + 2] == 13 && buffer[position + 3] == 10)
                        return new Header(buffer, position, length);
            }
            throw new IOException();
        }

        internal Task WriteRemainder(Stream output)
        {
            return count == 0 ? Task.FromResult(0) : output.WriteAsync(buffer, offset, count);
        }
    }
}

internal sealed class ExitInfo
{
    internal readonly string Address, Country;
    internal ExitInfo(string address, string country)
    {
        Address = address;
        Country = country != null && country.Length == 2 &&
            country.All(character => character >= 'A' && character <= 'Z') ? country : null;
    }
}
