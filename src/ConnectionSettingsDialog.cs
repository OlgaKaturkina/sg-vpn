using System.Drawing;
using System.Windows.Forms;

internal sealed class ConnectionSettingsDialog : Form
{
    private bool embedded = true;

    internal ConnectionSettingsDialog()
    {
        Text = "Настройки SG VPN";
        ClientSize = new Size(520, 528);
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

        var title = SgWindow.Label(this, "Настройки", 20, 16, 480, 34);
        title.Font = SgFonts.Display(16.5f);
        var done = SgWindow.Button(this, "Готово", null, 370, 482, 130, 34, false);
        done.Anchor = AnchorStyles.Bottom | AnchorStyles.Right;
        done.DialogResult = DialogResult.OK;
        CancelButton = done;
        done.TabIndex = 100;
    }

    internal void SetTransportVisible(Control transport, bool visible)
    {
        transport.Visible = visible;
        if (embedded == visible) return;
        embedded = visible;
        int sectionHeight = transport.Height + 36;
        ClientSize = new Size(ClientSize.Width, ClientSize.Height + (visible ? sectionHeight : -sectionHeight));
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        SgPaint.DrawCard(e.Graphics, new Rectangle(20, 64, 480, 152), 8);
        using (var rule = new Pen(SgColors.Rule, 1f))
            e.Graphics.DrawLine(rule, 38, 120, 482, 120);
        if (embedded) SgPaint.DrawCard(e.Graphics, new Rectangle(20, 230, 480, 204), 8);
    }
}
