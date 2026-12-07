using System;
using System.Drawing;
using System.Windows.Forms;

internal sealed class TransportProfileDialog : Form
{
    private readonly TextBox country, link;
    private readonly ComboBox protocol;
    private readonly Label source, hint, error;
    private readonly Button choose;
    private string file;

    internal string CountryName { get { return country.Text.Trim(); } }
    internal string ProtocolName { get { return (string)protocol.SelectedItem; } }
    internal string Configuration { get { return ProtocolName == TransportProfile.Awg ? EmbeddedAmnezia.ReadExport(file) : link.Text.Trim(); } }

    internal TransportProfileDialog(string initialCountry)
    {
        Text = "Импорт входного профиля";
        ClientSize = new Size(492, 290);
        Font = new Font("Segoe UI", 10);
        ForeColor = SgColors.Ink;
        BackColor = SgColors.Paper;
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        AutoScaleMode = AutoScaleMode.Dpi;
        MinimizeBox = MaximizeBox = false;
        ShowInTaskbar = false;
        SgWindow.Label(this, "Страна или локация", 22, 20, 263, 24);
        SgWindow.Label(this, "Протокол", 300, 20, 170, 24);
        country = new TextBox { Text = initialCountry ?? "", AccessibleName = "Страна или локация", MaxLength = 64 };
        protocol = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = "Протокол профиля" };
        protocol.Items.AddRange(new object[] { TransportProfile.Awg, TransportProfile.Vless });
        SgWindow.Add(this, country, 22, 48, 263, 29);
        SgWindow.Add(this, protocol, 300, 48, 170, 29);
        source = SgWindow.Label(this, "", 22, 88, 448, 25);
        choose = SgWindow.Button(this, "Выбрать файл .conf", null, 22, 119, 178, 36, false);
        choose.Click += delegate
        {
            using (var dialog = new OpenFileDialog { Title = "Файл AmneziaWG для этого ПК",
                Filter = "Профиль AmneziaWG (*.conf)|*.conf|Все файлы (*.*)|*.*", CheckFileExists = true })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                file = dialog.FileName;
                hint.Text = System.IO.Path.GetFileName(file);
                error.Text = "";
            }
        };
        link = new TextBox { AccessibleName = "Ссылка VLESS", UseSystemPasswordChar = true, MaxLength = 32768 };
        SgWindow.Add(this, link, 22, 123, 448, 29);
        hint = SgWindow.Label(this, "", 22, 165, 448, 23);
        hint.ForeColor = SgColors.Muted;
        hint.AutoEllipsis = true;
        error = SgWindow.Label(this, "", 22, 192, 448, 42);
        var save = SgWindow.Button(this, "Сохранить", null, 307, 238, 163, 37, false);
        var cancel = SgWindow.Button(this, "Отмена", null, 196, 238, 101, 37, false);
        cancel.DialogResult = DialogResult.Cancel;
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
        };
        protocol.SelectedIndex = 0;
    }
}
