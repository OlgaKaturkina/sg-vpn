using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;

internal static class SgColors
{
    // Singapore Flag Red & Accent tokens (WCAG AA >= 4.5:1 with white text)
    internal static readonly Color FlagRed = Color.FromArgb(224, 36, 54);
    internal static readonly Color Red = Color.FromArgb(201, 29, 46);
    internal static readonly Color RedHover = Color.FromArgb(182, 24, 40);
    internal static readonly Color RedPressed = Color.FromArgb(158, 19, 34);
    internal static readonly Color RedStroke = Color.FromArgb(148, 17, 30);
    internal static readonly Color RedTint = Color.FromArgb(253, 242, 243);
    internal static readonly Color RedSoftBorder = Color.FromArgb(241, 196, 201);

    // Windows 11 Light Mica & White surfaces
    internal static readonly Color White = Color.White;
    internal static readonly Color Canvas = Color.FromArgb(243, 243, 245);
    internal static readonly Color Paper = Canvas;
    internal static readonly Color SurfaceHover = Color.FromArgb(249, 249, 251);
    internal static readonly Color SurfacePressed = Color.FromArgb(241, 241, 244);
    internal static readonly Color SubtleHover = Color.FromArgb(234, 234, 238);
    internal static readonly Color SubtlePressed = Color.FromArgb(225, 225, 230);
    internal static readonly Color FooterBar = Color.FromArgb(236, 236, 240);
    internal static readonly Color Disabled = Color.FromArgb(245, 245, 247);

    // Ink & Borders
    internal static readonly Color Ink = Color.FromArgb(26, 26, 28);
    internal static readonly Color Muted = Color.FromArgb(94, 94, 102);
    internal static readonly Color DisabledInk = Color.FromArgb(158, 158, 166);
    internal static readonly Color OnRed = Color.FromArgb(255, 245, 246);
    internal static readonly Color CardBorder = Color.FromArgb(226, 226, 231);
    internal static readonly Color Border = Color.FromArgb(216, 216, 222);
    internal static readonly Color ControlBottomStroke = Color.FromArgb(196, 196, 204);
    internal static readonly Color InputBottomRest = Color.FromArgb(138, 138, 148);
    internal static readonly Color Rule = Color.FromArgb(232, 232, 237);
    internal static readonly Color WindowBorder = Color.FromArgb(214, 214, 220);

    // Semantic Win11 status tokens
    internal static readonly Color SuccessFill = Color.FromArgb(223, 246, 221);
    internal static readonly Color SuccessBorder = Color.FromArgb(167, 223, 162);
    internal static readonly Color SuccessInk = Color.FromArgb(15, 123, 15);

    internal static readonly Color ErrorFill = Color.FromArgb(253, 231, 233);
    internal static readonly Color ErrorBorder = Color.FromArgb(241, 178, 183);
    internal static readonly Color ErrorInk = Color.FromArgb(196, 43, 28);

    internal static readonly Color CautionFill = Color.FromArgb(255, 244, 206);
    internal static readonly Color CautionBorder = Color.FromArgb(238, 211, 124);
    internal static readonly Color CautionInk = Color.FromArgb(138, 83, 0);

    internal static readonly Color NeutralFill = Color.FromArgb(236, 236, 240);
    internal static readonly Color NeutralBorder = Color.FromArgb(218, 218, 224);
    internal static readonly Color NeutralInk = Color.FromArgb(92, 92, 100);
}

internal static class SgFonts
{
    private static readonly string SemiboldFamily;
    private static readonly bool HasSemibold;
    private static readonly object FontGate = new object();
    private static readonly Dictionary<string, Font> FontCache = new Dictionary<string, Font>(StringComparer.Ordinal);

    static SgFonts()
    {
        string semibold = "Segoe UI";
        bool found = false;
        try
        {
            using (var collection = new InstalledFontCollection())
            {
                FontFamily[] families = collection.Families;
                for (int i = 0; i < families.Length; i++)
                {
                    if (string.Equals(families[i].Name, "Segoe UI Semibold", StringComparison.OrdinalIgnoreCase))
                    {
                        semibold = families[i].Name;
                        found = true;
                        break;
                    }
                }
            }
        }
        catch (Exception)
        {
        }
        SemiboldFamily = semibold;
        HasSemibold = found;
    }

    private static Font GetCached(string family, float size, FontStyle style)
    {
        string key = family + "|" + size.ToString(System.Globalization.CultureInfo.InvariantCulture) + "|" + (int)style;
        lock (FontGate)
        {
            Font font;
            if (!FontCache.TryGetValue(key, out font))
            {
                font = new Font(family, size, style);
                FontCache[key] = font;
            }
            return font;
        }
    }

    internal static Font Display(float size, FontStyle style = FontStyle.Bold)
    {
        return GetCached("Segoe UI", size, style);
    }

    internal static Font Semibold(float size)
    {
        return GetCached(SemiboldFamily, size, HasSemibold ? FontStyle.Regular : FontStyle.Bold);
    }

    internal static Font Text(float size, FontStyle style = FontStyle.Regular)
    {
        return GetCached("Segoe UI", size, style);
    }

    internal static Font Mono(float size, FontStyle style = FontStyle.Regular)
    {
        return GetCached("Consolas", size, style);
    }
}

internal static class Win11Chrome
{
    private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    private const int DWMWA_BORDER_COLOR = 34;
    private const int DWMWA_CAPTION_COLOR = 35;
    private const int DWMWA_TEXT_COLOR = 36;
    private const int DWMWCP_ROUND = 2;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    internal static void Apply(Form form)
    {
        if (form == null) return;
        form.HandleCreated += delegate
        {
            ApplyToHandle(form.Handle);
        };
        if (form.IsHandleCreated) ApplyToHandle(form.Handle);
    }

    private static void ApplyToHandle(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return;
        try
        {
            int corner = DWMWCP_ROUND;
            DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref corner, sizeof(int));
            int border = ToColorRef(SgColors.WindowBorder);
            DwmSetWindowAttribute(hwnd, DWMWA_BORDER_COLOR, ref border, sizeof(int));
            int caption = ToColorRef(SgColors.Canvas);
            DwmSetWindowAttribute(hwnd, DWMWA_CAPTION_COLOR, ref caption, sizeof(int));
            int text = ToColorRef(SgColors.Ink);
            DwmSetWindowAttribute(hwnd, DWMWA_TEXT_COLOR, ref text, sizeof(int));
        }
        catch (Exception)
        {
        }
    }

    private static int ToColorRef(Color color)
    {
        return color.R | (color.G << 8) | (color.B << 16);
    }
}

internal static class SgPaint
{
    internal static GraphicsPath RoundedRect(RectangleF rect, float radius)
    {
        var path = new GraphicsPath();
        if (radius <= 0.5f)
        {
            path.AddRectangle(rect);
            return path;
        }
        float d = Math.Min(radius * 2f, Math.Min(rect.Width, rect.Height));
        if (d <= 0.5f)
        {
            path.AddRectangle(rect);
            return path;
        }
        path.AddArc(rect.X, rect.Y, d, d, 180f, 90f);
        path.AddArc(rect.Right - d, rect.Y, d, d, 270f, 90f);
        path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0f, 90f);
        path.AddArc(rect.X, rect.Bottom - d, d, d, 90f, 90f);
        path.CloseFigure();
        return path;
    }

    internal static void DrawCard(Graphics g, Rectangle bounds, int radius)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var shadowRect = new RectangleF(bounds.X, bounds.Y + 1f, bounds.Width - 1f, bounds.Height - 1f);
        using (var shadowPath = RoundedRect(shadowRect, radius))
        using (var shadowPen = new Pen(Color.FromArgb(14, 0, 0, 0), 1f))
        {
            g.DrawPath(shadowPen, shadowPath);
        }

        var rect = new RectangleF(bounds.X, bounds.Y, bounds.Width - 1f, bounds.Height - 1f);
        using (var path = RoundedRect(rect, radius))
        using (var fill = new SolidBrush(SgColors.White))
        using (var border = new Pen(SgColors.CardBorder, 1f))
        {
            g.FillPath(fill, path);
            g.DrawPath(border, path);
        }
    }

    internal static void DrawSingaporeTopBar(Graphics g, Rectangle cardBounds, int radius)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var rect = new RectangleF(cardBounds.X + 0.5f, cardBounds.Y + 0.5f, cardBounds.Width - 2f, cardBounds.Height - 2f);
        using (var clipPath = RoundedRect(rect, Math.Max(1f, radius - 0.5f)))
        using (var stripeBrush = new SolidBrush(SgColors.FlagRed))
        {
            GraphicsState state = g.Save();
            g.SetClip(clipPath, CombineMode.Intersect);
            g.FillRectangle(stripeBrush, cardBounds.X, cardBounds.Y, cardBounds.Width, 3);
            g.Restore(state);
        }
    }

    internal static void DrawInputFrame(Graphics g, Rectangle bounds, bool focused, bool enabled)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var rect = new RectangleF(bounds.X, bounds.Y, bounds.Width - 1f, bounds.Height - 1f);
        using (var path = RoundedRect(rect, 5f))
        using (var fill = new SolidBrush(enabled ? SgColors.White : SgColors.Disabled))
        using (var border = new Pen(SgColors.Border, 1f))
        {
            g.FillPath(fill, path);
            g.DrawPath(border, path);
            if (enabled)
            {
                GraphicsState state = g.Save();
                g.SetClip(path, CombineMode.Intersect);
                int lineHeight = focused ? 2 : 1;
                Color lineColor = focused ? SgColors.Red : SgColors.InputBottomRest;
                using (var bottom = new SolidBrush(lineColor))
                {
                    g.FillRectangle(bottom, bounds.X, bounds.Bottom - lineHeight, bounds.Width, lineHeight);
                }
                g.Restore(state);
            }
        }
    }

    internal static void DrawStatusPill(Graphics g, Rectangle bounds, string text, Color fill, Color border, Color ink, Font font)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var rect = new RectangleF(bounds.X, bounds.Y, bounds.Width - 1f, bounds.Height - 1f);
        float radius = (bounds.Height - 1f) / 2f;
        using (var path = RoundedRect(rect, radius))
        using (var fillBrush = new SolidBrush(fill))
        using (var borderPen = new Pen(border, 1f))
        {
            g.FillPath(fillBrush, path);
            g.DrawPath(borderPen, path);
        }

        const int dotSize = 7;
        Size textSize = TextRenderer.MeasureText(g, text, font, new Size(bounds.Width, bounds.Height), TextFormatFlags.NoPadding);
        int totalWidth = dotSize + 8 + textSize.Width;
        int startX = bounds.X + Math.Max(10, (bounds.Width - totalWidth) / 2);
        int dotY = bounds.Y + (bounds.Height - dotSize) / 2;
        using (var dotBrush = new SolidBrush(ink))
        {
            g.FillEllipse(dotBrush, startX, dotY, dotSize, dotSize);
        }
        var textRect = new Rectangle(startX + dotSize + 8, bounds.Y, bounds.Right - (startX + dotSize + 8) - 8, bounds.Height);
        TextRenderer.DrawText(g, text, font, textRect, ink, fill, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
    }

    internal static void DrawFooterBar(Graphics g, Rectangle clientRect, int footerHeight)
    {
        int top = clientRect.Bottom - footerHeight;
        using (var fill = new SolidBrush(SgColors.FooterBar))
        using (var rule = new Pen(SgColors.Rule, 1f))
        {
            g.FillRectangle(fill, clientRect.X, top, clientRect.Width, footerHeight);
            g.DrawLine(rule, clientRect.X, top, clientRect.Right, top);
        }
    }
}

internal sealed class DoubleBufferedPanel : Panel
{
    internal DoubleBufferedPanel()
    {
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.ResizeRedraw, true);
        UpdateStyles();
    }
}

internal enum ButtonVariant
{
    Standard,
    Accent,
    Subtle,
    ActionRow
}

public sealed class SoftButton : Button
{
    private bool hover;
    private bool pressed;
    private ButtonVariant variant = ButtonVariant.Standard;
    private string symbolKind;
    private bool showChevron;
    private int cornerRadius = 6;
    private Color backdropColor = Color.Empty;

    internal ButtonVariant Variant
    {
        get { return variant; }
        set { variant = value; Invalidate(); }
    }

    internal string SymbolKind
    {
        get { return symbolKind; }
        set { symbolKind = value; Invalidate(); }
    }

    internal bool ShowChevron
    {
        get { return showChevron; }
        set { showChevron = value; Invalidate(); }
    }

    internal int CornerRadius
    {
        get { return cornerRadius; }
        set { cornerRadius = value; Invalidate(); }
    }

    internal Color BackdropColor
    {
        get { return backdropColor; }
        set { backdropColor = value; Invalidate(); }
    }

    public SoftButton()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        FlatStyle = FlatStyle.Flat;
        UseVisualStyleBackColor = false;
        FlatAppearance.BorderSize = 0;
        Cursor = Cursors.Hand;
    }

    protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { hover = false; pressed = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Left) { pressed = true; Invalidate(); } base.OnMouseDown(e); }
    protected override void OnMouseUp(MouseEventArgs e) { pressed = false; Invalidate(); base.OnMouseUp(e); }
    protected override void OnEnabledChanged(EventArgs e) { if (!Enabled) { hover = false; pressed = false; } Cursor = Enabled ? Cursors.Hand : Cursors.Default; Invalidate(); base.OnEnabledChanged(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        Color parentBack = !backdropColor.IsEmpty ? backdropColor : (Parent == null ? SgColors.Canvas : Parent.BackColor);
        g.Clear(parentBack);

        Color fill;
        Color ink;
        Color border = Color.Transparent;
        Color bottomStroke = Color.Transparent;
        Color glyphColor;
        int radius = variant == ButtonVariant.ActionRow ? 8 : cornerRadius;

        if (!Enabled)
        {
            fill = variant == ButtonVariant.Subtle ? parentBack : SgColors.Disabled;
            ink = SgColors.DisabledInk;
            border = variant == ButtonVariant.Subtle ? Color.Transparent : SgColors.Rule;
            glyphColor = SgColors.DisabledInk;
        }
        else if (variant == ButtonVariant.Accent)
        {
            fill = pressed ? SgColors.RedPressed : hover ? SgColors.RedHover : SgColors.Red;
            ink = SgColors.White;
            border = SgColors.RedStroke;
            bottomStroke = SgColors.RedStroke;
            glyphColor = SgColors.White;
        }
        else if (variant == ButtonVariant.Subtle)
        {
            fill = pressed ? SgColors.SubtlePressed : hover ? SgColors.SubtleHover : parentBack;
            ink = hover || pressed ? SgColors.Ink : SgColors.Muted;
            glyphColor = ink;
        }
        else
        {
            fill = pressed ? SgColors.SurfacePressed : hover ? SgColors.SurfaceHover : SgColors.White;
            ink = SgColors.Ink;
            border = SgColors.Border;
            bottomStroke = SgColors.ControlBottomStroke;
            glyphColor = variant == ButtonVariant.ActionRow ? SgColors.Red : SgColors.Ink;
        }

        var rect = new RectangleF(0.5f, 0.5f, Width - 2f, Height - 2f);
        using (var path = SgPaint.RoundedRect(rect, radius))
        {
            using (var brush = new SolidBrush(fill)) g.FillPath(brush, path);
            if (border != Color.Transparent)
            {
                using (var pen = new Pen(border, 1f)) g.DrawPath(pen, path);
            }
            if (bottomStroke != Color.Transparent && !pressed)
            {
                GraphicsState state = g.Save();
                g.SetClip(path, CombineMode.Intersect);
                using (var bottomPen = new Pen(bottomStroke, 1f))
                {
                    g.DrawLine(bottomPen, 1, Height - 1, Width - 2, Height - 1);
                }
                g.Restore(state);
            }
        }

        bool hasGlyph = !string.IsNullOrEmpty(symbolKind) || Image != null;
        int glyphSize = variant == ButtonVariant.ActionRow ? 18 : 16;

        if (variant == ButtonVariant.ActionRow)
        {
            int textLeft = 16;
            if (hasGlyph)
            {
                var glyphBounds = new RectangleF(16, (Height - glyphSize) / 2f, glyphSize, glyphSize);
                DrawButtonGlyph(g, glyphColor, glyphBounds, fill);
                textLeft = 16 + glyphSize + 12;
            }
            int rightReserve = showChevron ? 34 : 16;
            var textRect = new Rectangle(textLeft, 0, Math.Max(10, Width - textLeft - rightReserve), Height);
            TextRenderer.DrawText(g, Text, Font, textRect, ink, fill, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            if (showChevron)
            {
                float cx = Width - 20f;
                float cy = Height / 2f;
                using (var chevPen = new Pen(Enabled ? SgColors.Muted : SgColors.DisabledInk, 1.5f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                {
                    g.DrawLines(chevPen, new[] { new PointF(cx - 2.5f, cy - 4.5f), new PointF(cx + 2.5f, cy), new PointF(cx - 2.5f, cy + 4.5f) });
                }
            }
        }
        else
        {
            if (hasGlyph)
            {
                Size textSize = TextRenderer.MeasureText(g, Text, Font, new Size(Width, Height), TextFormatFlags.NoPadding);
                int totalWidth = glyphSize + 8 + textSize.Width;
                int startX = Math.Max(10, (Width - totalWidth) / 2);
                var glyphBounds = new RectangleF(startX, (Height - glyphSize) / 2f, glyphSize, glyphSize);
                DrawButtonGlyph(g, glyphColor, glyphBounds, fill);
                int textX = startX + glyphSize + 8;
                var textRect = new Rectangle(textX, 0, Math.Max(10, Width - textX - 8), Height);
                TextRenderer.DrawText(g, Text, Font, textRect, ink, fill, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            }
            else
            {
                var textRect = new Rectangle(8, 0, Math.Max(10, Width - 16), Height);
                TextRenderer.DrawText(g, Text, Font, textRect, ink, fill, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            }
        }

        if (Focused && ShowFocusCues)
        {
            var focusRect = new RectangleF(3.5f, 3.5f, Width - 8f, Height - 8f);
            using (var focusPath = SgPaint.RoundedRect(focusRect, Math.Max(2, radius - 2)))
            using (var focusPen = new Pen(variant == ButtonVariant.Accent ? SgColors.White : SgColors.Ink, 1f))
            {
                focusPen.DashStyle = DashStyle.Dot;
                g.DrawPath(focusPen, focusPath);
            }
        }
    }

    private void DrawButtonGlyph(Graphics g, Color color, RectangleF bounds, Color fill)
    {
        if (!string.IsNullOrEmpty(symbolKind))
        {
            Symbols.DrawGlyph(g, symbolKind, color, bounds);
        }
        else if (Image != null)
        {
            if (Enabled) g.DrawImage(Image, bounds.X, bounds.Y, bounds.Width, bounds.Height);
            else ControlPaint.DrawImageDisabled(g, Image, (int)bounds.X, (int)bounds.Y, fill);
        }
    }
}

internal sealed class FluentComboBox : ComboBox
{
    private const int WM_PAINT = 0x000F;
    private const int WM_ERASEBKGND = 0x0014;
    private bool hover;
    private Color backdropColor = Color.Empty;

    internal Color BackdropColor
    {
        get { return backdropColor; }
        set { backdropColor = value; Invalidate(); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PAINTSTRUCT
    {
        public IntPtr hdc;
        public int fErase;
        public RECT rcPaint;
        public int fRestore;
        public int fIncUpdate;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)]
        public byte[] rgbReserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr BeginPaint(IntPtr hWnd, out PAINTSTRUCT lpPaint);

    [DllImport("user32.dll")]
    private static extern bool EndPaint(IntPtr hWnd, ref PAINTSTRUCT lpPaint);

    internal FluentComboBox()
    {
        DropDownStyle = ComboBoxStyle.DropDownList;
        DrawMode = DrawMode.OwnerDrawFixed;
        FlatStyle = FlatStyle.Flat;
        ItemHeight = 24;
        BackColor = SgColors.White;
        ForeColor = SgColors.Ink;
        Cursor = Cursors.Hand;
    }

    protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
    protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
    protected override void OnSelectedIndexChanged(EventArgs e) { Invalidate(); base.OnSelectedIndexChanged(e); }
    protected override void OnEnabledChanged(EventArgs e) { Cursor = Enabled ? Cursors.Hand : Cursors.Default; Invalidate(); base.OnEnabledChanged(e); }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WM_ERASEBKGND && DropDownStyle == ComboBoxStyle.DropDownList)
        {
            m.Result = (IntPtr)1;
            return;
        }
        if (m.Msg == WM_PAINT && DropDownStyle == ComboBoxStyle.DropDownList)
        {
            PAINTSTRUCT ps;
            IntPtr hdc = BeginPaint(Handle, out ps);
            if (hdc != IntPtr.Zero)
            {
                try
                {
                    if (Width > 0 && Height > 0)
                    {
                        using (var buffer = new Bitmap(Width, Height, PixelFormat.Format24bppRgb))
                        using (var g = Graphics.FromImage(buffer))
                        using (var target = Graphics.FromHdc(hdc))
                        {
                            PaintChrome(g);
                            target.DrawImageUnscaled(buffer, 0, 0);
                        }
                    }
                }
                finally
                {
                    EndPaint(Handle, ref ps);
                }
            }
            m.Result = IntPtr.Zero;
            return;
        }
        base.WndProc(ref m);
    }

    private void PaintChrome(Graphics g)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        Color parentBack = !backdropColor.IsEmpty ? backdropColor : (Parent == null ? SgColors.White : Parent.BackColor);
        g.Clear(parentBack);

        Color fill = !Enabled ? SgColors.Disabled : (hover || DroppedDown) ? SgColors.SurfaceHover : SgColors.White;
        Color border = Focused || DroppedDown ? SgColors.Red : SgColors.Border;
        Color ink = Enabled ? SgColors.Ink : SgColors.DisabledInk;

        var rect = new RectangleF(0.5f, 0.5f, Width - 2f, Height - 2f);
        using (var path = SgPaint.RoundedRect(rect, 6f))
        using (var brush = new SolidBrush(fill))
        using (var pen = new Pen(border, 1f))
        {
            g.FillPath(brush, path);
            g.DrawPath(pen, path);
            if (Enabled && !Focused && !DroppedDown)
            {
                GraphicsState state = g.Save();
                g.SetClip(path, CombineMode.Intersect);
                using (var bottomPen = new Pen(SgColors.ControlBottomStroke, 1f))
                {
                    g.DrawLine(bottomPen, 1, Height - 1, Width - 2, Height - 1);
                }
                g.Restore(state);
            }
        }

        string text = SelectedIndex >= 0 && SelectedIndex < Items.Count ? GetItemText(Items[SelectedIndex]) : string.Empty;
        var textRect = new Rectangle(11, 0, Math.Max(10, Width - 38), Height);
        TextRenderer.DrawText(g, text, Font, textRect, ink, fill, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);

        float cx = Width - 16f;
        float cy = Height / 2f;
        using (var chevPen = new Pen(Enabled ? SgColors.Muted : SgColors.DisabledInk, 1.5f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
        {
            g.DrawLines(chevPen, new[] { new PointF(cx - 4f, cy - 2f), new PointF(cx, cy + 2.5f), new PointF(cx + 4f, cy - 2f) });
        }
    }

    protected override void OnDrawItem(DrawItemEventArgs e)
    {
        if (e.Index < 0 || e.Index >= Items.Count) return;
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        bool isComboEdit = (e.State & DrawItemState.ComboBoxEdit) == DrawItemState.ComboBoxEdit;
        if (isComboEdit)
        {
            Color editBg = !Enabled ? SgColors.Disabled : (hover || DroppedDown) ? SgColors.SurfaceHover : SgColors.White;
            Color editInk = Enabled ? SgColors.Ink : SgColors.DisabledInk;
            using (var brush = new SolidBrush(editBg))
            {
                g.FillRectangle(brush, e.Bounds);
            }
            string editText = GetItemText(Items[e.Index]);
            var editRect = new Rectangle(e.Bounds.X + 7, e.Bounds.Y, Math.Max(10, e.Bounds.Width - 10), e.Bounds.Height);
            TextRenderer.DrawText(g, editText, Font, editRect, editInk, editBg, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            return;
        }

        bool selected = (e.State & DrawItemState.Selected) == DrawItemState.Selected;
        bool current = e.Index == SelectedIndex;
        Color bg = selected ? SgColors.RedTint : SgColors.White;
        using (var brush = new SolidBrush(bg))
        {
            g.FillRectangle(brush, e.Bounds);
        }
        if (current)
        {
            using (var pill = new SolidBrush(SgColors.Red))
            {
                g.FillRectangle(pill, e.Bounds.X + 3, e.Bounds.Y + 5, 3, Math.Max(8, e.Bounds.Height - 10));
            }
        }
        string label = GetItemText(Items[e.Index]);
        var textRect = new Rectangle(e.Bounds.X + 12, e.Bounds.Y, Math.Max(10, e.Bounds.Width - 18), e.Bounds.Height);
        TextRenderer.DrawText(g, label, Font, textRect, SgColors.Ink, bg, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
    }
}

internal sealed class Win11MenuRenderer : ToolStripProfessionalRenderer
{
    internal Win11MenuRenderer() : base(new Win11ColorTable()) { }

    protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
    {
        var rect = new Rectangle(4, 2, e.Item.Width - 8, e.Item.Height - 4);
        Color fill = e.Item.Selected ? SgColors.RedTint : SgColors.White;
        using (var path = SgPaint.RoundedRect(rect, 4f))
        using (var brush = new SolidBrush(fill))
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            e.Graphics.FillPath(brush, path);
        }
    }

    private sealed class Win11ColorTable : ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground { get { return SgColors.White; } }
        public override Color MenuBorder { get { return SgColors.CardBorder; } }
        public override Color ImageMarginGradientBegin { get { return SgColors.White; } }
        public override Color ImageMarginGradientMiddle { get { return SgColors.White; } }
        public override Color ImageMarginGradientEnd { get { return SgColors.White; } }
    }
}

internal static class Symbols
{
    public static void DrawGlyph(Graphics g, string kind, Color color, RectangleF bounds)
    {
        if (string.IsNullOrEmpty(kind)) return;
        GraphicsState state = g.Save();
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TranslateTransform(bounds.X, bounds.Y);
        g.ScaleTransform(bounds.Width / 24f, bounds.Height / 24f);
        using (var p = new Pen(color, 1.55f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
        {
            switch (kind)
            {
                case "code":
                    g.DrawLines(p, new[] { new PointF(7, 6), new PointF(2, 12), new PointF(7, 18) });
                    g.DrawLines(p, new[] { new PointF(17, 6), new PointF(22, 12), new PointF(17, 18) });
                    g.DrawLine(p, 14, 3, 10, 21);
                    break;
                case "plus":
                    g.DrawLine(p, 12, 4, 12, 20);
                    g.DrawLine(p, 4, 12, 20, 12);
                    break;
                case "power":
                    g.DrawArc(p, 4, 4, 16, 16, -50, 280);
                    g.DrawLine(p, 12, 2.5f, 12, 11);
                    break;
                case "file":
                    g.DrawLines(p, new[] { new PointF(14, 2.5f), new PointF(5, 2.5f), new PointF(5, 21.5f), new PointF(19, 21.5f), new PointF(19, 7.5f), new PointF(14, 2.5f), new PointF(14, 7.5f), new PointF(19, 7.5f) });
                    g.DrawLine(p, 8.5f, 13, 15.5f, 13);
                    g.DrawLine(p, 8.5f, 17, 15.5f, 17);
                    break;
                case "settings":
                    for (int y = 6; y <= 18; y += 6) g.DrawLine(p, 3, y, 21, y);
                    g.DrawEllipse(p, 7, 3.5f, 5, 5);
                    g.DrawEllipse(p, 13, 9.5f, 5, 5);
                    g.DrawEllipse(p, 6, 15.5f, 5, 5);
                    break;
                case "gear":
                    var teeth = new PointF[32];
                    for (int i = 0; i < teeth.Length; i++)
                    {
                        double angle = i * Math.PI / 16;
                        float radius = i % 4 == 1 || i % 4 == 2 ? 10f : 7.5f;
                        teeth[i] = new PointF(12 + radius * (float)Math.Cos(angle), 12 + radius * (float)Math.Sin(angle));
                    }
                    g.DrawPolygon(p, teeth);
                    g.DrawEllipse(p, 9, 9, 6, 6);
                    break;
                case "key":
                    g.DrawEllipse(p, 3, 8, 8, 8);
                    g.DrawLine(p, 11, 12, 21, 12);
                    g.DrawLine(p, 17.5f, 12, 17.5f, 16);
                    g.DrawLine(p, 21, 12, 21, 15);
                    break;
                case "port":
                    g.DrawRectangle(p, 5, 7, 14, 10);
                    g.DrawLine(p, 9, 3, 9, 7);
                    g.DrawLine(p, 15, 3, 15, 7);
                    g.DrawLine(p, 12, 17, 12, 21.5f);
                    break;
                case "route":
                    g.DrawLine(p, 7, 5, 17, 5);
                    g.DrawLine(p, 7, 19, 17, 19);
                    g.DrawBezier(p, 17, 5, 22, 5, 22, 12, 17, 12);
                    g.DrawBezier(p, 17, 12, 2, 10, 2, 19, 7, 19);
                    g.DrawEllipse(p, 2.5f, 2.5f, 5, 5);
                    g.DrawLines(p, new[] { new PointF(14, 16), new PointF(18, 19), new PointF(14, 22) });
                    break;
                case "save":
                    g.DrawPolygon(p, new[] { new PointF(3, 3), new PointF(17.5f, 3), new PointF(21, 6.5f), new PointF(21, 21), new PointF(3, 21) });
                    g.DrawRectangle(p, 7, 3, 9, 6);
                    g.DrawRectangle(p, 7, 14, 10, 7);
                    break;
                case "unlock":
                    g.DrawRectangle(p, 4.5f, 11, 15, 10.5f);
                    g.DrawArc(p, 7.5f, 2.5f, 9, 11, 180, 195);
                    g.DrawLine(p, 12, 15, 12, 18);
                    break;
                case "network":
                    g.DrawEllipse(p, 2.5f, 2.5f, 19, 19);
                    g.DrawEllipse(p, 7.5f, 2.5f, 9, 19);
                    g.DrawLine(p, 3.5f, 8.5f, 20.5f, 8.5f);
                    g.DrawLine(p, 3.5f, 15.5f, 20.5f, 15.5f);
                    break;
                case "browser":
                    g.DrawRectangle(p, 3, 4, 18, 16);
                    g.DrawLine(p, 3, 9, 21, 9);
                    g.DrawLine(p, 6, 6.5f, 6.5f, 6.5f);
                    g.DrawLine(p, 9.5f, 6.5f, 10, 6.5f);
                    break;
                case "sites":
                    g.DrawLine(p, 4, 6, 20, 6);
                    g.DrawLine(p, 4, 12, 15, 12);
                    g.DrawLine(p, 4, 18, 12, 18);
                    g.DrawEllipse(p, 15, 13.5f, 6.5f, 6.5f);
                    break;
                case "refresh":
                    g.DrawArc(p, 4, 4, 16, 16, 25, 290);
                    g.DrawLines(p, new[] { new PointF(16, 4), new PointF(20, 4.5f), new PointF(19, 8.5f) });
                    break;
                case "update":
                    g.DrawLine(p, 12, 3.5f, 12, 15);
                    g.DrawLines(p, new[] { new PointF(7.5f, 11), new PointF(12, 15.5f), new PointF(16.5f, 11) });
                    g.DrawArc(p, 4, 4, 16, 16, 20, 140);
                    break;
                case "activity":
                    g.DrawLines(p, new[] { new PointF(2.5f, 12), new PointF(7, 12), new PointF(9.5f, 5), new PointF(14.5f, 19), new PointF(17, 12), new PointF(21.5f, 12) });
                    break;
                case "close":
                    g.DrawLine(p, 6, 6, 18, 18);
                    g.DrawLine(p, 18, 6, 6, 18);
                    break;
                case "import":
                    g.DrawLine(p, 12, 3.5f, 12, 15);
                    g.DrawLines(p, new[] { new PointF(7.5f, 11), new PointF(12, 15.5f), new PointF(16.5f, 11) });
                    g.DrawLines(p, new[] { new PointF(4, 16.5f), new PointF(4, 20.5f), new PointF(20, 20.5f), new PointF(20, 16.5f) });
                    break;
                case "shield":
                    g.DrawLines(p, new[] { new PointF(12, 2.5f), new PointF(20.5f, 6), new PointF(19.5f, 13.5f), new PointF(16.5f, 18.5f), new PointF(12, 21.5f), new PointF(7.5f, 18.5f), new PointF(4.5f, 13.5f), new PointF(3.5f, 6), new PointF(12, 2.5f) });
                    g.DrawLines(p, new[] { new PointF(8.5f, 12), new PointF(11, 14.5f), new PointF(16, 9.5f) });
                    break;
            }
        }
        g.Restore(state);
    }

    public static Bitmap Draw(string kind, Color color, int size)
    {
        var image = new Bitmap(size, size);
        using (var g = Graphics.FromImage(image))
        {
            DrawGlyph(g, kind, color, new RectangleF(0, 0, size, size));
        }
        return image;
    }

    public static Bitmap Brand(int size)
    {
        var image = new Bitmap(size, size);
        using (var g = Graphics.FromImage(image))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float s = size;
            float radius = s * 0.22f;
            var outer = new RectangleF(0.5f, 0.5f, s - 1f, s - 1f);
            float splitY = s * 0.52f;

            using (var clip = SgPaint.RoundedRect(outer, radius))
            {
                GraphicsState state = g.Save();
                g.SetClip(clip, CombineMode.Intersect);

                using (var redBrush = new SolidBrush(SgColors.FlagRed))
                {
                    g.FillRectangle(redBrush, 0, 0, s, splitY);
                }

                using (var whiteBrush = new SolidBrush(SgColors.White))
                {
                    g.FillRectangle(whiteBrush, 0, splitY, s, s - splitY);
                }

                using (var whiteBrush = new SolidBrush(SgColors.White))
                using (var redBrush = new SolidBrush(SgColors.FlagRed))
                {
                    float moonD = s * 0.28f;
                    float moonX = s * 0.16f;
                    float moonY = s * 0.12f;
                    g.FillEllipse(whiteBrush, moonX, moonY, moonD, moonD);
                    g.FillEllipse(redBrush, moonX + moonD * 0.28f, moonY, moonD, moonD);

                    float cx = s * 0.48f;
                    float cy = s * 0.26f;
                    float ring = s * 0.115f;
                    float starR = Math.Max(1.2f, s * 0.036f);
                    if (size >= 28)
                    {
                        for (int i = 0; i < 5; i++)
                        {
                            double angle = -Math.PI / 2.0 + i * (2.0 * Math.PI / 5.0);
                            float sx = cx + (float)(Math.Cos(angle) * ring);
                            float sy = cy + (float)(Math.Sin(angle) * ring);
                            DrawStar(g, whiteBrush, sx, sy, starR);
                        }
                    }
                    else
                    {
                        DrawStar(g, whiteBrush, cx, cy - ring * 0.65f, starR);
                        DrawStar(g, whiteBrush, cx - ring * 0.7f, cy + ring * 0.45f, starR);
                        DrawStar(g, whiteBrush, cx + ring * 0.7f, cy + ring * 0.45f, starR);
                    }
                }

                float shieldSize = s * 0.34f;
                float shieldX = (s - shieldSize) / 2f;
                float shieldY = splitY + (s - splitY - shieldSize) / 2f;
                DrawGlyph(g, "shield", SgColors.FlagRed, new RectangleF(shieldX, shieldY, shieldSize, shieldSize));

                g.Restore(state);
            }

            using (var borderPath = SgPaint.RoundedRect(outer, radius))
            using (var borderPen = new Pen(Color.FromArgb(38, 26, 26, 28), Math.Max(1f, s / 48f)))
            {
                g.DrawPath(borderPen, borderPath);
            }
        }
        return image;
    }

    private static void DrawStar(Graphics g, Brush brush, float cx, float cy, float outerRadius)
    {
        float innerRadius = outerRadius * 0.42f;
        var points = new PointF[10];
        for (int i = 0; i < 10; i++)
        {
            double angle = -Math.PI / 2.0 + i * (Math.PI / 5.0);
            float r = (i % 2 == 0) ? outerRadius : innerRadius;
            points[i] = new PointF(cx + (float)(Math.Cos(angle) * r), cy + (float)(Math.Sin(angle) * r));
        }
        g.FillPolygon(brush, points);
    }

    public static void SaveIcon(string path)
    {
        int[] sizes = new[] { 16, 32, 48, 64 };
        byte[][] frames = new byte[sizes.Length][];
        for (int i = 0; i < sizes.Length; i++)
        {
            using (var bitmap = Brand(sizes[i]))
            using (var png = new MemoryStream())
            {
                bitmap.Save(png, ImageFormat.Png);
                frames[i] = png.ToArray();
            }
        }

        using (var writer = new BinaryWriter(File.Create(path)))
        {
            writer.Write((short)0);
            writer.Write((short)1);
            writer.Write((short)sizes.Length);
            int offset = 6 + sizes.Length * 16;
            for (int i = 0; i < sizes.Length; i++)
            {
                byte dim = (byte)(sizes[i] >= 256 ? 0 : sizes[i]);
                writer.Write(dim);
                writer.Write(dim);
                writer.Write((byte)0);
                writer.Write((byte)0);
                writer.Write((short)1);
                writer.Write((short)32);
                writer.Write(frames[i].Length);
                writer.Write(offset);
                offset += frames[i].Length;
            }
            for (int i = 0; i < frames.Length; i++)
            {
                writer.Write(frames[i]);
            }
        }
    }
}
