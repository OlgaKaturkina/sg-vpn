using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

[assembly: AssemblyTitle("SG VPN")]
[assembly: AssemblyProduct("SG VPN")]
[assembly: AssemblyDescription("HTTP proxy client for the dedicated Singapore exit")]
[assembly: AssemblyVersion("1.0.0.0")]
[assembly: AssemblyFileVersion("2.0.8.0")]

internal sealed class SgWindow : Form
{
    private enum StatusTone
    {
        Idle,
        Connecting,
        Connected,
        Outage,
        Error
    }

    private static readonly Color Accent = SgColors.Red;
    private static readonly Color Paper = SgColors.Canvas;
    private static readonly Color Ink = SgColors.Ink;
    private static readonly Color Muted = SgColors.Muted;
    private readonly DoubleBufferedPanel sidebar;
    private readonly ConnectionSettingsDialog settings;
    private readonly Label state, detail, exit, endpoint, notice;
    private readonly DoubleBufferedPanel clientPanel;
    private readonly Label codexStatus, antigravityStatus;
    private readonly PictureBox codexIcon, antigravityIcon;
    private readonly SoftButton closeAssistants;
    private bool checkingClients, closingAssistants;
    private readonly SoftButton toggle, releaseLock, openBrowser, check, editCredentials, importTransport;
    private readonly SoftButton closeApp;
    private readonly SoftButton checkAntigravity, updateButton;
    private readonly FluentComboBox browserChoice, mode;
    private readonly FluentComboBox countryChoice, protocolChoice, vpnExitChoice;
    private readonly DoubleBufferedPanel browserPanel, transportPanel;
    private readonly Label transportHint;
    private readonly CheckBox singaporeTimeZone;
    private readonly SessionTimeZone sessionTimeZone = new SessionTimeZone();
    private bool loadingTimeZone;
    private bool timeZoneReady;
    private readonly TransportProfileStore profileStore = new TransportProfileStore();
    private TransportCatalog catalog;
    private string profileError;
    private bool fillingProfiles;
    private readonly Label upstream;
    private readonly System.Windows.Forms.Timer monitor;
    private readonly NotifyIcon trayIcon;
    private readonly string profileRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "SG VPN Public", "Browser");
    private HttpRelay relay;
    private SystemTunnel tunnel;
    private BrowserSession browser;
    private AntigravityCheckWindow diagnostics;
    private ReleaseUpdate availableUpdate;
    private CancellationTokenSource updateOperation;
    internal ReleaseUpdate UpdateToInstall { get; private set; }
    internal string UpdateInstaller { get; private set; }
    private CancellationTokenSource pending;
    private CancellationTokenSource ipCheck;
    private ExitInfo verified;
    private ConnectionLog activeLog;
    private StatusTone statusTone = StatusTone.Idle;
    private bool closing;
    private bool exitRequested;
    private bool stopping;
    private bool interrupted;
    private DateTime nextCarrierCheck;
    private DateTime nextExitCheck;
    private bool checkingCarrier;
    private int exitFailures;

    private bool SystemMode { get { return mode.SelectedIndex > 0; } }
    private bool EmbeddedMode { get { return mode.SelectedIndex == 1; } }
    private Form SettingsOwner { get { return settings.Visible ? (Form)settings : this; } }

    internal SgWindow(bool connectSystem = false, bool connectHttp = false, bool legacy = false)
    {
        Text = "SG VPN";
        ClientSize = new Size(800, 526);
        FormBorderStyle = FormBorderStyle.FixedSingle;
        StartPosition = FormStartPosition.CenterScreen;
        MaximizeBox = false;
        DoubleBuffered = true;
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = SgFonts.Text(9.5f);
        ForeColor = Ink;
        BackColor = Paper;
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        Win11Chrome.Apply(this);

        sidebar = new DoubleBufferedPanel { BackColor = Paper, ForeColor = Ink };
        sidebar.Paint += PaintSidebar;
        Add(this, sidebar, 0, 0, 276, 526);

        var mark = new PictureBox { Image = Symbols.Brand(88), SizeMode = PictureBoxSizeMode.Zoom, BackColor = Paper };
        Add(sidebar, mark, 22, 20, 44, 44);
        var title = Label(sidebar, "SG VPN", 76, 18, 180, 30);
        title.Font = SgFonts.Display(16.5f);
        title.BackColor = Paper;
        var subtitle = Label(sidebar, "Сингапур · IPRoyal ISP", 76, 47, 180, 20);
        subtitle.Font = SgFonts.Text(9f);
        subtitle.ForeColor = Muted;
        subtitle.BackColor = Paper;
        var version = Label(sidebar, "Версия " + ReleaseUpdate.InstalledVersion.ToString(3), 76, 67, 180, 20);
        version.Font = SgFonts.Text(9f);
        version.ForeColor = Muted;
        version.BackColor = Paper;

        state = Label(sidebar, "", 36, 146, 204, 34);
        state.Font = SgFonts.Display(14f);
        state.BackColor = SgColors.White;
        state.ForeColor = Ink;
        detail = Label(sidebar, "", 36, 184, 204, 96);
        detail.Font = SgFonts.Text(9.5f);
        detail.ForeColor = Muted;
        detail.BackColor = SgColors.White;
        detail.AutoEllipsis = true;

        toggle = Button(sidebar, "Подключить", "power", 36, 288, 204, 46, true);
        toggle.BackdropColor = SgColors.White;
        toggle.Click += Toggle;
        AcceptButton = toggle;

        releaseLock = Button(sidebar, "Снять блокировку", "unlock", 20, 380, 236, 40, false);
        releaseLock.AccessibleDescription = "Останавливает системный режим SG VPN и снимает его Kill Switch.";
        releaseLock.Click += ReleaseNetworkLock;

        updateButton = Button(sidebar, "Проверить обновления", "update", 20, 426, 236, 40, false);
        updateButton.Click += async delegate
        {
            if (availableUpdate == null) await CheckForUpdate(true);
            else await InstallUpdate();
        };

        closeApp = Button(sidebar, "Закрыть", "close", 20, 472, 236, 38, false);
        closeApp.Variant = ButtonVariant.Subtle;
        closeApp.AccessibleDescription = "Отключает SG VPN, снимает его Kill Switch и завершает приложение.";
        closeApp.Click += delegate { ExitApplication(); };

        var heading = Label(this, "Подключение", 298, 20, 178, 38);
        heading.Font = SgFonts.Display(16f);
        heading.BackColor = Paper;
        settings = new ConnectionSettingsDialog();
        var openSettings = Button(this, "Настройки", "gear", 478, 22, 132, 36, false);
        openSettings.Click += delegate { settings.ShowDialog(this); };
        var exclusions = Button(this, "Исключения", "sites", 618, 22, 158, 36, false);
        var choices = new ContextMenuStrip { Renderer = new Win11MenuRenderer(), ShowImageMargin = false };
        choices.Items.Add("Сайты и IP-адреса", null, delegate { using (var dialog = new SiteExclusionsDialog()) dialog.ShowDialog(this); });
        choices.Items.Add("Приложения", null, delegate { using (var dialog = new AppExclusionsDialog()) dialog.ShowDialog(this); });
        exclusions.ContextMenuStrip = choices;
        exclusions.AccessibleDescription = "Выберите исключения для сайтов или приложений.";
        exclusions.Click += delegate { choices.Show(exclusions, 0, exclusions.Height); };
        exclusions.Disposed += delegate { choices.Dispose(); };

        var modeLabel = Label(settings, "Режим", 38, 81, 84, 24);
        modeLabel.Font = SgFonts.Semibold(10f);
        modeLabel.ForeColor = Ink;
        modeLabel.BackColor = SgColors.White;
        mode = new FluentComboBox { AccessibleName = "Режим подключения", Font = SgFonts.Text(9.5f), BackdropColor = SgColors.White };
        mode.Items.AddRange(new object[] { "Браузер и HTTP-прокси", "Все приложения · встроенный туннель", "Все приложения · прокси AmneziaVPN" });
        Add(settings, mode, 128, 76, 354, 32);
        upstream = Label(settings, "", 38, 131, 444, 22);
        upstream.Font = SgFonts.Text(9f);
        upstream.ForeColor = Muted;
        upstream.BackColor = SgColors.White;
        editCredentials = Button(settings, "Учётные данные IPRoyal", "key", 38, 160, 248, 40, false);
        editCredentials.BackdropColor = SgColors.White;
        editCredentials.Click += delegate { EditCredentials(); };
        importTransport = Button(settings, "Импорт профиля", "import", 296, 160, 186, 40, false);
        importTransport.BackdropColor = SgColors.White;
        importTransport.Click += delegate { ImportTransport(); };

        browserPanel = new DoubleBufferedPanel { BackColor = SgColors.White, ForeColor = Ink };
        transportPanel = new DoubleBufferedPanel { BackColor = SgColors.White, ForeColor = Ink };
        Add(this, browserPanel, 312, 276, 448, 104);
        Add(settings, transportPanel, 36, 240, 448, 184);

        var browserTitle = Label(browserPanel, "Браузер", 2, 4, 444, 22);
        browserTitle.Font = SgFonts.Semibold(10.5f);
        browserTitle.BackColor = SgColors.White;
        browserChoice = new FluentComboBox { AccessibleName = "Браузер SG VPN", Font = SgFonts.Text(9.5f), BackdropColor = SgColors.White };
        Add(browserPanel, browserChoice, 2, 40, 186, 34);
        if (BrowserSession.Find(true) != null) browserChoice.Items.Add("Microsoft Edge");
        if (BrowserSession.Find(false) != null) browserChoice.Items.Add("Google Chrome");
        if (browserChoice.Items.Count > 0) browserChoice.SelectedIndex = 0;
        openBrowser = Button(browserPanel, "Открыть браузер", "browser", 198, 38, 248, 38, false);
        openBrowser.BackdropColor = SgColors.White;
        openBrowser.Click += delegate { OpenBrowser(); };
        browserChoice.SelectedIndexChanged += delegate { RefreshControls(); };

        var countryLabel = Label(transportPanel, "Страна входа", 2, 4, 246, 22);
        countryLabel.Font = SgFonts.Semibold(9.5f);
        countryLabel.BackColor = SgColors.White;
        var protocolLabel = Label(transportPanel, "Протокол", 260, 4, 186, 22);
        protocolLabel.Font = SgFonts.Semibold(9.5f);
        protocolLabel.BackColor = SgColors.White;
        countryChoice = new FluentComboBox { AccessibleName = "Страна входного туннеля", Font = SgFonts.Text(9.5f), BackdropColor = SgColors.White };
        protocolChoice = new FluentComboBox { AccessibleName = "Протокол входного туннеля", Font = SgFonts.Text(9.5f), BackdropColor = SgColors.White };
        Add(transportPanel, countryChoice, 2, 32, 246, 34);
        Add(transportPanel, protocolChoice, 260, 32, 186, 34);
        transportHint = Label(transportPanel, "", 2, 74, 444, 40);
        transportHint.Font = SgFonts.Text(9f);
        transportHint.ForeColor = Muted;
        transportHint.BackColor = SgColors.White;
        countryChoice.SelectedIndexChanged += delegate { if (!fillingProfiles) FillProtocols(null); };
        protocolChoice.SelectedIndexChanged += delegate { if (!fillingProfiles) UpdateTransportHint(); };

        var vpnExitLabel = Label(transportPanel, "Выход через VPN", 2, 112, 444, 22);
        vpnExitLabel.Font = SgFonts.Semibold(9.5f);
        vpnExitLabel.BackColor = SgColors.White;
        vpnExitChoice = new FluentComboBox { AccessibleName = "Выход через VPN", AccessibleDescription = "По умолчанию VPN использует IPv4 через IPRoyal. Для IPv6 выберите импортированный сингапурский профиль с рабочим IPv6.", Font = SgFonts.Text(9.5f), BackdropColor = SgColors.White };
        Add(transportPanel, vpnExitChoice, 2, 138, 444, 34);
        vpnExitChoice.SelectedIndexChanged += delegate { SaveIpv6Choice(); };

        singaporeTimeZone = new CheckBox
        {
            Text = "Часовой пояс Windows — Сингапур на время VPN",
            Font = SgFonts.Text(9f), BackColor = Paper,
            AccessibleDescription = "Меняет часовой пояс Windows и часы на панели задач. При отключении возвращает исходный пояс."
        };
        singaporeTimeZone.Anchor = AnchorStyles.Bottom | AnchorStyles.Left;
        Add(settings, singaporeTimeZone, 38, 442, 444, 24);
        singaporeTimeZone.CheckedChanged += delegate { SaveTimeZonePreference(); };

        Section("Внешний IP", 96);
        check = Button(this, "Проверить IP", "refresh", 582, 90, 176, 36, false);
        check.BackdropColor = SgColors.White;
        check.Click += CheckIp;
        exit = Label(this, "Появится после подключения", 314, 136, 444, 28);
        exit.Font = SgFonts.Text(10f);
        exit.ForeColor = Muted;
        exit.BackColor = SgColors.White;
        endpoint = Label(this, "", 314, 168, 444, 22);
        endpoint.Font = SgFonts.Mono(8.5f);
        endpoint.ForeColor = Muted;
        endpoint.BackColor = SgColors.White;
        notice = Label(this, "", 314, 194, 444, 46);
        notice.Font = SgFonts.Text(9f);
        notice.ForeColor = Muted;
        notice.BackColor = SgColors.White;

        checkAntigravity = Button(this, "Проверить DNS и Antigravity", "activity", 296, 276, 480, 46, false);
        checkAntigravity.Variant = ButtonVariant.ActionRow;
        checkAntigravity.ShowChevron = true;
        checkAntigravity.Click += ShowAntigravityDiagnostics;

        clientPanel = new DoubleBufferedPanel { BackColor = Paper };
        clientPanel.Paint += (sender, args) => SgPaint.DrawCard(args.Graphics, clientPanel.ClientRectangle, 8);
        Add(this, clientPanel, 296, 338, 480, 60);
        codexIcon = AddClientIcon(14, "code");
        antigravityIcon = AddClientIcon(137, "activity");
        codexStatus = AddClientStatus("Codex", 46);
        antigravityStatus = AddClientStatus("Antigravity", 169);
        closeAssistants = Button(clientPanel, "Закрыть помощников", "close", 268, 12, 200, 36, false);
        closeAssistants.BackdropColor = SgColors.White;
        closeAssistants.AccessibleDescription = "Закрывает Codex и Antigravity вместе с фоновыми процессами.";
        closeAssistants.Enabled = false;
        closeAssistants.Click += CloseAssistants;

        LoadTransportProfiles();
        mode.SelectedIndexChanged += delegate { PresentMode(); };
        mode.SelectedIndex = connectHttp ? 0 : legacy ? 2 : 1;
        monitor = new System.Windows.Forms.Timer { Interval = 2000 };
        monitor.Tick += async delegate
        {
            if (Visible && !checkingClients && !closingAssistants) RefreshClientStatus();
            var current = tunnel;
            if (current == null || checkingCarrier) return;
            if (!current.Running)
            {
                int? code = current.EngineExitCode;
                int? carrierCode = current.CarrierExitCode;
                ShowOutage(carrierCode.HasValue ? "Ядро встроенного туннеля завершилось с кодом " + carrierCode.Value + "." :
                    code.HasValue ? "Компонент SGVpnTun завершился с кодом " + code.Value + "." : "Адаптер SG VPN остановился.");
                return;
            }
            if (DateTime.UtcNow < nextCarrierCheck) return;
            nextCarrierCheck = DateTime.UtcNow.AddSeconds(10);
            checkingCarrier = true;
            try
            {
                if (!current.Embedded)
                {
                    int? port = await Task.Run(() =>
                    {
                        try { return AmneziaProxy.ReportedPort(CancellationToken.None); }
                        catch (Win32Exception) { return null; }
                        catch (IOException) { return null; }
                    });
                    if (tunnel != current) return;
                    if (port != current.AmneziaPort)
                    {
                        ShowOutage(!port.HasValue ? "Локальный API Amnezia не ответил." :
                            port.Value == 0 ? "Amnezia сообщает, что локальный прокси остановлен." :
                            "Локальный прокси Amnezia сменил порт с " + current.AmneziaPort + " на " + port.Value + ".");
                        return;
                    }
                }
                if (pending == null && DateTime.UtcNow >= nextExitCheck)
                {
                    nextExitCheck = DateTime.UtcNow.AddSeconds(30);
                    await MonitorExit(current);
                }
            }
            finally { checkingCarrier = false; }
        };
        monitor.Start();
        VisibleChanged += delegate { if (Visible && !checkingClients && !closingAssistants) RefreshClientStatus(); };
        Shown += async delegate
        {
            try
            {
                LoadTimeZonePreference();
                if (!ResolveTimeZoneRecovery()) return;
                if (Credentials.Read() == null) EditCredentials();
                PresentMode();
                if ((connectHttp || (connectSystem && SystemTunnel.IsAdministrator())) && Credentials.Read() != null)
                    BeginInvoke(new Action(() => Toggle(this, EventArgs.Empty)));
            }
            catch (Win32Exception error)
            {
                var log = new ConnectionLog("Запуск приложения");
                log.Step("Учётные данные Windows");
                ShowFailure("Хранилище Windows недоступно. Откройте «Учётные данные IPRoyal» и повторите попытку.", log, error);
            }
            await CheckForUpdate(false);
        };
        var trayMenu = new ContextMenuStrip { Renderer = new Win11MenuRenderer() };
        trayMenu.Items.Add("Открыть SG VPN", null, delegate { RestoreWindow(); });
        trayMenu.Items.Add("Закрыть", null, delegate { ExitApplication(); });
        trayIcon = new NotifyIcon { Icon = Icon, Text = "SG VPN", ContextMenuStrip = trayMenu };
        trayIcon.MouseClick += delegate(object sender, MouseEventArgs args)
        {
            if (args.Button == MouseButtons.Left) RestoreWindow();
        };
        FormClosing += HandleFormClosing;
        Disposed += delegate
        {
            if (updateOperation != null) updateOperation.Cancel();
            settings.Dispose();
            trayIcon.Dispose();
            trayMenu.Dispose();
            monitor.Dispose();
            codexIcon.Image.Dispose();
            antigravityIcon.Image.Dispose();
        };
    }

    private static bool IsTimeZoneError(Exception error)
    {
        return error is IOException || error is UnauthorizedAccessException || error is Win32Exception ||
            error is InvalidOperationException || error is System.Security.SecurityException;
    }

    private void LoadTimeZonePreference()
    {
        loadingTimeZone = true;
        try
        {
            singaporeTimeZone.Checked = sessionTimeZone.Enabled;
            timeZoneReady = true;
        }
        catch (Exception error)
        {
            if (!IsTimeZoneError(error)) throw;
            timeZoneReady = false;
            MessageBox.Show(SettingsOwner, "Не удалось прочитать настройку часового пояса. " + error.Message,
                "Часовой пояс Windows", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        finally { loadingTimeZone = false; }
    }

    private void SaveTimeZonePreference()
    {
        if (loadingTimeZone) return;
        try
        {
            sessionTimeZone.Enabled = singaporeTimeZone.Checked;
            timeZoneReady = true;
        }
        catch (Exception error)
        {
            if (!IsTimeZoneError(error)) throw;
            MessageBox.Show(SettingsOwner, "Не удалось сохранить настройку часового пояса. " + error.Message,
                "Часовой пояс Windows", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            LoadTimeZonePreference();
        }
    }

    private bool ResolveTimeZoneRecovery()
    {
        try
        {
            if (!sessionTimeZone.NeedsRecovery()) return true;
            var answer = MessageBox.Show(this,
                "После предыдущего сеанса SG VPN осталось сохранённое состояние часового пояса. " +
                "Восстановить исходный пояс Windows?\n\n«Нет» — оставить текущий пояс. «Отмена» — решить позже.",
                "Восстановление часового пояса", MessageBoxButtons.YesNoCancel,
                MessageBoxIcon.Question, MessageBoxDefaultButton.Button1);
            if (answer == DialogResult.Cancel) return false;
            if (answer == DialogResult.Yes) sessionTimeZone.Recover();
            else sessionTimeZone.KeepCurrent();
            return true;
        }
        catch (Exception error)
        {
            if (!IsTimeZoneError(error)) throw;
            MessageBox.Show(this, "Не удалось обработать восстановление часового пояса. " + error.Message,
                "Часовой пояс Windows", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }
    }

    private void RestoreWindow()
    {
        if (exitRequested) return;
        Show();
        WindowState = FormWindowState.Normal;
        SettingsOwner.Activate();
        trayIcon.Visible = false;
    }

    private void ExitApplication()
    {
        if (exitRequested) return;
        exitRequested = true;
        if (settings.Visible) settings.Close();
        Close();
    }

    private async Task CheckForUpdate(bool manual)
    {
        if (closing || exitRequested || updateOperation != null) return;
        var operation = new CancellationTokenSource();
        updateOperation = operation;
        updateButton.Text = "Проверяем обновления…";
        RefreshControls();
        if (!manual) ReleaseUpdate.CleanupOldDownloads();
        var log = new ConnectionLog("Обновление");
        try
        {
            availableUpdate = await ReleaseUpdate.Check(UpdateProxy(), operation.Token, log: log);
            log.Record(availableUpdate == null ? "Новых версий нет." :
                "Доступна версия " + availableUpdate.Version.ToString(3) + ".");
            if (!closing && !exitRequested && manual && availableUpdate == null)
                ShowUpdateMessage("Установлена актуальная версия " + ReleaseUpdate.InstalledVersion.ToString(3) + ".");
        }
        catch (Exception error)
        {
            if (!IsUpdateError(error)) throw;
            if (!operation.IsCancellationRequested)
            {
                log.Fail("Проверка обновлений остановилась на этом этапе.", error);
                if (!closing && !exitRequested && manual)
                    ShowUpdateMessage(UpdateErrorMessage("Не удалось проверить обновления.", error));
            }
        }
        finally { FinishUpdateOperation(operation); }
    }

    private async Task InstallUpdate()
    {
        var release = availableUpdate;
        if (release == null || updateOperation != null || pending != null || exitRequested) return;
        var confirmed = MessageBox.Show(this, "Скачать и установить SG VPN " + release.Version.ToString(3) +
            "? Перед запуском установщика SG VPN завершит работу и отключит текущий сеанс, если он активен.",
            "Обновление SG VPN", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2);
        if (confirmed != DialogResult.Yes || pending != null || exitRequested) return;

        var operation = new CancellationTokenSource();
        updateOperation = operation;
        updateButton.Text = "Скачиваем обновление…";
        RefreshControls();
        var log = new ConnectionLog("Обновление");
        log.Step("Загрузка и проверка установщика " + release.Version.ToString(3));
        string file = null;
        try
        {
            file = await release.Download(UpdateProxy(), operation.Token);
            log.Record("Установщик скачан и проверен.");
        }
        catch (Exception error)
        {
            if (!IsUpdateError(error)) throw;
            if (!operation.IsCancellationRequested)
            {
                log.Fail("Установщик не готов к запуску.", error);
                if (!closing && !exitRequested)
                    ShowUpdateMessage(UpdateErrorMessage("Не удалось скачать установщик.", error));
            }
        }
        finally { FinishUpdateOperation(operation); }

        if (file == null || closing || exitRequested) return;
        UpdateToInstall = release;
        UpdateInstaller = file;
        ExitApplication();
    }

    private string UpdateProxy() { return relay == null ? null : "http://" + relay.Address; }

    private void FinishUpdateOperation(CancellationTokenSource operation)
    {
        updateOperation = null;
        operation.Dispose();
        if (closing || exitRequested || IsDisposed) return;
        updateButton.Text = availableUpdate == null ? "Проверить обновления" :
            "Обновить до " + availableUpdate.Version.ToString(3);
        RefreshControls();
    }

    private static bool IsUpdateError(Exception error)
    {
        return error is ProxyFailure || error is WebException || error is IOException ||
            error is UnauthorizedAccessException || error is OperationCanceledException;
    }

    private static string UpdateErrorMessage(string summary, Exception error)
    {
        if (error is ProxyFailure) return error.Message;
        var web = error as WebException;
        var response = web == null ? null : web.Response as HttpWebResponse;
        if (response != null) return summary + " GitHub ответил HTTP " + (int)response.StatusCode + ".";
        if (web != null && (web.Status == WebExceptionStatus.NameResolutionFailure ||
            web.Status == WebExceptionStatus.ProxyNameResolutionFailure))
            return summary + " Windows не удалось определить адрес GitHub или прокси.";
        if (error is OperationCanceledException || web != null &&
            (web.Status == WebExceptionStatus.Timeout || web.Status == WebExceptionStatus.RequestCanceled))
            return summary + " Истекло время ожидания.";
        return summary + " Подробности сохранены в журнале SG VPN.";
    }

    private void ShowUpdateMessage(string message)
    {
        if (!IsDisposed)
            MessageBox.Show(this, message, "Обновление SG VPN", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    private PictureBox AddClientIcon(int left, string fallback)
    {
        var icon = new PictureBox { Image = Symbols.Draw(fallback, Muted, 24),
            BackColor = SgColors.White, SizeMode = PictureBoxSizeMode.Zoom };
        Add(clientPanel, icon, left, 18, 24, 24);
        return icon;
    }

    private Label AddClientStatus(string name, int left)
    {
        var title = Label(clientPanel, name, left, 9, 90, 21);
        title.Font = SgFonts.Semibold(9.5f);
        title.BackColor = SgColors.White;
        var status = Label(clientPanel, "Проверка…", left, 30, 90, 20);
        status.Font = SgFonts.Text(9f);
        status.BackColor = SgColors.White;
        status.ForeColor = Muted;
        status.AccessibleName = "Статус " + name;
        return status;
    }

    private static void UpdateClientIcon(PictureBox box, string path)
    {
        if (path == null || String.Equals(box.Tag as string, path, StringComparison.OrdinalIgnoreCase)) return;
        box.Tag = path;
        try
        {
            using (var icon = Icon.ExtractAssociatedIcon(path))
            {
                if (icon == null) return;
                var previous = box.Image;
                box.Image = icon.ToBitmap();
                previous.Dispose();
            }
        }
        catch (Exception error)
        {
            if (!(error is IOException || error is ArgumentException || error is Win32Exception ||
                error is UnauthorizedAccessException || error is System.Runtime.InteropServices.ExternalException)) throw;
        }
    }

    private async void RefreshClientStatus()
    {
        checkingClients = true;
        try
        {
            var states = await Task.Run(() => DesktopClientStatus.Read());
            if (!IsDisposed && !closingAssistants) ShowClientStatuses(states);
        }
        finally { checkingClients = false; }
    }

    private void ShowClientStatuses(DesktopClientStatus states)
    {
        ShowClientStatus(codexStatus, states.Codex);
        ShowClientStatus(antigravityStatus, states.Antigravity);
        UpdateClientIcon(codexIcon, states.CodexPath);
        UpdateClientIcon(antigravityIcon, states.AntigravityPath);
        closeAssistants.Enabled = !closingAssistants &&
            (states.Codex >= ClientState.Running || states.Antigravity >= ClientState.Running);
    }

    private async void CloseAssistants(object sender, EventArgs args)
    {
        if (closingAssistants || MessageBox.Show(this,
            "Закрыть Codex и Antigravity вместе с фоновыми процессами?\n\n" +
            "Активные задачи прервутся. Если приложения не завершатся сами, SG VPN закроет их принудительно. " +
            "Сохраните изменения перед закрытием.", "Закрыть помощников",
            MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;

        closingAssistants = true;
        closeAssistants.Enabled = false;
        closeAssistants.Text = "Закрываем…";
        try
        {
            bool closed = await Task.Run(() => AssistantProcesses.Close());
            if (!IsDisposed && !closed)
                MessageBox.Show(this, "Часть процессов осталась запущенной. Проверьте статусы помощников.",
                    "Закрыть помощников", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        finally
        {
            closingAssistants = false;
            if (!IsDisposed)
            {
                closeAssistants.Text = "Закрыть помощников";
                if (!checkingClients) RefreshClientStatus();
            }
        }
    }

    private static void ShowClientStatus(Label label, ClientState state)
    {
        switch (state)
        {
            case ClientState.Open: label.Text = "Открыт"; break;
            case ClientState.Background: label.Text = "В фоне"; break;
            case ClientState.Running: label.Text = "Запущен"; break;
            case ClientState.Unknown: label.Text = "Не определён"; break;
            default: label.Text = "Не запущен"; break;
        }
        label.ForeColor = state >= ClientState.Running ? SgColors.SuccessInk : Muted;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g = e.Graphics;
        SgPaint.DrawCard(g, new Rectangle(296, 78, 480, 174), 8);
        if (browserPanel.Visible) SgPaint.DrawCard(g, new Rectangle(296, 266, 480, 124), 8);
    }

    private void PaintSidebar(object sender, PaintEventArgs e)
    {
        var g = e.Graphics;
        using (var rule = new Pen(SgColors.Rule, 1f))
        {
            g.DrawLine(rule, sidebar.Width - 1, 0, sidebar.Width - 1, sidebar.Height);
            g.DrawLine(rule, 20, 364, 256, 364);
        }

        var heroCard = new Rectangle(20, 88, 236, 262);
        SgPaint.DrawCard(g, heroCard, 8);
        SgPaint.DrawSingaporeTopBar(g, heroCard, 8);

        string pillText;
        Color pillFill;
        Color pillBorder;
        Color pillInk;
        switch (statusTone)
        {
            case StatusTone.Connected:
                pillText = "Подключено · SG";
                pillFill = SgColors.SuccessFill;
                pillBorder = SgColors.SuccessBorder;
                pillInk = SgColors.SuccessInk;
                break;
            case StatusTone.Connecting:
                pillText = "Подключение…";
                pillFill = SgColors.CautionFill;
                pillBorder = SgColors.CautionBorder;
                pillInk = SgColors.CautionInk;
                break;
            case StatusTone.Outage:
                pillText = "Обрыв связи";
                pillFill = SgColors.ErrorFill;
                pillBorder = SgColors.ErrorBorder;
                pillInk = SgColors.ErrorInk;
                break;
            case StatusTone.Error:
                pillText = "Ошибка";
                pillFill = SgColors.ErrorFill;
                pillBorder = SgColors.ErrorBorder;
                pillInk = SgColors.ErrorInk;
                break;
            default:
                pillText = "Не подключено";
                pillFill = SgColors.NeutralFill;
                pillBorder = SgColors.NeutralBorder;
                pillInk = SgColors.NeutralInk;
                break;
        }
        var pillFont = SgFonts.Semibold(8.5f);
        SgPaint.DrawStatusPill(g, new Rectangle(36, 108, 204, 28), pillText, pillFill, pillBorder, pillInk, pillFont);
    }

    private void HandleFormClosing(object sender, FormClosingEventArgs args)
    {
        if (args.CloseReason == CloseReason.UserClosing)
        {
            if (!exitRequested)
            {
                args.Cancel = true;
                trayIcon.Visible = true;
                Hide();
                return;
            }
            if (pending != null)
            {
                args.Cancel = true;
                Disconnect();
                SetStatus("Закрытие…", "Останавливаем подключение SG VPN.", StatusTone.Connecting);
                return;
            }
        }
        closing = true;
        if (updateOperation != null) updateOperation.Cancel();
        Disconnect();
    }

    private void PresentMode()
    {
        upstream.Text = EmbeddedMode ? "Входной туннель → IPRoyal SOCKS5" :
            SystemMode ? "Локальный прокси AmneziaVPN → IPRoyal SOCKS5" :
            Credentials.Profile == null ? "HTTP-прокси IPRoyal" :
            "HTTP-прокси  " + HttpRelay.UpstreamAddress + ":" + HttpRelay.UpstreamPort;
        notice.Text = SystemMode ? "Системный режим может запросить права администратора Windows." : "";
        SetStatus("Отключено", EmbeddedMode
            ? (SelectedTransport() == null ? "Импортируйте профиль в настройках." : "Страну и протокол можно выбрать в настройках.")
            : SystemMode ? "При подключении SG VPN запустит локальный прокси Amnezia Premium." :
            "Подключите прокси для браузера и приложений с настройкой HTTP-прокси.", StatusTone.Idle);
        RefreshControls();
    }

    internal static void Add(Control parent, Control child, int x, int y, int width, int height)
    {
        child.SetBounds(x, y, width, height);
        parent.Controls.Add(child);
    }

    internal static Label Label(Control parent, string text, int x, int y, int width, int height)
    {
        var label = new Label { Text = text, UseMnemonic = false };
        Add(parent, label, x, y, width, height);
        return label;
    }

    private void Section(string text, int y)
    {
        var label = Label(this, text, 314, y, 256, 24);
        label.Font = SgFonts.Semibold(10.5f);
        label.BackColor = SgColors.White;
    }

    internal static SoftButton Button(Control parent, string text, string symbol, int x, int y, int width, int height, bool primary)
    {
        var button = new SoftButton
        {
            Text = text,
            Variant = primary ? ButtonVariant.Accent : ButtonVariant.Standard,
            SymbolKind = symbol,
            Font = primary ? SgFonts.Semibold(9.5f) : SgFonts.Text(9.5f)
        };
        Add(parent, button, x, y, width, height);
        return button;
    }

    private void EditCredentials()
    {
        using (var dialog = new CredentialDialog())
        {
            try
            {
                var saved = Credentials.Read();
                if (saved != null) dialog.SetSavedProfile(saved.UserName, Credentials.Profile);
            }
            catch (Win32Exception) { }
            if (dialog.ShowDialog(SettingsOwner) != DialogResult.OK) return;
        }
        PresentMode();
        SetStatus("Отключено", "Учётные данные сохранены. Можно подключиться.", StatusTone.Idle);
    }

    private void LoadTransportProfiles()
    {
        try
        {
            catalog = profileStore.Read();
            profileError = null;
        }
        catch (ProxyFailure error) { profileError = error.Message; }
        catch (IOException) { profileError = "Не удалось прочитать защищённые профили."; }
        catch (UnauthorizedAccessException) { profileError = "Нет доступа к защищённым профилям."; }
        if (catalog == null) catalog = new TransportCatalog();
        FillTransportChoices(catalog.Selected());
    }

    private void FillTransportChoices(TransportProfile selected)
    {
        fillingProfiles = true;
        try
        {
            countryChoice.Items.Clear();
            countryChoice.Items.AddRange(catalog.Profiles.Select(profile => profile.Country)
                .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(country => country, StringComparer.CurrentCultureIgnoreCase)
                .Cast<object>().ToArray());
            if (selected != null) countryChoice.SelectedIndex = countryChoice.FindStringExact(selected.Country);
            if (countryChoice.SelectedIndex < 0 && countryChoice.Items.Count != 0) countryChoice.SelectedIndex = 0;
        }
        finally { fillingProfiles = false; }
        FillIpv6Choices();
        FillProtocols(selected == null ? null : selected.Protocol);
    }

    private sealed class Ipv6ProfileChoice
    {
        internal readonly string Id, Caption;
        internal Ipv6ProfileChoice(string id, string caption) { Id = id; Caption = caption; }
        public override string ToString() { return Caption; }
    }

    private void FillIpv6Choices()
    {
        fillingProfiles = true;
        try
        {
            vpnExitChoice.Items.Clear();
            vpnExitChoice.Items.Add(new Ipv6ProfileChoice(null, "Только IPv4 через VPN"));
            foreach (var profile in catalog.Profiles)
                vpnExitChoice.Items.Add(new Ipv6ProfileChoice(profile.Id, "IPv4 IPRoyal + IPv6 · " + profile.Country + " · " + profile.Protocol));
            if (!String.IsNullOrEmpty(catalog.Ipv6ProfileId) &&
                !catalog.Profiles.Any(profile => profile.Id == catalog.Ipv6ProfileId))
                vpnExitChoice.Items.Add(new Ipv6ProfileChoice(catalog.Ipv6ProfileId, "Сохранённый профиль недоступен"));
            vpnExitChoice.SelectedIndex = 0;
            for (int i = 1; i < vpnExitChoice.Items.Count; i++)
                if (((Ipv6ProfileChoice)vpnExitChoice.Items[i]).Id == catalog.Ipv6ProfileId) vpnExitChoice.SelectedIndex = i;
        }
        finally { fillingProfiles = false; }
    }

    private void SaveIpv6Choice()
    {
        if (fillingProfiles || catalog == null || profileError != null || vpnExitChoice.SelectedItem == null) return;
        string previous = catalog.Ipv6ProfileId;
        try
        {
            catalog.Ipv6ProfileId = ((Ipv6ProfileChoice)vpnExitChoice.SelectedItem).Id;
            profileStore.Save(catalog);
        }
        catch (Exception error)
        {
            if (!(error is IOException || error is UnauthorizedAccessException || error is CryptographicException)) throw;
            catalog.Ipv6ProfileId = previous;
            FillIpv6Choices();
            MessageBox.Show(SettingsOwner, "Не удалось сохранить выбор выхода IPv6.", "Выход через VPN",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private void FillProtocols(string preferred)
    {
        if (preferred == null) preferred = protocolChoice.SelectedItem as string;
        string country = countryChoice.SelectedItem as string;
        fillingProfiles = true;
        try
        {
            protocolChoice.Items.Clear();
            foreach (string protocol in new[] { TransportProfile.Awg, TransportProfile.Vless })
                if (catalog.Find(country, protocol) != null) protocolChoice.Items.Add(protocol);
            if (preferred != null) protocolChoice.SelectedItem = preferred;
            if (protocolChoice.SelectedIndex < 0 && protocolChoice.Items.Count != 0) protocolChoice.SelectedIndex = 0;
        }
        finally { fillingProfiles = false; }
        UpdateTransportHint();
        RefreshControls();
    }

    private TransportProfile SelectedTransport()
    {
        return catalog == null ? null : catalog.Find(countryChoice.SelectedItem as string, protocolChoice.SelectedItem as string);
    }

    private void UpdateTransportHint()
    {
        transportHint.Text = profileError ?? (SelectedTransport() == null
            ? "Добавьте файл AmneziaWG или ссылку VLESS Reality."
            : "Локацию и протокол можно изменить после отключения.");
    }

    private bool ImportTransport()
    {
        if (profileError != null) LoadTransportProfiles();
        if (profileError != null)
        {
            SetStatus("Ошибка профилей", profileError, StatusTone.Error);
            if (settings.Visible)
                MessageBox.Show(settings, profileError, "Импорт профиля", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }
        var owner = SettingsOwner;
        using (var dialog = new TransportProfileDialog(countryChoice.SelectedItem as string))
        {
            while (dialog.ShowDialog(owner) == DialogResult.OK)
            {
                try
                {
                    var newCatalog = new TransportCatalog { Profiles = catalog.Profiles.ToList(), SelectedId = catalog.SelectedId, Ipv6ProfileId = catalog.Ipv6ProfileId };
                    string name = dialog.CountryName;
                    string protocol = dialog.ProtocolName;
                    bool replace = catalog.Find(name, protocol) != null;
                    var imported = newCatalog.Add(name, protocol, dialog.Configuration);
                    if (replace && MessageBox.Show(owner, "Заменить сохранённый профиль для этой страны и протокола?",
                        "Замена профиля", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return false;
                    profileStore.Save(newCatalog);
                    catalog = newCatalog;
                    FillTransportChoices(imported);
                    SetStatus("Отключено", "Профиль сохранён. Можно подключиться.", StatusTone.Idle);
                    return true;
                }
                catch (ProxyFailure error) { MessageBox.Show(owner, error.Message, "Импорт профиля", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
                catch (Exception error)
                {
                    if (!(error is IOException || error is UnauthorizedAccessException ||
                        error is CryptographicException || error is DecoderFallbackException)) throw;
                    MessageBox.Show(owner, "Не удалось прочитать конфигурацию или сохранить защищённый профиль.",
                        "Импорт профиля", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            }
        }
        return false;
    }

    private async void Toggle(object sender, EventArgs args)
    {
        if (relay != null || tunnel != null || pending != null)
        {
            if (stopping) return;
            Disconnect();
            return;
        }
        if (!timeZoneReady) LoadTimeZonePreference();
        if (!timeZoneReady || !ResolveTimeZoneRecovery()) return;
        if (diagnostics != null) diagnostics.Close();
        bool useSystem = SystemMode;
        bool embedded = EmbeddedMode;
        var log = new ConnectionLog(useSystem ? "Системное подключение" : "HTTP-прокси");
        log.Step("Учётные данные Windows");
        NetworkCredential secrets;
        try
        {
            secrets = Credentials.Read();
            if (secrets == null)
            {
                EditCredentials();
                secrets = Credentials.Read();
                if (secrets == null) { log.Record("Подключение отменено до ввода учётных данных."); return; }
            }
        }
        catch (Win32Exception error)
        {
            ShowFailure("Не удалось прочитать учётные данные из хранилища Windows.", log, error);
            return;
        }
        TransportProfile carrier = null;
        TransportProfile ipv6Profile = null;
        if (embedded)
        {
            log.Step("Выбор входного профиля");
            if (SelectedTransport() == null && !ImportTransport()) return;
            carrier = SelectedTransport();
            if (carrier == null) return;
            if (!String.IsNullOrEmpty(catalog.Ipv6ProfileId))
            {
                ipv6Profile = catalog.Profiles.FirstOrDefault(profile => profile.Id == catalog.Ipv6ProfileId);
                if (ipv6Profile == null)
                {
                    ShowFailure("Выберите доступный профиль выхода IPv6.", log, new ProxyFailure("Профиль выхода IPv6 отсутствует."));
                    return;
                }
            }
            try
            {
                catalog.SelectedId = carrier.Id;
                profileStore.Save(catalog);
            }
            catch (Exception error)
            {
                if (!(error is IOException || error is UnauthorizedAccessException || error is CryptographicException)) throw;
                ShowFailure("Не удалось сохранить выбор профиля в Windows.", log, error);
                return;
            }
        }
        string[] excludedSites;
        log.Step("Чтение исключений сайтов");
        try { excludedSites = SiteExclusions.Parse(SiteExclusions.ReadText()); }
        catch (ProxyFailure error) { ShowFailure(error.Message, log, error); return; }
        catch (IOException error) { ShowFailure("Не удалось прочитать исключения сайтов.", log, error); return; }
        catch (UnauthorizedAccessException error) { ShowFailure("Нет доступа к списку исключений сайтов.", log, error); return; }
        if (useSystem && !SystemTunnel.IsAdministrator())
        {
            log.Step("Запрос прав администратора");
            try
            {
                using (Process.Start(new ProcessStartInfo(Application.ExecutablePath, embedded ? "--connect-system" : "--connect-system-legacy")
                { UseShellExecute = true, Verb = "runas", WorkingDirectory = AppDomain.CurrentDomain.BaseDirectory })) { }
                log.Record("Подключение продолжит процесс с правами администратора.");
                ExitApplication();
            }
            catch (Win32Exception error)
            {
                ShowFailure("Не удалось получить права администратора.", log, error);
            }
            return;
        }

        var operation = new CancellationTokenSource();
        pending = operation;
        SetStatus("Подключение…", embedded ? "Запускаем " + carrier.Protocol + " и проверяем соединение." :
            useSystem ? "Запускаем локальный прокси AmneziaVPN." : "Проверяем доступ к IPRoyal и внешний IP.", StatusTone.Connecting);
        RefreshControls();
        try
        {
            ExitInfo result;
            if (useSystem)
            {
                var started = await Task.Run(() =>
                {
                    if (embedded) log.Step("Чтение защищённого профиля " + carrier.Protocol);
                    var connection = embedded ? carrier.GetConnection() : null;
                    var ipv6Connection = ipv6Profile == null ? null :
                        ipv6Profile.Id == carrier.Id ? connection : ipv6Profile.GetConnection();
                    return SystemTunnel.Start(secrets, operation.Token, excludedSites, log, connection, ipv6Connection);
                });
                if (operation.IsCancellationRequested) { started.Dispose(); operation.Token.ThrowIfCancellationRequested(); }
                tunnel = started;
                if (!embedded) AmneziaProxy.MinimizeWindow();
                result = new ExitInfo(HttpRelay.UpstreamAddress, "SG");
            }
            else
            {
                log.Step("Запуск локального HTTP-прокси");
                relay = new HttpRelay(secrets, excludedSites);
                result = await relay.CheckExit(operation.Token, log);
            }
            operation.Token.ThrowIfCancellationRequested();
            ShowExit(result);
            activeLog = log;
            if (singaporeTimeZone.Checked)
            {
                log.Step("Часовой пояс Windows");
                try { sessionTimeZone.Begin(); }
                catch (Exception error)
                {
                    if (!IsTimeZoneError(error)) throw;
                    log.Fail("Не удалось установить часовой пояс Сингапура.", error);
                    throw new ProxyFailure("Не удалось переключить часовой пояс Windows. Проверьте права и повторите подключение.");
                }
                log.Record("Установлен часовой пояс Сингапура. Часы Windows используют UTC+08:00.");
            }
            exitFailures = 0;
            nextExitCheck = DateTime.UtcNow.AddSeconds(30);
            log.Step("Сеанс");
            log.Record("Подключено. Внешний IP " + result.Address + "." +
                (useSystem ? " Системный TCP и UDP проверены. Kill Switch включён." : ""));
        }
        catch (OperationCanceledException) { log.Record("Подключение отменено."); }
        catch (ProxyFailure error)
        {
            if (!operation.IsCancellationRequested) { Disconnect(); ShowFailure(error.Message, log, error); }
        }
        catch (SocketException error)
        {
            if (!operation.IsCancellationRequested)
            {
                Disconnect();
                ShowFailure(useSystem ? "Ошибка сетевого соединения в системном режиме." :
                    "Не удалось открыть локальный HTTP-прокси.", log, error);
            }
        }
        catch (Exception error)
        {
            if (!(error is Win32Exception || error is IOException || error is InvalidOperationException ||
                error is UnauthorizedAccessException || error is NetworkInformationException)) throw;
            if (!operation.IsCancellationRequested)
            {
                Disconnect();
                ShowFailure(useSystem ? "Не удалось запустить системный режим SG VPN. Проверьте Amnezia и права администратора." :
                    "Не удалось запустить HTTP-прокси SG VPN.", log, error);
            }
        }
        finally { FinishOperation(operation); }
    }

    private async void CheckIp(object sender, EventArgs args)
    {
        if ((relay == null && tunnel == null) || pending != null || ipCheck != null || verified == null) return;
        var operation = new CancellationTokenSource();
        var log = activeLog;
        if (log != null) log.Record("Запрошена проверка внешнего IP.");
        ipCheck = operation;
        RefreshControls();
        notice.Text = "Проверяем внешний IP…";
        try
        {
            bool system = tunnel != null;
            var result = system ? await SystemTunnel.CheckExit(null, operation.Token, log) : await relay.CheckExit(operation.Token);
            operation.Token.ThrowIfCancellationRequested();
            if (system) SystemTunnel.ConfirmExit(result, log);
            ShowExit(result);
            exitFailures = 0;
            if (log != null) log.Record("Проверка подтвердила внешний IP " + result.Address + ".");
        }
        catch (OperationCanceledException) { }
        catch (ProxyFailure error)
        {
            if (!operation.IsCancellationRequested)
            {
                if (tunnel != null)
                {
                    if (log != null) log.Fail(error.Message, error);
                    ShowOutage(error.Message);
                }
                else { Disconnect(); ShowFailure(error.Message, log, error); }
            }
        }
        finally
        {
            if (ipCheck == operation) ipCheck = null;
            operation.Dispose();
            if (!closing) RefreshControls();
        }
    }

    private async Task MonitorExit(SystemTunnel current)
    {
        try
        {
            var result = await SystemTunnel.CheckExit(null, CancellationToken.None);
            if (tunnel != current || pending != null || ipCheck != null) return;
            SystemTunnel.ConfirmExit(result);
            exitFailures = 0;
            if (interrupted)
            {
                ShowExit(result);
                if (activeLog != null) activeLog.Record("TCP через Сингапур снова подтверждён. Kill Switch включён.");
            }
        }
        catch (ProxyFailure error)
        {
            if (tunnel != current || pending != null) return;
            exitFailures++;
            if (activeLog != null && exitFailures <= 2) activeLog.Fail(error.Message, error);
            if (exitFailures == 2) ShowOutage(error.Message);
        }
    }

    private void FinishOperation(CancellationTokenSource operation)
    {
        if (pending == operation) pending = null;
        stopping = false;
        operation.Dispose();
        if (closing) return;
        if (exitRequested) Close();
        else RefreshControls();
    }

    private void ShowExit(ExitInfo result)
    {
        if (result.Address != HttpRelay.UpstreamAddress)
            throw new ProxyFailure("IPRoyal вернул " + result.Address + ". Ожидался " + HttpRelay.UpstreamAddress + ".");
        verified = result;
        interrupted = false;
        SetStatus("Подключено", tunnel != null
            ? (tunnel.HasIpv6Exit ? "IPv4 идёт через IPRoyal, IPv6 — через выбранный профиль." : "Системный трафик IPv4 идёт через Amnezia и IPRoyal.")
            : "Откройте браузер SG VPN. При отключении его окна закроются.", StatusTone.Connected);
        exit.Text = result.Address + (result.Country == "SG" ? " · Сингапур" : result.Country == null ? "" : " · " + result.Country);
        exit.Font = SgFonts.Semibold(11f);
        exit.ForeColor = Ink;
        endpoint.Text = tunnel != null ? (tunnel.Embedded ? "TUN SG VPN · " + SelectedTransport().Protocol :
            "TUN SG VPN · Amnezia 127.0.0.1:" + tunnel.AmneziaPort) :
            "Локальный HTTP-прокси  " + relay.Address;
        notice.Text = tunnel != null ? (tunnel.HasIpv6Exit ? "IPv4 · IPRoyal. IPv6 · отдельный выход. Kill Switch включён." : "Только IPv4 через VPN. Kill Switch включён.") :
            result.Country == "SG" ? "Страна по данным Cloudflare." : "Сингапур не подтверждён по данным Cloudflare.";
    }

    private void ShowOutage(string reason)
    {
        if (interrupted) return;
        interrupted = true;
        if (activeLog != null) activeLog.Record("Обрыв связи. " + reason + " Kill Switch остаётся включён.");
        SetStatus("Обрыв связи", reason, StatusTone.Outage);
        exit.Text = "Прямой интернет заблокирован";
        exit.Font = SgFonts.Semibold(10.5f);
        exit.ForeColor = SgColors.ErrorInk;
        notice.Text = "Kill Switch включён.";
        RefreshControls();
    }

    private void OpenBrowser()
    {
        if (relay == null || verified == null || pending != null || browserChoice.SelectedItem == null) return;
        bool useEdge = (string)browserChoice.SelectedItem == "Microsoft Edge";
        string executable = BrowserSession.Find(useEdge);
        if (executable == null) { notice.Text = "Выбранный браузер больше не найден."; return; }
        try
        {
            if (browser == null) browser = new BrowserSession();
            browser.Open(executable, Path.Combine(profileRoot, useEdge ? "Edge" : "Chrome"), relay.Address);
            notice.Text = verified.Country == "SG" ? "Страна по данным Cloudflare." : "Сингапур не подтверждён по данным Cloudflare.";
        }
        catch (Exception error)
        {
            if (!(error is Win32Exception || error is IOException || error is UnauthorizedAccessException)) throw;
            notice.Text = "Не удалось открыть профиль SG VPN. Попробуйте другой браузер.";
        }
    }

    private void ReleaseNetworkLock(object sender, EventArgs args)
    {
        if (tunnel != null)
        {
            Disconnect();
            notice.Text = "Блокировка SG VPN снята.";
        }
        else if (SystemMode && pending != null)
        {
            Disconnect();
        }
        else
        {
            notice.Text = "Блокировка SG VPN сейчас выключена.";
        }
    }

    private void ShowAntigravityDiagnostics(object sender, EventArgs args)
    {
        if (diagnostics != null) { diagnostics.Activate(); return; }
        string proxy = relay == null ? null : "http://" + relay.Address;
        string route = relay != null ? "HTTPS через локальный HTTP-прокси SG VPN" :
            tunnel != null ? "HTTPS через системный режим SG VPN" : "HTTPS через текущий маршрут Windows";
        diagnostics = new AntigravityCheckWindow(proxy, route);
        diagnostics.FormClosed += delegate { diagnostics = null; };
        diagnostics.Show(this);
    }

    private void Disconnect()
    {
        if (diagnostics != null) diagnostics.Close();
        if (ipCheck != null) ipCheck.Cancel();
        if (pending != null)
        {
            stopping = true;
            pending.Cancel();
        }
        if (browser != null) { browser.Dispose(); browser = null; }
        bool system = tunnel != null;
        if (tunnel != null) { tunnel.Dispose(); tunnel = null; }
        if (relay != null) { relay.Dispose(); relay = null; }
        try { sessionTimeZone.End(); }
        catch (Exception error)
        {
            if (!IsTimeZoneError(error)) throw;
            if (activeLog != null) activeLog.Fail("Не удалось восстановить часовой пояс Windows.", error);
            MessageBox.Show(this, "Не удалось восстановить исходный часовой пояс Windows. " +
                "SG VPN предложит восстановление при следующем запуске. " + error.Message,
                "Часовой пояс Windows", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        if (activeLog != null)
        {
            activeLog.Record(system ? "Сеанс остановлен. Kill Switch SG VPN снят." : "Локальный HTTP-прокси остановлен.");
            activeLog = null;
        }
        verified = null;
        interrupted = false;
        if (closing) return;
        SetStatus("Отключено", SystemMode ? "Системный режим SG VPN остановлен." :
            "Прокси остановлен. Обычные окна браузера используют настройки Windows.", StatusTone.Idle);
        exit.Text = "Появится после подключения";
        exit.Font = SgFonts.Text(10f);
        exit.ForeColor = Muted;
        endpoint.Text = "";
        notice.Text = SystemMode ? "SG VPN запустит Amnezia при подключении." : "";
        RefreshControls();
    }

    private void SetStatus(string title, string description) { SetStatus(title, description, statusTone); }

    private void SetStatus(string title, string description, StatusTone tone)
    {
        statusTone = tone;
        state.Text = title;
        detail.Text = description;
        if (sidebar != null) sidebar.Invalidate();
    }

    private void ShowFailure(string message, ConnectionLog log, Exception error)
    {
        if (log != null) log.Fail(message, error);
        SetStatus("Ошибка подключения", message, StatusTone.Error);
    }

    private void RefreshControls()
    {
        bool active = verified != null;
        bool busy = pending != null;
        bool checkingIp = ipCheck != null;
        singaporeTimeZone.Enabled = !active && !busy && tunnel == null && !exitRequested;
        toggle.Text = stopping ? "Остановка…" : active ? "Отключить" : busy ? "Отменить" : "Подключить";
        toggle.Variant = active || busy ? ButtonVariant.Standard : ButtonVariant.Accent;
        toggle.Enabled = !stopping;
        editCredentials.Enabled = !active && !busy && tunnel == null;
        importTransport.Visible = EmbeddedMode;
        importTransport.Enabled = !active && !busy && tunnel == null;
        editCredentials.Width = EmbeddedMode ? 248 : 444;
        browserPanel.Visible = !SystemMode;
        checkAntigravity.Top = SystemMode ? browserPanel.Top : browserPanel.Bottom + 14;
        clientPanel.Top = checkAntigravity.Bottom + 14;
        settings.SetTransportVisible(transportPanel, EmbeddedMode);
        vpnExitChoice.Enabled = EmbeddedMode && !active && !busy && tunnel == null && profileError == null;
        countryChoice.Enabled = !active && !busy && tunnel == null && countryChoice.Items.Count != 0;
        protocolChoice.Enabled = !active && !busy && tunnel == null && protocolChoice.Items.Count != 0;
        mode.Enabled = !active && !busy && tunnel == null;
        releaseLock.Enabled = !stopping;
        closeApp.Enabled = !exitRequested;
        checkAntigravity.Enabled = !busy && !exitRequested;
        updateButton.Enabled = updateOperation == null && !busy && !exitRequested;
        openBrowser.Enabled = !SystemMode && active && !busy && browserChoice.Items.Count != 0;
        browserChoice.Enabled = !SystemMode && !busy && browserChoice.Items.Count != 0;
        check.Enabled = active && !busy && !checkingIp && (tunnel == null || tunnel.Running);
        if (!SystemMode && browserChoice.Items.Count == 0 && !active)
            notice.Text = "Для отдельного профиля нужен Microsoft Edge или Google Chrome.";
    }
}

internal enum ClientState { Stopped, Unknown, Running, Background, Open }

internal sealed class DesktopClientStatus
{
    internal ClientState Codex { get; private set; }
    internal ClientState Antigravity { get; private set; }
    internal string CodexPath { get; private set; }
    internal string AntigravityPath { get; private set; }

    internal static DesktopClientStatus Read()
    {
        var status = new DesktopClientStatus();
        string installed = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            @"Programs\antigravity\Antigravity.exe");
        if (File.Exists(installed)) status.AntigravityPath = installed;
        Process[] processes;
        int session;
        try
        {
            using (var current = Process.GetCurrentProcess()) session = current.SessionId;
            processes = Process.GetProcesses();
        }
        catch (Win32Exception) { return new DesktopClientStatus { Codex = ClientState.Unknown, Antigravity = ClientState.Unknown }; }
        try
        {
            foreach (var process in processes)
            {
                string name = null;
                string identity = null;
                try
                {
                    if (process.SessionId != session) continue;
                    name = process.ProcessName.ToLowerInvariant();
                    if (!AssistantProcesses.IsCandidate(name)) continue;
                    var module = process.MainModule;
                    identity = ReadIdentity(name, module);
                    if (name == "chatgpt" && String.Equals(identity, "Codex", StringComparison.OrdinalIgnoreCase))
                        status.CodexPath = ReadIdentity("path", module);
                    if (name == "antigravity") status.AntigravityPath = identity;
                    if (name == "node_repl" && !AssistantProcesses.IsCodexResource(identity)) continue;
                    status.Observe(name, identity, process.MainWindowHandle != IntPtr.Zero);
                }
                catch (InvalidOperationException) { }
                catch (Win32Exception)
                {
                    if (name != null) status.Observe(name, identity, null);
                }
            }
        }
        finally { foreach (var process in processes) process.Dispose(); }
        return status;
    }

    internal static string ReadIdentity(string name, ProcessModule module)
    {
        if (module == null) return null;
        try
        {
            return name == "chatgpt" ? module.FileVersionInfo.ProductName : module.FileName;
        }
        catch (NullReferenceException)
        {
            // .NET Framework can expose a ProcessModule without its native module information.
            return null;
        }
        catch (IOException) { return null; }
    }

    internal void Observe(string name, string identity, bool? hasWindow)
    {
        if (identity == null)
        {
            if (name == "chatgpt" && Codex == ClientState.Stopped) Codex = ClientState.Unknown;
            if (name == "language_server" && Antigravity == ClientState.Stopped) Antigravity = ClientState.Unknown;
        }
        var state = !hasWindow.HasValue ? ClientState.Running : hasWindow.Value ? ClientState.Open : ClientState.Background;
        if (name == "codex" || name == "node_repl" || name.StartsWith("codex-", StringComparison.Ordinal) ||
            (name == "chatgpt" && String.Equals(identity, "Codex", StringComparison.OrdinalIgnoreCase)))
            Codex = Codex > state ? Codex : state;
        if (name == "antigravity" || name == "agy" || (name == "language_server" &&
            identity != null && identity.EndsWith(@"\antigravity\resources\bin\language_server.exe", StringComparison.OrdinalIgnoreCase)))
            Antigravity = Antigravity > state ? Antigravity : state;
    }
}

internal sealed class SiteExclusionsDialog : Form
{
    private readonly TextBox editor;

    internal SiteExclusionsDialog(Func<string[]> readAmneziaSites = null)
    {
        Text = "Исключения для сайтов";
        ClientSize = new Size(560, 436);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        AutoScaleMode = AutoScaleMode.Dpi;
        StartPosition = FormStartPosition.CenterParent;
        MaximizeBox = MinimizeBox = ShowInTaskbar = false;
        DoubleBuffered = true;
        Font = SgFonts.Text(9.5f);
        BackColor = SgColors.Canvas;
        ForeColor = SgColors.Ink;
        Win11Chrome.Apply(this);

        var title = new Label { Text = "Домены и IP-адреса, по одному на строку", Font = SgFonts.Display(13f), BackColor = SgColors.Canvas };
        Add(title, 24, 18, 512, 28);
        Add(new Label { Text = "Сайты .ru идут напрямую. Для внутреннего IP используйте знак =.",
            ForeColor = SgColors.Muted, BackColor = SgColors.Canvas }, 24, 50, 512, 22);
        Add(new Label { Text = "portal.example = 10.0.0.24", Font = SgFonts.Mono(9.5f),
            ForeColor = SgColors.Muted, BackColor = SgColors.Canvas }, 24, 73, 512, 22);

        editor = new TextBox
        {
            Multiline = true, AcceptsReturn = true, ScrollBars = ScrollBars.Vertical,
            BorderStyle = BorderStyle.None, BackColor = SgColors.White, ForeColor = SgColors.Ink,
            Font = SgFonts.Mono(9.5f), AccessibleName = "Исключения для сайтов", MaxLength = SiteExclusions.MaxTextLength
        };
        editor.Enter += delegate { Invalidate(); };
        editor.Leave += delegate { Invalidate(); };
        Add(editor, 34, 110, 492, 176);

        Add(new Label { Text = "Порты 80 и 443. Изменения применятся при следующем подключении.",
            ForeColor = SgColors.Muted, BackColor = SgColors.Canvas }, 24, 302, 512, 22);

        var error = new Label { ForeColor = SgColors.ErrorInk, BackColor = SgColors.Canvas };
        Add(error, 24, 328, 512, 30);

        var import = new SoftButton
        {
            Text = "Импорт из Amnezia", Variant = ButtonVariant.Standard, SymbolKind = "import",
            Font = SgFonts.Text(9.5f), BackdropColor = SgColors.FooterBar,
            AccessibleDescription = "Добавляет в редактор сайты и IP-адреса из списка прямого доступа Amnezia."
        };
        Add(import, 24, 384, 214, 36);
        var cancel = new SoftButton { Text = "Отмена", DialogResult = DialogResult.Cancel, Variant = ButtonVariant.Standard, Font = SgFonts.Text(9.5f), BackdropColor = SgColors.FooterBar };
        var save = new SoftButton { Text = "Сохранить", Variant = ButtonVariant.Accent, Font = SgFonts.Semibold(9.5f), BackdropColor = SgColors.FooterBar };
        Add(cancel, 294, 384, 110, 36);
        Add(save, 414, 384, 122, 36);
        CancelButton = cancel;
        ActiveControl = editor;
        Shown += delegate { editor.Select(0, 0); };
        try { editor.Text = SiteExclusions.ReadText(); }
        catch (IOException) { error.Text = "Не удалось открыть список исключений."; }
        catch (UnauthorizedAccessException) { error.Text = "Нет доступа к списку исключений."; }
        Func<string[]> readImport = readAmneziaSites ?? AmneziaSiteImport.Read;
        import.Click += delegate
        {
            error.ForeColor = SgColors.ErrorInk;
            try
            {
                var imported = readImport();
                if (imported.Length == 0)
                {
                    error.ForeColor = SgColors.Muted;
                    error.Text = "Список прямого доступа в Amnezia пуст.";
                    return;
                }
                var current = SiteExclusions.Parse(editor.Text);
                var merged = SiteExclusions.Parse(String.Join(Environment.NewLine, current.Concat(imported)));
                int added = merged.Length - current.Length;
                editor.Lines = merged;
                error.ForeColor = SgColors.SuccessInk;
                error.Text = added == 0 ? "Все записи Amnezia уже в списке." :
                    "Добавлено записей: " + added + ". Нажмите «Сохранить».";
            }
            catch (ProxyFailure failure) { error.Text = failure.Message; }
            catch (Exception failure)
            {
                if (!(failure is IOException || failure is UnauthorizedAccessException ||
                    failure is System.Security.SecurityException)) throw;
                error.Text = "Не удалось открыть настройки Amnezia текущего пользователя.";
            }
        };
        save.Click += delegate
        {
            error.ForeColor = SgColors.ErrorInk;
            try
            {
                SiteExclusions.Save(SiteExclusions.Parse(editor.Text));
                DialogResult = DialogResult.OK;
            }
            catch (ProxyFailure invalid) { error.Text = invalid.Message; editor.Focus(); }
            catch (IOException) { error.Text = "Windows не сохранила список исключений."; }
            catch (UnauthorizedAccessException) { error.Text = "Нет доступа для сохранения списка."; }
        };
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        SgPaint.DrawInputFrame(e.Graphics, new Rectangle(24, 100, 512, 196), editor.Focused, editor.Enabled);
        SgPaint.DrawFooterBar(e.Graphics, ClientRectangle, 68);
    }

    private void Add(Control control, int x, int y, int width, int height)
    {
        control.SetBounds(x, y, width, height);
        Controls.Add(control);
    }
}

internal sealed class CredentialDialog : Form
{
    private readonly TextBox login = new TextBox(), password = new TextBox();
    private readonly TextBox address = new TextBox(), httpPort = new TextBox(), socksPort = new TextBox();
    private readonly Label error = new Label();

    internal CredentialDialog()
    {
        Text = "Учётные данные IPRoyal";
        ClientSize = new Size(496, 444);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        AutoScaleMode = AutoScaleMode.Dpi;
        StartPosition = FormStartPosition.CenterParent;
        MaximizeBox = MinimizeBox = ShowInTaskbar = false;
        DoubleBuffered = true;
        Font = SgFonts.Text(9.5f);
        BackColor = SgColors.Canvas;
        ForeColor = SgColors.Ink;
        Win11Chrome.Apply(this);

        var title = new Label { Text = "Данные прокси IPRoyal", Font = SgFonts.Display(13f), BackColor = SgColors.Canvas };
        Add(title, 24, 18, 448, 28);
        var summary = new Label { Text = "Введите данные своего сингапурского прокси IPRoyal. Они сохранятся в хранилище Windows.",
            ForeColor = SgColors.Muted, BackColor = SgColors.Canvas };
        Add(summary, 24, 48, 448, 36);

        Add(new Label { Text = "IPv4-адрес", Font = SgFonts.Semibold(9.5f), BackColor = SgColors.Canvas }, 24, 90, 200, 20);
        SetupInput(address, "IPv4-адрес прокси", 15, false);
        Add(address, 34, 119, 428, 20);

        Add(new Label { Text = "Порт HTTP", Font = SgFonts.Semibold(9.5f), BackColor = SgColors.Canvas }, 24, 154, 200, 20);
        SetupInput(httpPort, "Порт HTTP", 5, false);
        Add(httpPort, 34, 183, 196, 20);

        Add(new Label { Text = "Порт SOCKS5", Font = SgFonts.Semibold(9.5f), BackColor = SgColors.Canvas }, 256, 154, 200, 20);
        SetupInput(socksPort, "Порт SOCKS5", 5, false);
        Add(socksPort, 266, 183, 196, 20);

        Add(new Label { Text = "&Логин", Font = SgFonts.Semibold(9.5f), BackColor = SgColors.Canvas }, 24, 218, 200, 20);
        SetupInput(login, "Логин", 256, false);
        Add(login, 34, 247, 196, 20);

        Add(new Label { Text = "&Пароль", Font = SgFonts.Semibold(9.5f), BackColor = SgColors.Canvas }, 256, 218, 200, 20);
        SetupInput(password, "Пароль", 512, true);
        Add(password, 266, 247, 196, 20);

        Add(new Label { Text = "До IPRoyal пароль передаётся по HTTP. HTTPS-сайты открываются через шифрованный туннель.",
            ForeColor = SgColors.Muted, BackColor = SgColors.Canvas, Font = SgFonts.Text(8.5f) }, 24, 284, 448, 36);
        error.ForeColor = SgColors.ErrorInk;
        error.BackColor = SgColors.Canvas;
        Add(error, 24, 322, 448, 46);

        var cancel = new SoftButton { Text = "Отмена", DialogResult = DialogResult.Cancel, Variant = ButtonVariant.Standard, Font = SgFonts.Text(9.5f), BackdropColor = SgColors.FooterBar };
        var save = new SoftButton { Text = "Сохранить", Variant = ButtonVariant.Accent, Font = SgFonts.Semibold(9.5f), BackdropColor = SgColors.FooterBar };
        Add(cancel, 230, 394, 112, 36);
        Add(save, 352, 394, 120, 36);
        CancelButton = cancel;
        AcceptButton = save;
        save.Click += delegate
        {
            try
            {
                var profile = ProxyProfile.Parse(address.Text, httpPort.Text, socksPort.Text);
                Credentials.Save(login.Text.Trim(), password.Text, profile: profile);
                password.Clear();
                DialogResult = DialogResult.OK;
            }
            catch (ArgumentException invalid) { error.Text = invalid.Message; }
            catch (Win32Exception) { error.Text = "Windows не сохранила данные. Проверьте доступ к хранилищу."; }
        };
        FormClosed += delegate { password.Clear(); };
    }

    private void SetupInput(TextBox box, string accessibleName, int maxLength, bool masked)
    {
        box.AccessibleName = accessibleName;
        box.MaxLength = maxLength;
        box.UseSystemPasswordChar = masked;
        box.BorderStyle = BorderStyle.None;
        box.BackColor = SgColors.White;
        box.ForeColor = SgColors.Ink;
        box.Font = SgFonts.Text(10f);
        box.Enter += delegate { Invalidate(); };
        box.Leave += delegate { Invalidate(); };
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        SgPaint.DrawInputFrame(e.Graphics, new Rectangle(24, 112, 448, 34), address.Focused, address.Enabled);
        SgPaint.DrawInputFrame(e.Graphics, new Rectangle(24, 176, 216, 34), httpPort.Focused, httpPort.Enabled);
        SgPaint.DrawInputFrame(e.Graphics, new Rectangle(256, 176, 216, 34), socksPort.Focused, socksPort.Enabled);
        SgPaint.DrawInputFrame(e.Graphics, new Rectangle(24, 240, 216, 34), login.Focused, login.Enabled);
        SgPaint.DrawInputFrame(e.Graphics, new Rectangle(256, 240, 216, 34), password.Focused, password.Enabled);
        SgPaint.DrawFooterBar(e.Graphics, ClientRectangle, 64);
    }

    internal void SetSavedProfile(string name, ProxyProfile profile)
    {
        address.Text = profile.Address;
        httpPort.Text = profile.HttpPort.ToString();
        socksPort.Text = profile.SocksPort.ToString();
        login.Text = name;
        ActiveControl = password;
    }

    private void Add(Control control, int x, int y, int width, int height)
    {
        control.SetBounds(x, y, width, height);
        Controls.Add(control);
    }
}

internal static class Program
{
    [STAThread]
    private static int Main(string[] arguments)
    {
        if (arguments.Length == 2 && arguments[0] == "--write-icon")
        {
            Symbols.SaveIcon(arguments[1]);
            return 0;
        }
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
        ReleaseUpdate update = null;
        string installer = null;
        using (var singleton = new Mutex(false, @"Local\SG VPN Public"))
        {
            bool acquired;
            bool legacy = arguments.Length == 1 && arguments[0] == "--connect-system-legacy";
            bool connectSystem = legacy || (arguments.Length == 1 && arguments[0] == "--connect-system");
            bool connectHttp = arguments.Length == 1 && arguments[0] == "--connect-http";
            bool system = connectSystem || (arguments.Length == 1 && arguments[0] == "--system-ui");
            try { acquired = singleton.WaitOne(system ? 8000 : 0); }
            catch (AbandonedMutexException) { acquired = true; }
            if (!acquired)
            {
                MessageBox.Show("SG VPN уже запущен.", "SG VPN", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return 0;
            }
            try
            {
                using (var window = new SgWindow(connectSystem, connectHttp, legacy))
                {
                    Application.Run(window);
                    update = window.UpdateToInstall;
                    installer = window.UpdateInstaller;
                }
            }
            finally { singleton.ReleaseMutex(); }
        }
        if (update != null)
            try { update.Launch(installer); }
            catch (Exception error)
            {
                if (!(error is ProxyFailure || error is IOException || error is Win32Exception ||
                    error is UnauthorizedAccessException)) throw;
                MessageBox.Show("Установщик не запустился. Откройте SG VPN для повторной попытки.",
                    "Обновление SG VPN", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
        return 0;
    }
}
