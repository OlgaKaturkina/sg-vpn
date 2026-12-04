using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Windows.Forms;

internal static class SgColors
{
    internal static readonly Color Red = Color.FromArgb(193, 23, 48);
    internal static readonly Color White = Color.White;
    internal static readonly Color Paper = Color.FromArgb(255, 252, 252);
    internal static readonly Color Ink = Color.FromArgb(43, 25, 30);
    internal static readonly Color Muted = Color.FromArgb(101, 68, 77);
    internal static readonly Color OnRed = Color.FromArgb(255, 240, 244);
    internal static readonly Color Border = Color.FromArgb(165, 114, 126);
    internal static readonly Color Rule = Color.FromArgb(234, 213, 218);
    internal static readonly Color Disabled = Color.FromArgb(246, 232, 235);
}

public sealed class SoftButton : Button {
    bool hover, pressed;
    public SoftButton() { SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true); }
    protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { hover = pressed = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e) { pressed = true; Invalidate(); base.OnMouseDown(e); }
    protected override void OnMouseUp(MouseEventArgs e) { pressed = false; Invalidate(); base.OnMouseUp(e); }
    protected override void OnPaint(PaintEventArgs e) {
        var g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Parent == null ? SystemColors.Control : Parent.BackColor);
        Color fill = BackColor, ink = ForeColor;
        if (!Enabled) {
            bool quiet = FlatAppearance.BorderSize == 0 && Parent != null && BackColor == Parent.BackColor;
            fill = quiet ? BackColor : SgColors.Disabled;
            ink = quiet ? SgColors.OnRed : SgColors.Muted;
        }
        else if (pressed) fill = ControlPaint.Dark(fill, .08f);
        else if (hover) fill = ControlPaint.Light(fill, .12f);
        using(var path = new GraphicsPath()) {
            const int d = 16;
            path.AddArc(0,0,d,d,180,90); path.AddArc(Width-d-1,0,d,d,270,90);
            path.AddArc(Width-d-1,Height-d-1,d,d,0,90); path.AddArc(0,Height-d-1,d,d,90,90); path.CloseFigure();
            using(var brush = new SolidBrush(fill)) g.FillPath(brush,path);
            if(FlatAppearance.BorderSize > 0) using(var pen = new Pen(FlatAppearance.BorderColor)) g.DrawPath(pen,path);
        }
        int left = Image == null ? 8 : 44;
        if(Image != null) {
            if(Enabled) g.DrawImage(Image,16,(Height-Image.Height)/2,Image.Width,Image.Height);
            else ControlPaint.DrawImageDisabled(g,Image,16,(Height-Image.Height)/2,fill);
        }
        TextRenderer.DrawText(g,Text,Font,new Rectangle(left,0,Width-left-10,Height),ink,TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
        if(Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(g,new Rectangle(6,6,Width-12,Height-12),ink,fill);
    }
}

static class Symbols {
    public static Bitmap Draw(string kind, Color color, int size) {
        var image = new Bitmap(size, size);
        using (var g = Graphics.FromImage(image)) {
            g.SmoothingMode = SmoothingMode.AntiAlias; g.ScaleTransform(size / 24f, size / 24f);
            using (var p = new Pen(color, 1.7f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round }) {
                switch (kind) {
                    case "plus": g.DrawLine(p,12,4,12,20); g.DrawLine(p,4,12,20,12); break;
                    case "power": g.DrawArc(p, 4, 4, 16, 16, -48, 276); g.DrawLine(p, 12, 2, 12, 11); break;
                    case "file": g.DrawLines(p, new[] {new Point(14,2),new Point(5,2),new Point(5,22),new Point(20,22),new Point(20,8),new Point(14,2),new Point(14,8),new Point(20,8)}); g.DrawLine(p,9,13,16,13); g.DrawLine(p,9,17,16,17); break;
                    case "settings": for(int y=5;y<=19;y+=7) g.DrawLine(p,3,y,21,y); g.DrawRectangle(p,7,2,4,6); g.DrawRectangle(p,15,9,4,6); g.DrawRectangle(p,6,16,4,6); break;
                    case "port": g.DrawRectangle(p,5,7,14,10); g.DrawLine(p,9,3,9,7); g.DrawLine(p,15,3,15,7); g.DrawLine(p,12,17,12,22); break;
                    case "route": g.DrawLine(p,7,5,17,5); g.DrawLine(p,7,19,17,19); g.DrawBezier(p,17,5,23,5,23,12,17,12); g.DrawBezier(p,17,12,1,10,1,19,7,19); g.DrawEllipse(p,2,2,5,5); g.DrawLines(p,new[]{new Point(14,16),new Point(18,19),new Point(14,22)}); break;
                    case "save": g.DrawPolygon(p,new[]{new Point(3,3),new Point(18,3),new Point(21,6),new Point(21,21),new Point(3,21)}); g.DrawRectangle(p,7,3,9,6); g.DrawRectangle(p,7,14,10,7); break;
                    case "unlock": g.DrawRectangle(p,4,11,16,11); g.DrawArc(p,8,2,10,12,180,205); g.DrawLine(p,12,15,12,18); break;
                    case "network": g.DrawEllipse(p,2,2,20,20); g.DrawEllipse(p,7,2,10,20); g.DrawLine(p,3,8,21,8); g.DrawLine(p,3,16,21,16); break;
                    case "shield": g.DrawLines(p,new[]{new Point(12,2),new Point(21,6),new Point(20,14),new Point(17,19),new Point(12,22),new Point(7,19),new Point(4,14),new Point(3,6),new Point(12,2)}); g.DrawLines(p,new[]{new Point(8,12),new Point(11,15),new Point(17,9)}); break;
                }
            }
        }
        return image;
    }
    public static Bitmap Brand(int size) {
        var image = new Bitmap(size,size);
        using(var g=Graphics.FromImage(image)) {
            g.SmoothingMode=SmoothingMode.AntiAlias;
            using(var brush=new SolidBrush(SgColors.White)) g.FillEllipse(brush,0,0,size-1,size-1);
            using(var pen=new Pen(SgColors.Red, Math.Max(1, size / 24f))) g.DrawEllipse(pen, 2, 2, size-5, size-5);
            using(var symbol=Draw("shield",SgColors.Red,(int)(size*.62))) g.DrawImage(symbol,(int)(size*.19),(int)(size*.18));
        }
        return image;
    }
    public static void SaveIcon(string path) {
        using(var bitmap=Brand(64)) using(var png=new MemoryStream()) {
            bitmap.Save(png,System.Drawing.Imaging.ImageFormat.Png);
            using(var writer=new BinaryWriter(File.Create(path))) {
                writer.Write((short)0); writer.Write((short)1); writer.Write((short)1);
                writer.Write((byte)64); writer.Write((byte)64); writer.Write((short)0);
                writer.Write((short)1); writer.Write((short)32); writer.Write((int)png.Length); writer.Write(22); writer.Write(png.ToArray());
            }
        }
    }
}


