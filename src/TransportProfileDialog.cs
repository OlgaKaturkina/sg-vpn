using System;
using System.Drawing;
using System.Windows.Forms;

internal sealed class TransportProfileDialog : Form
{
    private readonly TextBox country, link;
    private readonly FluentComboBox protocol;
    private readonly Label source, hint, error;
    private readonly SoftButton choose;
    private string file;

    internal string CountryName { get { return country.Text.Trim(); } }
    internal string ProtocolName { get { return (string)protocol.SelectedItem; } }
    internal string Configuration { get { return ProtocolName == TransportProfile.Awg ? EmbeddedAmnezia.ReadExport(file) : link.Text.Trim(); } }

    internal TransportProfileDialog(string initialCountry)
    {
        Text = "Импорт входного профиля";
        ClientSize = new Size(512, 336);
        Font = SgFonts.Text(9.5f);
        ForeColor = SgColors.Ink;
        BackColor = SgColors.Canvas;
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        AutoScaleMode = AutoScaleMode.Dpi;
        MinimizeBox = MaximizeBox = false;
        ShowInTaskbar = false;
        DoubleBuffered = true;
        Win11Chrome.Apply(this);

        var title = SgWindow.Label(this, "Импорт входного профиля", 24, 18, 464, 28);
        title.Font = SgFonts.Display(13f);
        title.BackColor = SgColors.Canvas;

        var countryLabel = SgWindow.Label(this, "Страна или локация", 24, 56, 272, 20);
        countryLabel.Font = SgFonts.Semibold(9.5f);
        countryLabel.BackColor = SgColors.Canvas;
        var protocolLabel = SgWindow.Label(this, "Протокол", 310, 56, 178, 20);
        protocolLabel.Font = SgFonts.Semibold(9.5f);
        protocolLabel.BackColor = SgColors.Canvas;

        country = new TextBox
        {
            Text = initialCountry ?? "",
            AccessibleName = "Страна или локация",
            MaxLength = 64,
            BorderStyle = BorderStyle.None,
            BackColor = SgColors.White,
            ForeColor = SgColors.Ink,
            Font = SgFonts.Text(10f)
        };
        country.Enter += delegate { Invalidate(); };
        country.Leave += delegate { Invalidate(); };
        SgWindow.Add(this, country, 34, 85, 252, 20);

        protocol = new FluentComboBox
        {
            AccessibleName = "Протокол профиля",
            Font = SgFonts.Text(9.5f),
            BackdropColor = SgColors.Canvas
        };
        protocol.Items.AddRange(new object[] { TransportProfile.Awg, TransportProfile.Vless });
        SgWindow.Add(this, protocol, 310, 78, 178, 34);

        source = SgWindow.Label(this, "", 24, 124, 464, 22);
        source.Font = SgFonts.Semibold(9.5f);
        source.BackColor = SgColors.Canvas;

        choose = SgWindow.Button(this, "Выбрать файл .conf", "file", 24, 150, 214, 38, false);
        choose.Click += delegate
        {
            using (var dialog = new OpenFileDialog
            {
                Title = "Файл AmneziaWG для этого ПК",
                Filter = "Профиль AmneziaWG (*.conf)|*.conf|Все файлы (*.*)|*.*",
                CheckFileExists = true
            })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                file = dialog.FileName;
                hint.Text = System.IO.Path.GetFileName(file);
                error.Text = "";
            }
        };

        link = new TextBox
        {
            AccessibleName = "Ссылка VLESS",
            UseSystemPasswordChar = true,
            MaxLength = 32768,
            BorderStyle = BorderStyle.None,
            BackColor = SgColors.White,
            ForeColor = SgColors.Ink,
            Font = SgFonts.Text(10f)
        };
        link.Enter += delegate { Invalidate(); };
        link.Leave += delegate { Invalidate(); };
        SgWindow.Add(this, link, 34, 159, 444, 20);

        hint = SgWindow.Label(this, "", 24, 198, 464, 22);
        hint.ForeColor = SgColors.Muted;
        hint.BackColor = SgColors.Canvas;
        hint.AutoEllipsis = true;

        error = SgWindow.Label(this, "", 24, 224, 464, 38);
        error.ForeColor = SgColors.ErrorInk;
        error.BackColor = SgColors.Canvas;

        var cancel = SgWindow.Button(this, "Отмена", null, 246, 286, 112, 36, false);
        cancel.DialogResult = DialogResult.Cancel;
        cancel.BackdropColor = SgColors.FooterBar;
        var save = SgWindow.Button(this, "Сохранить", null, 368, 286, 120, 36, true);
        save.BackdropColor = SgColors.FooterBar;
        AcceptButton = save;
        CancelButton = cancel;

        save.Click += delegate
        {
            if (CountryName.Length == 0) { error.Text = "Укажите страну или локацию."; country.Focus(); return; }
            if ((ProtocolName == TransportProfile.Awg && file == null) ||
                (ProtocolName == TransportProfile.Vless && link.Text.Trim().Length == 0))
            {
                error.Text = "Добавьте конфигурацию для выбранного протокола.";
                return;
            }
            DialogResult = DialogResult.OK;
        };
        protocol.SelectedIndexChanged += delegate
        {
            bool awg = ProtocolName == TransportProfile.Awg;
            source.Text = awg ? "Конфигурация AmneziaWG 3.1" : "Ссылка vless://";
            choose.Visible = awg;
            link.Visible = !awg;
            hint.Text = awg ? (file == null ? "Используйте отдельный файл для этого ПК." : System.IO.Path.GetFileName(file)) : "Транспорт TCP или XHTTP, защита Reality.";
            error.Text = "";
            Invalidate();
        };
        protocol.SelectedIndex = 0;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        SgPaint.DrawInputFrame(e.Graphics, new Rectangle(24, 78, 272, 34), country.Focused, country.Enabled);
        if (link.Visible)
        {
            SgPaint.DrawInputFrame(e.Graphics, new Rectangle(24, 152, 464, 34), link.Focused, link.Enabled);
        }
        SgPaint.DrawFooterBar(e.Graphics, ClientRectangle, 64);
    }
}
