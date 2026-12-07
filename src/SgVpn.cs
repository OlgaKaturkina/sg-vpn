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
[assembly: AssemblyFileVersion("1.2.17.0")]

internal sealed class SgWindow : Form
{
    private static readonly Color Accent = SgColors.Red;
    private static readonly Color Paper = SgColors.Paper;
    private static readonly Color Ink = SgColors.Ink;
    private static readonly Color Muted = SgColors.Muted;
    private readonly Label state, detail, exit, endpoint, notice;
    private readonly SoftButton toggle, releaseLock, openBrowser, check, editCredentials, importTransport;
    private readonly SoftButton closeApp;
    private readonly SoftButton checkAntigravity, updateButton;
    private readonly ComboBox browserChoice, mode;
    private readonly ComboBox countryChoice, protocolChoice;
    private readonly Panel browserPanel, transportPanel;
    private readonly Label transportHint;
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
    private ExitInfo verified;
    private ConnectionLog activeLog;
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

    internal SgWindow(bool connectSystem = false, bool connectHttp = false, bool legacy = false)
    {
        Text = "SG VPN";
        ClientSize = new Size(774, 610);
        FormBorderStyle = FormBorderStyle.FixedSingle;
        StartPosition = FormStartPosition.CenterScreen;
        MaximizeBox = false;
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = new Font("Segoe UI", 10);
        ForeColor = Ink;
        BackColor = Paper;
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);

        var sidebar = new Panel { BackColor = Accent, ForeColor = SgColors.White };
        Add(this, sidebar, 0, 0, 264, 610);
        var mark = new PictureBox { Image = Symbols.Brand(54), SizeMode = PictureBoxSizeMode.Zoom };
        Add(sidebar, mark, 27, 29, 54, 54);
        var title = Label(sidebar, "SG VPN", 24, 100, 216, 44);
        title.Font = new Font("Segoe UI", 24, FontStyle.Bold);
        var subtitle = Label(sidebar, "Сингапур · IPRoyal ISP", 27, 151, 211, 30);
        subtitle.ForeColor = SgColors.OnRed;
        Add(sidebar, new Label { BackColor = Color.FromArgb(229, 126, 143) }, 27, 194, 211, 1);
        state = Label(sidebar, "", 27, 219, 211, 56);
        state.Font = new Font("Segoe UI", 17, FontStyle.Bold);
        detail = Label(sidebar, "", 27, 277, 211, 100);
        detail.ForeColor = subtitle.ForeColor;
        toggle = Button(sidebar, "Подключить", "power", 27, 402, 211, 52, true);
        toggle.Click += Toggle;
        AcceptButton = toggle;
        releaseLock = Button(sidebar, "Снять блокировку", null, 27, 466, 211, 36, false);
        releaseLock.BackColor = Accent;
        releaseLock.ForeColor = SgColors.White;
        releaseLock.FlatAppearance.BorderColor = SgColors.OnRed;
        releaseLock.AccessibleDescription = "Останавливает системный режим SG VPN и снимает его Kill Switch.";
        releaseLock.Click += ReleaseNetworkLock;
        closeApp = Button(sidebar, "Закрыть", null, 27, 510, 211, 30, false);
        closeApp.BackColor = Accent;
        closeApp.ForeColor = SgColors.White;
        closeApp.FlatAppearance.BorderSize = 0;
        closeApp.AccessibleDescription = "Отключает SG VPN, снимает его Kill Switch и завершает приложение.";
        closeApp.Click += delegate { ExitApplication(); };
        updateButton = Button(sidebar, "Проверить обновления", null, 27, 553, 211, 40, false);
        updateButton.BackColor = Accent;
        updateButton.ForeColor = SgColors.White;
        updateButton.FlatAppearance.BorderColor = SgColors.OnRed;
        updateButton.Click += async delegate
        {
            if (availableUpdate == null) await CheckForUpdate(true);
            else await InstallUpdate();
        };

        var heading = Label(this, "Подключение", 293, 27, 222, 43);
        heading.Font = new Font("Segoe UI", 22, FontStyle.Bold);
        var sites = Button(this, "Исключения для сайтов", null, 525, 31, 217, 36, false);
        sites.Click += delegate { using (var dialog = new SiteExclusionsDialog()) dialog.ShowDialog(this); };
        var modeLabel = Label(this, "Режим", 296, 92, 109, 30);
        modeLabel.ForeColor = Muted;
        mode = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = "Режим подключения" };
        mode.Items.AddRange(new object[] { "Браузер и HTTP-прокси", "Все приложения · встроенный туннель", "Все приложения · прокси AmneziaVPN" });
        Add(this, mode, 410, 86, 332, 35);
        upstream = Label(this, "", 296, 128, 444, 28);
        upstream.ForeColor = Muted;
        editCredentials = Button(this, "Учётные данные IPRoyal", "settings", 296, 157, 245, 42, false);
        editCredentials.Click += delegate { EditCredentials(); };
        importTransport = Button(this, "Импорт профиля", null, 553, 157, 189, 42, false);
        importTransport.Click += delegate { ImportTransport(); };

        Separator(218);
        browserPanel = new Panel();
        transportPanel = new Panel();
        Add(this, browserPanel, 296, 234, 446, 112);
        Add(this, transportPanel, 296, 234, 446, 112);
        Label(browserPanel, "Браузер", 0, 2, 446, 30).Font = new Font("Segoe UI", 13, FontStyle.Bold);
        Label(browserPanel, "Отдельный профиль доступен в режиме HTTP-прокси.", 0, 37, 446, 29).ForeColor = Muted;
        browserChoice = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = "Браузер SG VPN" };
        Add(browserPanel, browserChoice, 0, 78, 151, 29);
        if (BrowserSession.Find(true) != null) browserChoice.Items.Add("Microsoft Edge");
        if (BrowserSession.Find(false) != null) browserChoice.Items.Add("Google Chrome");
        if (browserChoice.Items.Count > 0) browserChoice.SelectedIndex = 0;
        openBrowser = Button(browserPanel, "Открыть браузер", "network", 164, 70, 282, 42, false);
        openBrowser.Click += delegate { OpenBrowser(); };
        browserChoice.SelectedIndexChanged += delegate { RefreshControls(); };

        Label(transportPanel, "Страна входа", 0, 3, 248, 27);
        Label(transportPanel, "Протокол", 260, 3, 186, 27);
        countryChoice = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = "Страна входного туннеля" };
        protocolChoice = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = "Протокол входного туннеля" };
        Add(transportPanel, countryChoice, 0, 34, 248, 33);
        Add(transportPanel, protocolChoice, 260, 34, 186, 33);
        transportHint = Label(transportPanel, "", 0, 70, 446, 39);
        transportHint.ForeColor = Muted;
        countryChoice.SelectedIndexChanged += delegate { if (!fillingProfiles) FillProtocols(null); };
        protocolChoice.SelectedIndexChanged += delegate { if (!fillingProfiles) UpdateTransportHint(); };

        Separator(363);
        Section("Внешний IP", 382);
        exit = Label(this, "Появится после подключения", 296, 418, 251, 43);
        exit.ForeColor = Muted;
        check = Button(this, "Проверить IP", null, 557, 413, 185, 42, false);
        check.Click += CheckIp;
        endpoint = Label(this, "", 296, 464, 446, 26);
        endpoint.ForeColor = Muted;
        notice = Label(this, "", 296, 493, 446, 42);
        notice.ForeColor = Muted;
        Separator(541);
        checkAntigravity = Button(this, "Проверить DNS и Antigravity", "network", 296, 553, 446, 40, false);
        checkAntigravity.Click += ShowAntigravityDiagnostics;

        LoadTransportProfiles();
        mode.SelectedIndexChanged += delegate { PresentMode(); };
        mode.SelectedIndex = connectHttp ? 0 : legacy ? 2 : 1;
        monitor = new System.Windows.Forms.Timer { Interval = 2000 };
        monitor.Tick += async delegate
        {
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
        Shown += async delegate
        {
            try
            {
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
        var trayMenu = new ContextMenuStrip();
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
            trayIcon.Dispose();
            trayMenu.Dispose();
            monitor.Dispose();
        };
    }

    private void RestoreWindow()
    {
        if (exitRequested) return;
        Show();
        WindowState = FormWindowState.Normal;
        Activate();
        trayIcon.Visible = false;
    }

    private void ExitApplication()
    {
        if (exitRequested) return;
        exitRequested = true;
        Close();
    }

    private async Task CheckForUpdate(bool manual)
    {
        if (closing || exitRequested || updateOperation != null) return;
        var operation = new CancellationTokenSource();
        updateOperation = operation;
        updateButton.Text = "Проверяем обновления…";
        RefreshControls();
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
                SetStatus("Закрытие…", "Останавливаем подключение SG VPN.");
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
            ? (SelectedTransport() == null ? "Импортируйте профиль для первого подключения." : "Выберите страну и протокол, затем подключитесь.")
            : SystemMode ? "При подключении SG VPN запустит локальный прокси Amnezia Premium." :
            "Подключите прокси для браузера и приложений с настройкой HTTP-прокси.");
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
        Label(this, text, 294, y, 448, 30).Font = new Font("Segoe UI", 13, FontStyle.Bold);
    }

    private void Separator(int y)
    {
        Add(this, new Label { BackColor = SgColors.Rule }, 296, y, 446, 1);
    }

    internal static SoftButton Button(Control parent, string text, string symbol, int x, int y, int width, int height, bool primary)
    {
        var button = new SoftButton
        {
            Text = text, FlatStyle = FlatStyle.Flat, UseVisualStyleBackColor = false,
            BackColor = primary ? SgColors.White : Paper, ForeColor = primary ? Accent : Ink
        };
        button.FlatAppearance.BorderSize = primary ? 0 : 1;
        button.FlatAppearance.BorderColor = SgColors.Border;
        if (symbol != null) button.Image = Symbols.Draw(symbol, Accent, 20);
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
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
        }
        PresentMode();
        SetStatus("Отключено", "Учётные данные сохранены. Можно подключиться.");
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
        FillProtocols(selected == null ? null : selected.Protocol);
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
        if (profileError != null) { SetStatus("Ошибка профилей", profileError); return false; }
        using (var dialog = new TransportProfileDialog(countryChoice.SelectedItem as string))
        {
            while (dialog.ShowDialog(this) == DialogResult.OK)
            {
                try
                {
                    var newCatalog = new TransportCatalog { Profiles = catalog.Profiles.ToList(), SelectedId = catalog.SelectedId };
                    string name = dialog.CountryName;
                    string protocol = dialog.ProtocolName;
                    bool replace = catalog.Find(name, protocol) != null;
                    var imported = newCatalog.Add(name, protocol, dialog.Configuration);
                    if (replace && MessageBox.Show(this, "Заменить сохранённый профиль для этой страны и протокола?",
                        "Замена профиля", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return false;
                    profileStore.Save(newCatalog);
                    catalog = newCatalog;
                    FillTransportChoices(imported);
                    SetStatus("Отключено", "Профиль сохранён. Можно подключиться.");
                    return true;
                }
                catch (ProxyFailure error) { MessageBox.Show(this, error.Message, "Импорт профиля", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
                catch (Exception error)
                {
                    if (!(error is IOException || error is UnauthorizedAccessException ||
                        error is CryptographicException || error is DecoderFallbackException)) throw;
                    MessageBox.Show(this, "Не удалось прочитать конфигурацию или сохранить защищённый профиль.",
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
        if (embedded)
        {
            log.Step("Выбор входного профиля");
            if (SelectedTransport() == null && !ImportTransport()) return;
            carrier = SelectedTransport();
            if (carrier == null) return;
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
            useSystem ? "Запускаем локальный прокси AmneziaVPN." : "Проверяем доступ к IPRoyal и внешний IP.");
        RefreshControls();
        try
        {
            ExitInfo result;
            if (useSystem)
            {
                var started = await Task.Run(() =>
                {
                    if (embedded) log.Step("Чтение защищённого профиля " + carrier.Protocol);
                    return SystemTunnel.Start(secrets, operation.Token, excludedSites, log, embedded ? carrier.GetConnection() : null);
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
        if ((relay == null && tunnel == null) || pending != null || verified == null) return;
        var operation = new CancellationTokenSource();
        var log = activeLog;
        if (log != null) log.Record("Запрошена проверка внешнего IP.");
        pending = operation;
        RefreshControls();
        notice.Text = "Проверяем внешний IP…";
        try
        {
            bool system = tunnel != null;
            var result = system ? await SystemTunnel.CheckExit(null, operation.Token, log, tunnel.Embedded) : await relay.CheckExit(operation.Token);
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
        finally { FinishOperation(operation); }
    }

    private async Task MonitorExit(SystemTunnel current)
    {
        try
        {
            var result = await SystemTunnel.CheckExit(null, CancellationToken.None, null, current.Embedded);
            if (tunnel != current || pending != null) return;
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
        SetStatus("Подключено", tunnel != null ? "Системный трафик TCP и UDP идёт через Amnezia и IPRoyal." :
            "Откройте браузер SG VPN. При отключении его окна закроются.");
        exit.Text = result.Address + (result.Country == "SG" ? " · Сингапур" : result.Country == null ? "" : " · " + result.Country);
        exit.ForeColor = Ink;
        endpoint.Text = tunnel != null ? (tunnel.Embedded ? "TUN SG VPN · " + SelectedTransport().Protocol :
            "TUN SG VPN · Amnezia 127.0.0.1:" + tunnel.AmneziaPort) :
            "Локальный HTTP-прокси  " + relay.Address;
        notice.Text = tunnel != null ? "Kill Switch включён." :
            result.Country == "SG" ? "Страна по данным Cloudflare." : "Сингапур не подтверждён по данным Cloudflare.";
    }

    private void ShowOutage(string reason)
    {
        if (interrupted) return;
        interrupted = true;
        if (activeLog != null) activeLog.Record("Обрыв связи. " + reason + " Kill Switch остаётся включён.");
        SetStatus("Обрыв связи", reason);
        exit.Text = "Прямой интернет заблокирован";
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
        if (pending != null)
        {
            stopping = true;
            pending.Cancel();
        }
        if (browser != null) { browser.Dispose(); browser = null; }
        bool system = tunnel != null;
        if (tunnel != null) { tunnel.Dispose(); tunnel = null; }
        if (relay != null) { relay.Dispose(); relay = null; }
        if (activeLog != null)
        {
            activeLog.Record(system ? "Сеанс остановлен. Kill Switch SG VPN снят." : "Локальный HTTP-прокси остановлен.");
            activeLog = null;
        }
        verified = null;
        interrupted = false;
        if (closing) return;
        SetStatus("Отключено", SystemMode ? "Системный режим SG VPN остановлен." :
            "Прокси остановлен. Обычные окна браузера используют настройки Windows.");
        exit.Text = "Появится после подключения";
        exit.ForeColor = Muted;
        endpoint.Text = "";
        notice.Text = SystemMode ? "SG VPN запустит Amnezia при подключении." : "";
        RefreshControls();
    }

    private void SetStatus(string title, string description) { state.Text = title; detail.Text = description; }
    private void ShowFailure(string message, ConnectionLog log, Exception error)
    {
        if (log != null) log.Fail(message, error);
        SetStatus("Ошибка подключения", message);
    }

    private void RefreshControls()
    {
        bool active = verified != null;
        bool busy = pending != null;
        toggle.Text = stopping ? "Остановка…" : active ? "Отключить" : busy ? "Отменить" : "Подключить";
        toggle.Enabled = !stopping;
        editCredentials.Enabled = !active && !busy && tunnel == null;
        importTransport.Visible = EmbeddedMode;
        importTransport.Enabled = !active && !busy && tunnel == null;
        editCredentials.Width = EmbeddedMode ? 245 : 446;
        browserPanel.Visible = !EmbeddedMode;
        transportPanel.Visible = EmbeddedMode;
        countryChoice.Enabled = !active && !busy && tunnel == null && countryChoice.Items.Count != 0;
        protocolChoice.Enabled = !active && !busy && tunnel == null && protocolChoice.Items.Count != 0;
        mode.Enabled = !active && !busy && tunnel == null;
        releaseLock.Enabled = !stopping;
        closeApp.Enabled = !exitRequested;
        checkAntigravity.Enabled = !busy && !exitRequested;
        updateButton.Enabled = updateOperation == null && !busy && !exitRequested;
        openBrowser.Enabled = !SystemMode && active && !busy && browserChoice.Items.Count != 0;
        browserChoice.Enabled = !SystemMode && !busy && browserChoice.Items.Count != 0;
        check.Enabled = active && !busy && (tunnel == null || tunnel.Running);
        if (!SystemMode && browserChoice.Items.Count == 0 && !active)
            notice.Text = "Для отдельного профиля нужен Microsoft Edge или Google Chrome.";
    }
}

internal sealed class SiteExclusionsDialog : Form
{
    internal SiteExclusionsDialog(Func<string[]> readAmneziaSites = null)
    {
        Text = "Исключения для сайтов";
        ClientSize = new Size(534, 399);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        AutoScaleMode = AutoScaleMode.Dpi;
        StartPosition = FormStartPosition.CenterParent;
        MaximizeBox = MinimizeBox = ShowInTaskbar = false;
        Font = new Font("Segoe UI", 10);
        BackColor = SgColors.Paper;
        ForeColor = SgColors.Ink;

        Add(new Label { Text = "Домены и IP-адреса, по одному на строку", AutoSize = false }, 24, 21, 486, 25);
        Add(new Label { Text = "Сайты .ru уже идут напрямую.",
            ForeColor = SgColors.Muted }, 24, 49, 486, 40);
        var editor = new TextBox { Multiline = true, AcceptsReturn = true, ScrollBars = ScrollBars.Vertical,
            AccessibleName = "Исключения для сайтов", MaxLength = SiteExclusions.MaxTextLength };
        Add(editor, 24, 88, 486, 193);
        Add(new Label { Text = "Порты 80 и 443. Изменения применятся при следующем подключении.",
            ForeColor = SgColors.Muted }, 24, 292, 486, 25);

        var error = new Label { ForeColor = SgColors.Red };
        Add(error, 24, 320, 486, 32);
        var import = new Button { Text = "Импорт из Amnezia",
            AccessibleDescription = "Добавляет в редактор сайты и IP-адреса из списка прямого доступа Amnezia." };
        Add(import, 24, 355, 191, 33);
        var cancel = new Button { Text = "Отмена", DialogResult = DialogResult.Cancel };
        var save = new Button { Text = "Сохранить", BackColor = SgColors.Red, ForeColor = SgColors.White,
            FlatStyle = FlatStyle.Flat, UseVisualStyleBackColor = false };
        save.FlatAppearance.BorderSize = 0;
        Add(cancel, 245, 355, 114, 33);
        Add(save, 371, 355, 139, 33);
        CancelButton = cancel;
        ActiveControl = editor;
        try { editor.Text = SiteExclusions.ReadText(); }
        catch (IOException) { error.Text = "Не удалось открыть список исключений."; }
        catch (UnauthorizedAccessException) { error.Text = "Нет доступа к списку исключений."; }
        Func<string[]> readImport = readAmneziaSites ?? AmneziaSiteImport.Read;
        import.Click += delegate
        {
            error.ForeColor = SgColors.Red;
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
                error.ForeColor = SgColors.Ink;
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
            error.ForeColor = SgColors.Red;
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
        ClientSize = new Size(478, 382);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        AutoScaleMode = AutoScaleMode.Dpi;
        StartPosition = FormStartPosition.CenterParent;
        MaximizeBox = MinimizeBox = ShowInTaskbar = false;
        Font = new Font("Segoe UI", 10);
        BackColor = SgColors.Paper;
        ForeColor = SgColors.Ink;
        var summary = new Label { Text = "Введите данные своего сингапурского прокси IPRoyal.\r\nОни сохранятся в хранилище Windows." };
        Add(summary, 24, 20, 430, 54);
        Add(new Label { Text = "IPv4-адрес" }, 24, 80, 102, 27);
        address.AccessibleName = "IPv4-адрес прокси";
        address.MaxLength = 15;
        Add(address, 131, 77, 323, 28);
        Add(new Label { Text = "Порт HTTP" }, 24, 120, 102, 27);
        httpPort.AccessibleName = "Порт HTTP";
        httpPort.MaxLength = 5;
        Add(httpPort, 131, 117, 87, 28);
        Add(new Label { Text = "Порт SOCKS5" }, 239, 120, 114, 27);
        socksPort.AccessibleName = "Порт SOCKS5";
        socksPort.MaxLength = 5;
        Add(socksPort, 367, 117, 87, 28);
        Add(new Label { Text = "&Логин" }, 24, 160, 102, 27);
        login.AccessibleName = "Логин";
        login.MaxLength = 256;
        Add(login, 131, 157, 323, 28);
        Add(new Label { Text = "&Пароль" }, 24, 200, 102, 27);
        password.AccessibleName = "Пароль";
        password.UseSystemPasswordChar = true;
        password.MaxLength = 512;
        Add(password, 131, 197, 323, 28);
        Add(new Label { Text = "До IPRoyal пароль передаётся по HTTP.\r\nHTTPS-сайты открываются через шифрованный туннель." }, 24, 238, 430, 50);
        error.ForeColor = SgColors.Red;
        Add(error, 24, 292, 430, 39);
        var cancel = new Button { Text = "Отмена", DialogResult = DialogResult.Cancel };
        var save = new Button { Text = "Сохранить", BackColor = SgColors.Red, ForeColor = SgColors.White,
            FlatStyle = FlatStyle.Flat, UseVisualStyleBackColor = false };
        save.FlatAppearance.BorderSize = 0;
        Add(cancel, 194, 335, 112, 33);
        Add(save, 316, 335, 138, 33);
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
