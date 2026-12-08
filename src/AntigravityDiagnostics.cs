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
        ClientSize = new Size(584, 368);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        MinimizeBox = MaximizeBox = false;
        DoubleBuffered = true;
        AutoScaleMode = AutoScaleMode.Dpi;
        BackColor = SgColors.Canvas;
        ForeColor = SgColors.Ink;
        Font = SgFonts.Text(9.5f);
        Win11Chrome.Apply(this);

        var heading = SgWindow.Label(this, "DNS Windows и доступность Google", 24, 18, 536, 28);
        heading.Font = SgFonts.Display(14f);
        heading.BackColor = SgColors.Canvas;
        var subtitle = SgWindow.Label(this, route, 24, 50, 536, 22);
        subtitle.ForeColor = SgColors.Muted;
        subtitle.BackColor = SgColors.Canvas;

        results = new ListView
        {
            View = View.Details, FullRowSelect = true, MultiSelect = false, HeaderStyle = ColumnHeaderStyle.Nonclickable,
            BorderStyle = BorderStyle.None, BackColor = SgColors.White, ForeColor = SgColors.Ink,
            Font = SgFonts.Text(9.5f), AccessibleName = "Результаты диагностики Antigravity"
        };
        results.Columns.Add("Домен", 254);
        results.Columns.Add("DNS Windows", 126);
        results.Columns.Add("HTTPS", 130);
        SgWindow.Add(this, results, 34, 92, 516, 132);

        status = SgWindow.Label(this, "", 24, 246, 536, 40);
        status.ForeColor = SgColors.Muted;
        status.BackColor = SgColors.Canvas;

        run = SgWindow.Button(this, "Проверить снова", "refresh", 24, 316, 186, 36, true);
        run.BackdropColor = SgColors.FooterBar;
        run.Click += Run;
        var close = SgWindow.Button(this, "Закрыть", null, 432, 316, 128, 36, false);
        close.BackdropColor = SgColors.FooterBar;
        close.Click += delegate { Close(); };
        CancelButton = close;
        Shown += Run;
        Disposed += delegate { if (pending != null) pending.Cancel(); };
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        SgPaint.DrawCard(e.Graphics, new Rectangle(24, 82, 536, 152), 8);
        SgPaint.DrawFooterBar(e.Graphics, ClientRectangle, 68);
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
        {
            var item = new ListViewItem(new[] { host, "Проверяем…", "Проверяем…" });
            item.UseItemStyleForSubItems = false;
            item.SubItems[1].ForeColor = SgColors.Muted;
            item.SubItems[2].ForeColor = SgColors.Muted;
            results.Items.Add(item);
        }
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
                var item = results.Items[i];
                item.SubItems[1].Text = result.Dns;
                item.SubItems[1].ForeColor = result.Dns == "Адрес получен" ? SgColors.SuccessInk : SgColors.ErrorInk;
                item.SubItems[2].Text = result.Https;
                item.SubItems[2].ForeColor = result.Https.StartsWith("HTTP ", StringComparison.Ordinal) ? SgColors.SuccessInk : SgColors.ErrorInk;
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
