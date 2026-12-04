using System;
using System.Drawing;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

internal static class AntigravityDiagnostics
{
    internal static readonly string[] Hosts =
    {
        "accounts.google.com", "oauth2.googleapis.com", "aicode.googleapis.com", "cloudcode-pa.googleapis.com"
    };

    internal sealed class Result
    {
        internal readonly string Host, Dns, Https;
        internal Result(string host, string dns, string https) { Host = host; Dns = dns; Https = https; }
    }

    internal static async Task<Result> Probe(string host, string proxy, CancellationToken token)
    {
        var dns = ProbeDns(host, token);
        var https = ProbeHttps(host, proxy, token);
        await Task.WhenAll(dns, https).ConfigureAwait(false);
        return new Result(host, dns.Result, https.Result);
    }

    private static async Task<string> ProbeDns(string host, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var lookup = Lookup(host);
        if (await Task.WhenAny(lookup, Task.Delay(TimeSpan.FromSeconds(6), token)).ConfigureAwait(false) == lookup)
            return await lookup.ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        return "Тайм-аут";
    }

    private static async Task<string> Lookup(string host)
    {
        try
        {
            var addresses = await Dns.GetHostAddressesAsync(host).ConfigureAwait(false);
            return addresses.Length == 0 ? "Нет адресов" : "Адрес получен";
        }
        catch (SocketException error)
        {
            return error.SocketErrorCode == SocketError.HostNotFound ? "Имя не найдено" :
                error.SocketErrorCode == SocketError.NoData ? "Нет адресов" : "DNS " + error.SocketErrorCode;
        }
    }

    private static async Task<string> ProbeHttps(string host, string proxy, CancellationToken token)
    {
        var request = (HttpWebRequest)WebRequest.Create("https://" + host + "/");
        request.Proxy = proxy == null ? null : new WebProxy(proxy);
        request.AllowAutoRedirect = false;
        request.KeepAlive = false;
        using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(token))
        using (deadline.Token.Register(request.Abort))
        {
            deadline.CancelAfter(TimeSpan.FromSeconds(8));
            try
            {
                using (var response = (HttpWebResponse)await request.GetResponseAsync().ConfigureAwait(false))
                    return "HTTP " + (int)response.StatusCode;
            }
            catch (WebException error)
            {
                using (var response = error.Response as HttpWebResponse)
                {
                    token.ThrowIfCancellationRequested();
                    if (response != null) return "HTTP " + (int)response.StatusCode;
                }
                if (deadline.IsCancellationRequested || error.Status == WebExceptionStatus.Timeout) return "Тайм-аут";
                if (error.Status == WebExceptionStatus.NameResolutionFailure) return "Ошибка DNS";
                if (error.Status == WebExceptionStatus.ProxyNameResolutionFailure) return "Ошибка DNS прокси";
                if (error.Status == WebExceptionStatus.TrustFailure || error.Status == WebExceptionStatus.SecureChannelFailure)
                    return "Ошибка TLS";
                if (error.Status == WebExceptionStatus.ConnectFailure) return "Нет соединения";
                return error.Status.ToString();
            }
        }
    }
}

internal sealed class AntigravityCheckWindow : Form
{
    private readonly string proxy, route;
    private readonly ListView results;
    private readonly Label status;
    private readonly SoftButton run;
    private CancellationTokenSource pending;

    internal AntigravityCheckWindow(string proxy, string route)
    {
        this.proxy = proxy;
        this.route = route;
        Text = "Диагностика Antigravity";
        ClientSize = new Size(564, 313);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        MinimizeBox = MaximizeBox = false;
        AutoScaleMode = AutoScaleMode.Dpi;
        BackColor = SgColors.Paper;
        ForeColor = SgColors.Ink;
        Font = new Font("Segoe UI", 10);

        SgWindow.Label(this, "DNS Windows и доступность Google", 22, 17, 520, 32).Font =
            new Font("Segoe UI", 15, FontStyle.Bold);
        SgWindow.Label(this, route, 24, 56, 516, 24).ForeColor = SgColors.Muted;
        results = new ListView
        {
            View = View.Details, FullRowSelect = true, MultiSelect = false, HeaderStyle = ColumnHeaderStyle.Nonclickable,
            BackColor = SgColors.Paper, ForeColor = SgColors.Ink, AccessibleName = "Результаты диагностики Antigravity"
        };
        results.Columns.Add("Домен", 250);
        results.Columns.Add("DNS Windows", 116);
        results.Columns.Add("HTTPS", 146);
        SgWindow.Add(this, results, 24, 88, 516, 108);
        status = SgWindow.Label(this, "", 24, 208, 516, 40);
        status.ForeColor = SgColors.Muted;
        run = SgWindow.Button(this, "Проверить снова", null, 24, 257, 179, 38, false);
        run.Click += Run;
        var close = SgWindow.Button(this, "Закрыть", null, 408, 257, 132, 38, false);
        close.Click += delegate { Close(); };
        CancelButton = close;
        Shown += Run;
        Disposed += delegate { if (pending != null) pending.Cancel(); };
    }

    private async void Run(object sender, EventArgs args)
    {
        if (pending != null) return;
        var operation = new CancellationTokenSource();
        pending = operation;
        run.Enabled = false;
        status.Text = "Проверяем DNS и HTTPS…";
        results.Items.Clear();
        foreach (string host in AntigravityDiagnostics.Hosts)
            results.Items.Add(new ListViewItem(new[] { host, "Проверяем…", "Проверяем…" }));
        var log = new ConnectionLog("Диагностика Antigravity");
        log.Step(route);
        try
        {
            var checkedHosts = await Task.WhenAll(AntigravityDiagnostics.Hosts.Select(host =>
                AntigravityDiagnostics.Probe(host, proxy, operation.Token)));
            if (IsDisposed) return;
            for (int i = 0; i < checkedHosts.Length; i++)
            {
                var result = checkedHosts[i];
                results.Items[i].SubItems[1].Text = result.Dns;
                results.Items[i].SubItems[2].Text = result.Https;
                log.Record(result.Host + " · DNS " + result.Dns + " · HTTPS " + result.Https);
            }
            status.Text = "Код HTTP означает, что получен ответ. Вход и ответы модели проверяются в Antigravity.";
        }
        catch (OperationCanceledException) { }
        finally
        {
            pending = null;
            operation.Dispose();
            if (!IsDisposed) run.Enabled = true;
        }
    }
}
