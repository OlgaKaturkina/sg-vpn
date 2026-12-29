using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

internal sealed class AppExclusionsDialog : Form
{
    private readonly ListView files;
    private readonly Label empty, message;
    private readonly SoftButton remove;

    internal AppExclusionsDialog(string path = null)
    {
        path = path ?? AppExclusions.ListPath;
        Text = "Исключения для приложений";
        ClientSize = new Size(630, 452);
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        AutoScaleMode = AutoScaleMode.Dpi;
        MaximizeBox = MinimizeBox = ShowInTaskbar = false;
        Font = SgFonts.Text(9.5f);
        ForeColor = SgColors.Ink;
        BackColor = SgColors.Canvas;
        Win11Chrome.Apply(this);

        SgWindow.Label(this, "Приложения без VPN", 22, 18, 580, 32).Font = SgFonts.Display(15f);
        SgWindow.Label(this, "В системных режимах эти программы выходят в интернет с вашим обычным IP.\r\nДля игры добавьте и лаунчер, и саму игру.", 22, 54, 590, 44).ForeColor = SgColors.Muted;
        var add = SgWindow.Button(this, "Добавить .exe", "plus", 22, 104, 162, 36, false);
        remove = SgWindow.Button(this, "Убрать из списка", "close", 424, 104, 184, 36, false);
        files = new ListView { View = View.Details, HeaderStyle = ColumnHeaderStyle.Nonclickable,
            BorderStyle = BorderStyle.None, FullRowSelect = true, HideSelection = false,
            AccessibleName = "Приложения с прямым доступом", ShowItemToolTips = true };
        files.Columns.Add("Приложение", 134);
        files.Columns.Add("Папка", 428);
        SgWindow.Add(this, files, 22, 150, 586, 166);
        empty = SgWindow.Label(this, "Пока нет исключений для приложений", 22, 150, 586, 166);
        empty.TextAlign = ContentAlignment.MiddleCenter;
        empty.BackColor = SgColors.White;
        empty.ForeColor = SgColors.Muted;
        message = SgWindow.Label(this, "", 22, 328, 586, 50);
        var cancel = SgWindow.Button(this, "Отмена", null, 366, 400, 110, 36, false);
        var save = SgWindow.Button(this, "Сохранить", null, 486, 400, 122, 36, true);
        cancel.BackdropColor = save.BackdropColor = SgColors.FooterBar;
        cancel.DialogResult = DialogResult.Cancel;
        CancelButton = cancel;

        files.SelectedIndexChanged += delegate { remove.Enabled = files.SelectedItems.Count > 0; };
        files.KeyDown += delegate(object sender, KeyEventArgs args)
        {
            if (args.KeyCode == Keys.Delete) { remove.PerformClick(); args.Handled = true; }
        };
        remove.Click += delegate
        {
            foreach (var item in files.SelectedItems.Cast<ListViewItem>().ToArray()) files.Items.Remove(item);
            RefreshList();
        };
        add.Click += delegate
        {
            using (var picker = new OpenFileDialog { Title = "Выберите приложения для прямого доступа",
                Filter = "Приложения Windows (*.exe)|*.exe", Multiselect = true, RestoreDirectory = true })
                if (picker.ShowDialog(this) == DialogResult.OK) AddPaths(picker.FileNames);
        };
        save.Click += delegate
        {
            try
            {
                SiteExclusions.SaveList(path, Paths());
                DialogResult = DialogResult.OK;
            }
            catch (IOException) { Error("Не удалось сохранить список. Проверьте доступ к папке SG VPN."); }
            catch (UnauthorizedAccessException) { Error("Нет прав для сохранения списка приложений."); }
        };
        try { AddPaths(AppExclusions.Read(path)); }
        catch (Exception error)
        {
            if (!(error is IOException || error is UnauthorizedAccessException || error is ProxyFailure)) throw;
            add.Enabled = remove.Enabled = save.Enabled = false;
            empty.Text = "Список недоступен";
            empty.BringToFront();
            Error("Не удалось прочитать AppExclusions.txt. Проверьте файл в папке SG VPN Public.");
        }
    }

    private string[] Paths()
    {
        return files.Items.Cast<ListViewItem>().Select(item => (string)item.Tag).ToArray();
    }

    internal void AddPaths(string[] paths)
    {
        string[] all;
        try { all = AppExclusions.Normalize(Paths().Concat(paths)); }
        catch (ProxyFailure error) { Error(error.Message); return; }
        foreach (string path in all.Skip(files.Items.Count))
        {
            var item = new ListViewItem(Path.GetFileName(path)) { Tag = path, ToolTipText = path };
            item.SubItems.Add(Path.GetDirectoryName(path));
            if (!File.Exists(path)) { item.ForeColor = SgColors.ErrorInk; item.Text += " (не найден)"; }
            files.Items.Add(item);
        }
        RefreshList();
    }

    private void RefreshList()
    {
        empty.Visible = files.Items.Count == 0;
        files.Visible = files.Items.Count > 0;
        remove.Enabled = files.SelectedItems.Count > 0;
        message.ForeColor = SgColors.Muted;
        message.Text = "После сохранения переподключите SG VPN и перезапустите приложение.\r\nИсключение действует только для выбранного пути.";
    }

    private void Error(string text) { message.ForeColor = SgColors.ErrorInk; message.Text = text; }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        SgPaint.DrawFooterBar(e.Graphics, ClientRectangle, 68);
    }
}
