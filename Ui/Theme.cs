using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Arise_RTM
{
    /// <summary>
    /// "Onyx" palette from the Overwatch internal menu: two floating near-black cards, hairline grey
    /// borders, soft grey fields, light text and a single indigo accent. Square-ish corners, no gradients.
    /// </summary>
    internal static class Theme
    {
        public static readonly Color Bg = Color.FromArgb(17, 17, 18);          // window   0.067
        public static readonly Color Panel = Color.FromArgb(22, 22, 24);       // panel    0.086
        public static readonly Color Tile = Color.FromArgb(28, 28, 30);        // field    0.110
        public static readonly Color TileHover = Color.FromArgb(41, 41, 45);   // field_hi 0.160
        public static readonly Color Input = Color.FromArgb(28, 28, 30);
        public static readonly Color Line = Color.FromArgb(32, 32, 35);        // border   0.125
        public static readonly Color LineStrong = Color.FromArgb(52, 52, 58);
        public static readonly Color Text = Color.FromArgb(240, 240, 244);
        public static readonly Color Muted = Color.FromArgb(125, 125, 135);    // dim      0.490
        // The accent keeps its old name (Yellow) so every panel follows it.
        public static readonly Color Yellow = Color.FromArgb(102, 97, 255);    // Onyx     0.400 0.380 1.000
        public static readonly Color YellowHover = Color.FromArgb(132, 128, 255);
        public static readonly Color OnAccent = Color.FromArgb(17, 17, 18);
        public static readonly Color Warn = Color.FromArgb(250, 196, 80);
        public static readonly Color Ok = Color.FromArgb(74, 214, 120);
        public static readonly Color Bad = Color.FromArgb(238, 84, 96);
        public static readonly Color Dimmer = Color.FromArgb(92, 92, 100);

        public static Color Mix(Color a, Color b, float t)
        {
            t = Math.Max(0f, Math.Min(1f, t));
            return Color.FromArgb((int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));
        }

        public static GraphicsPath Round(RectangleF r, float radius)
        {
            float d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
            GraphicsPath path = new GraphicsPath();
            if (d <= 0) { path.AddRectangle(r); return path; }
            path.AddArc(r.X, r.Y, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
        private static extern int SetWindowTheme(IntPtr hwnd, string subAppName, string subIdList);

        /// <summary>Dark scroll bars for list views and multi-line boxes.</summary>
        public static void DarkScroll(Control control)
        {
            Action set = () => { try { SetWindowTheme(control.Handle, "DarkMode_Explorer", null); } catch { } };
            if (control.IsHandleCreated) set(); else control.HandleCreated += (s, e) => set();
        }

        [DllImport("user32.dll")]
        private static extern bool ReleaseCapture();

        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        /// <summary>Starts a native window drag, used by the custom (borderless) header bar.</summary>
        public static void Drag(Form form)
        {
            if (form == null)
                return;

            ReleaseCapture();
            SendMessage(form.Handle, 0xA1, (IntPtr)0x2, IntPtr.Zero);   // WM_NCLBUTTONDOWN / HTCAPTION
        }

        public static readonly Font Body = new Font("Segoe UI", 8.25f);
        public static readonly Font Bold = new Font("Segoe UI", 8.25f, FontStyle.Bold);
        public static readonly Font Small = new Font("Segoe UI", 7.25f, FontStyle.Bold);
        public static readonly Font Mono = new Font("Consolas", 8f);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr SendMessage(IntPtr handle, int message, IntPtr wParam, string lParam);

        /// <summary>Greyed hint shown inside an empty single-line text box.</summary>
        public static void Cue(TextBox box, string text)
        {
            const int EM_SETCUEBANNER = 0x1501;
            if (box.IsHandleCreated)
                SendMessage(box.Handle, EM_SETCUEBANNER, IntPtr.Zero, text);
            else
                box.HandleCreated += (s, e) => SendMessage(box.Handle, EM_SETCUEBANNER, IntPtr.Zero, text);
        }

        public static void StyleButton(Button button, bool primary = false)
        {
            button.UseMnemonic = false;
            button.FlatStyle = FlatStyle.Flat;
            button.Font = primary ? Bold : Body;
            button.ForeColor = primary ? OnAccent : Text;
            button.BackColor = primary ? Yellow : Tile;
            button.FlatAppearance.BorderColor = primary ? Yellow : LineStrong;
            button.FlatAppearance.MouseOverBackColor = primary ? YellowHover : TileHover;
            button.FlatAppearance.MouseDownBackColor = Yellow;
            button.Cursor = Cursors.Hand;
        }

        public static void StyleToggle(RadioButton button)
        {
            button.Appearance = Appearance.Button;
            button.FlatStyle = FlatStyle.Flat;
            button.TextAlign = ContentAlignment.MiddleCenter;
            button.UseMnemonic = false;
            button.Cursor = Cursors.Hand;
            button.FlatAppearance.BorderColor = button.Checked ? Yellow : LineStrong;
            button.FlatAppearance.CheckedBackColor = Yellow;
            button.FlatAppearance.MouseOverBackColor = button.Checked ? Yellow : TileHover;
            button.Font = button.Checked ? Bold : Body;
            button.BackColor = button.Checked ? Yellow : Tile;
            button.ForeColor = button.Checked ? OnAccent : Text;
        }

        /// <summary>Themes every control below <paramref name="root"/> (Tag="primary": yellow button; Tag="keep": left alone).</summary>
        public static void Apply(Control root)
        {
            foreach (Control child in root.Controls)
            {
                if (Equals(child.Tag, "keep") || child is TileButton || child is ProgressStrip)
                    continue;

                if (child is Button button)
                    StyleButton(button, Equals(button.Tag, "primary"));
                else if (child is RadioButton radio)
                    StyleToggle(radio);
                else if (child is CheckBox check)
                {
                    check.ForeColor = Text;
                    check.FlatStyle = FlatStyle.Flat;
                    check.FlatAppearance.BorderColor = LineStrong;
                    check.FlatAppearance.CheckedBackColor = Yellow;
                    check.Cursor = Cursors.Hand;
                }
                else if (child is ComboBox combo)
                {
                    combo.FlatStyle = FlatStyle.Flat;
                    combo.BackColor = Input;
                    combo.ForeColor = Text;
                }
                else if (child is TextBox box)
                {
                    if (!box.ReadOnly || box.BackColor == SystemColors.Control)
                        box.BackColor = Input;

                    if (box.ForeColor == SystemColors.WindowText || box.ForeColor == SystemColors.ControlText)
                        box.ForeColor = Text;

                    box.BorderStyle = BorderStyle.FixedSingle;
                    if (box.Multiline) DarkScroll(box);
                }
                else if (child is ListView listView)
                {
                    listView.BackColor = Tile;
                    listView.ForeColor = Text;
                    DarkScroll(listView);
                }
                else if (child is Label label)
                {
                    if (label.ForeColor == SystemColors.ControlText)
                        label.ForeColor = Text;
                }
                else if (child is Section)
                    child.BackColor = Panel;
                else if (child is System.Windows.Forms.Panel)
                    child.BackColor = Equals(child.Tag, "card") ? Panel : Bg;

                if (!(child is ComboBox))
                    Apply(child);
            }
        }
    }

    /// <summary>Rounded tile with a smooth hover fade: text on the left (or centred), optional count and small badges on the right.</summary>
    internal sealed class TileButton : Button
    {
        private bool hover, pressed;
        private float t;                                   // hover blend 0..1
        private readonly Timer anim = new Timer { Interval = 15 };

        public string Detail { get; set; }
        public bool Flow { get; set; }
        public bool Globals { get; set; }
        public bool Primary { get; set; }

        /// <summary>Accent outline and text; fills with the accent on hover. For secondary actions.</summary>
        public bool Outline { get; set; }

        public bool Centered { get; set; }
        public bool Dimmed { get; set; }

        public TileButton()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.ResizeRedraw, true);
            Height = 22;
            Font = Theme.Body;
            Cursor = Cursors.Hand;
            Margin = new Padding(0);
            UseMnemonic = false;
            anim.Tick += (s, e) =>
            {
                float target = hover ? 1f : 0f;
                t += (target - t) * 0.34f;
                if (Math.Abs(target - t) < 0.02f) { t = target; anim.Stop(); }
                Invalidate();
            };
        }

        protected override void OnMouseEnter(EventArgs e) { hover = true; anim.Start(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; pressed = false; anim.Start(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { pressed = true; Invalidate(); base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { pressed = false; Invalidate(); base.OnMouseUp(e); }
        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
        protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(Parent != null ? Parent.BackColor : Theme.Bg);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            bool accent = Outline && Enabled;
            Color rest = Dimmed ? Theme.Bg : Theme.Tile;
            Color over = (Primary || accent) ? Theme.Yellow : Theme.TileHover;
            Color back = !Enabled ? Theme.Bg : Theme.Mix(rest, over, t);
            if (pressed && Enabled) back = Theme.Mix(back, Color.Black, 0.18f);

            RectangleF box = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            using (GraphicsPath path = Theme.Round(box, 4))
            {
                using (Brush fill = new SolidBrush(back))
                    g.FillPath(fill, path);

                Color restBorder = (Primary || accent) ? Theme.Yellow : Theme.LineStrong;
                Color border = !Enabled ? Theme.Line
                    : Focused ? Theme.YellowHover
                    : Theme.Mix(restBorder, Theme.Yellow, (Primary || accent) ? 0f : t);
                using (Pen pen = new Pen(border))
                    g.DrawPath(pen, path);
            }

            bool filled = Enabled && (Primary || accent) && t > 0.4f;
            Color ink = !Enabled ? Theme.Dimmer
                : Primary ? Theme.Mix(Theme.Yellow, Theme.OnAccent, t)
                : accent ? Theme.Mix(Theme.Yellow, Theme.OnAccent, t)
                : (Dimmed ? Theme.Muted : Theme.Text);
            Color sub = filled ? Theme.OnAccent : Theme.Muted;
            int right = Width - 8;

            if (!string.IsNullOrEmpty(Detail))
            {
                Size size = TextRenderer.MeasureText(g, Detail, Theme.Body, Size.Empty, TextFormatFlags.NoPadding);
                TextRenderer.DrawText(g, Detail, Theme.Body, new Point(right - size.Width, (Height - size.Height) / 2), sub, TextFormatFlags.NoPadding);
                right -= size.Width + 6;
            }

            if (Globals)
                right = DrawBadge(g, "G", right, Theme.Muted);

            if (Flow)
                right = DrawBadge(g, "!", right, filled ? Theme.OnAccent : Theme.Warn);

            TextFormatFlags flags = TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix |
                                    (Centered ? TextFormatFlags.HorizontalCenter : TextFormatFlags.Left);
            Rectangle bounds = Centered ? new Rectangle(0, 0, Width, Height) : new Rectangle(10, 0, Math.Max(10, right - 12), Height);
            TextRenderer.DrawText(g, Text, (Primary || Outline) ? Theme.Bold : Theme.Body, bounds, ink, flags);
        }

        private int DrawBadge(Graphics g, string letter, int right, Color color)
        {
            const int size = 13;
            RectangleF badge = new RectangleF(right - size + 0.5f, (Height - size) / 2 + 0.5f, size - 1, size - 1);
            using (GraphicsPath path = Theme.Round(badge, 4))
            using (Pen pen = new Pen(color))
                g.DrawPath(pen, path);

            TextRenderer.DrawText(g, letter, Theme.Small, Rectangle.Round(badge), color,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            return right - size - 4;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
                anim.Dispose();

            base.Dispose(disposing);
        }
    }

    /// <summary>Text box that only accepts a whole number inside [Minimum, Maximum]; arrows and the mouse wheel step it.</summary>
    internal sealed class NumberBox : TextBox
    {
        public decimal Minimum { get; set; } = 0;
        public decimal Maximum { get; set; } = 100;

        public NumberBox()
        {
            BorderStyle = BorderStyle.FixedSingle;
            BackColor = Theme.Input;
            ForeColor = Theme.Text;
            TextAlign = HorizontalAlignment.Right;
            Text = "0";
        }

        public decimal Value
        {
            get
            {
                decimal parsed;
                return decimal.TryParse(Text.Trim(), out parsed) ? Clamp(parsed) : Minimum;
            }
            set { Text = Clamp(value).ToString("0"); }
        }

        private decimal Clamp(decimal value)
        {
            return Math.Max(Minimum, Math.Min(Maximum, Math.Round(value)));
        }

        protected override void OnKeyPress(KeyPressEventArgs e)
        {
            if (!char.IsControl(e.KeyChar) && !char.IsDigit(e.KeyChar) && !(e.KeyChar == '-' && Minimum < 0))
                e.Handled = true;

            base.OnKeyPress(e);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Up || e.KeyCode == Keys.Down)
            {
                Value = Value + (e.KeyCode == Keys.Up ? 1 : -1);
                SelectionStart = Text.Length;
                e.Handled = true;
            }

            base.OnKeyDown(e);
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            Value = Value + (e.Delta > 0 ? 1 : -1);
            base.OnMouseWheel(e);
        }

        protected override void OnLeave(EventArgs e)
        {
            Value = Value;
            base.OnLeave(e);
        }
    }

    /// <summary>Slim rounded progress bar: smooth fill, or a sliding segment while the total is unknown.</summary>
    internal sealed class ProgressStrip : Control
    {
        private readonly Timer timer = new Timer { Interval = 16 };
        private int offset;
        private float shown;                // displayed fraction 0..1
        private bool indeterminate;
        private int value, maximum = 1;

        public int Maximum { get => maximum; set { maximum = value; timer.Start(); } }
        public int Value { get => this.value; set { this.value = value; timer.Start(); } }

        public bool Indeterminate
        {
            get => indeterminate;
            set
            {
                indeterminate = value;
                if (value) timer.Start();
                Invalidate();
            }
        }

        public ProgressStrip()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
            Height = 6;
            timer.Tick += (s, e) =>
            {
                if (indeterminate)
                    offset = (offset + 10) % (Width + 160);
                else
                {
                    float target = maximum > 0 ? Math.Min(1f, (float)this.value / maximum) : 0f;
                    shown += (target - shown) * 0.22f;
                    if (Math.Abs(target - shown) < 0.002f) { shown = target; timer.Stop(); }
                }

                Invalidate();
            };
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(Parent != null ? Parent.BackColor : Theme.Bg);
            g.SmoothingMode = SmoothingMode.AntiAlias;

            RectangleF track = new RectangleF(0, 0, Width, Height);
            using (GraphicsPath p = Theme.Round(track, Height / 2f))
            using (Brush b = new SolidBrush(Theme.Tile))
                g.FillPath(b, p);

            RectangleF bar = indeterminate ? new RectangleF(offset - 160, 0, 160, Height) : new RectangleF(0, 0, Width * shown, Height);
            bar.Intersect(track);
            if (bar.Width < 1f)
                return;

            using (GraphicsPath p = Theme.Round(bar, Height / 2f))
            using (Brush b = new SolidBrush(Theme.Yellow))
                g.FillPath(b, p);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
                timer.Dispose();

            base.Dispose(disposing);
        }
    }

    /// <summary>Rounded card with a small muted uppercase title and a soft accent tick (children start below the first 20 px).</summary>
    internal class Section : System.Windows.Forms.Panel
    {
        private const int TitleHeight = 19;

        public Section()
        {
            BackColor = Theme.Panel;
            DoubleBuffered = true;
            ResizeRedraw = true;
            Font = Theme.Body;
        }

        public override string Text
        {
            get => base.Text;
            set { base.Text = value; Invalidate(); }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(Parent != null ? Parent.BackColor : Theme.Bg);
            g.SmoothingMode = SmoothingMode.AntiAlias;

            RectangleF card = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            using (GraphicsPath path = Theme.Round(card, 6))
            {
                using (Brush fill = new SolidBrush(Theme.Panel))
                    g.FillPath(fill, path);
                using (Pen border = new Pen(Theme.Line))
                    g.DrawPath(border, path);
            }

            // Title centred with a short accent underline, exactly like the Overwatch card headers.
            string title = Text ?? string.Empty;
            Size size = TextRenderer.MeasureText(g, title, Theme.Bold, Size.Empty, TextFormatFlags.NoPadding);
            int tx = Math.Max(10, (Width - size.Width) / 2);
            TextRenderer.DrawText(g, title, Theme.Bold, new Point(tx, 5), Theme.Text, TextFormatFlags.NoPadding);

            using (Brush underline = new SolidBrush(Theme.Yellow))
                g.FillRectangle(underline, tx - 3, 18, Math.Max(18, size.Width + 6), 2);
        }
    }

    /// <summary>Text-only tab strip (selected tab: white text and a yellow underline) over a content area; no native tab control.</summary>
    internal sealed class ThemedTabs : System.Windows.Forms.Panel
    {
        private const int HeaderHeight = 42;
        private readonly List<System.Windows.Forms.Panel> pages = new List<System.Windows.Forms.Panel>();
        private readonly List<Rectangle> hitAreas = new List<Rectangle>();
        private readonly System.Windows.Forms.Panel content = new System.Windows.Forms.Panel { Dock = DockStyle.Fill, BackColor = Theme.Bg };
        private int selected = -1;

        public ThemedTabs()
        {
            DoubleBuffered = true;
            BackColor = Theme.Bg;
            Padding = new Padding(0, HeaderHeight, 0, 0);
            Controls.Add(content);
        }

        public int SelectedIndex
        {
            get => selected;
            set
            {
                if (value < 0 || value >= pages.Count)
                    return;

                selected = value;
                for (int i = 0; i < pages.Count; i++)
                    pages[i].Visible = i == selected;

                Invalidate();
            }
        }

        public void AddPage(System.Windows.Forms.Panel page)
        {
            page.Dock = DockStyle.Fill;
            page.BackColor = Theme.Bg;
            page.Visible = false;
            pages.Add(page);
            content.Controls.Add(page);
            if (selected < 0)
                SelectedIndex = 0;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Graphics g = e.Graphics;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            hitAreas.Clear();

            // The sub-tab strip: a floating card with the active page name as its single pill.
            RectangleF strip = new RectangleF(0.5f, 0.5f, Width - 1.5f, HeaderHeight - 1.5f);
            using (GraphicsPath path = Theme.Round(strip, 8))
            {
                using (Brush fill = new SolidBrush(Theme.Panel))
                    g.FillPath(fill, path);
                using (Pen border = new Pen(Theme.Line))
                    g.DrawPath(border, path);
            }

            if (selected < 0 || selected >= pages.Count)
                return;

            string name = pages[selected].Text ?? string.Empty;
            Size size = TextRenderer.MeasureText(g, name, Theme.Bold, Size.Empty, TextFormatFlags.NoPadding);
            int tx = (Width - size.Width) / 2;
            int ty = (HeaderHeight - size.Height) / 2 - 2;
            TextRenderer.DrawText(g, name, Theme.Bold, new Point(tx, ty), Theme.Text, TextFormatFlags.NoPadding);

            using (Brush accent = new SolidBrush(Theme.Yellow))
                g.FillRectangle(accent, tx - 4, ty + size.Height + 2, size.Width + 8, 2);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            for (int i = 0; i < hitAreas.Count; i++)
            {
                if (hitAreas[i].Contains(e.Location))
                {
                    SelectedIndex = i;
                    return;
                }
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            Cursor = hitAreas.Exists(a => a.Contains(e.Location)) ? Cursors.Hand : Cursors.Default;
        }
    }

    /// <summary>
    /// The Overwatch-style floating header card: brand mark and name on the left, the active page as
    /// title + breadcrumb, page icon tabs in the middle, and minimise/close on the right. It replaces
    /// the native title bar (the window is borderless) and doubles as a window drag handle.
    /// </summary>
    internal sealed class HeaderBar : Control
    {
        public sealed class Page
        {
            public readonly string Name;
            public readonly string Glyph;
            public readonly string Detail;

            public Page(string name, string glyph, string detail)
            {
                Name = name;
                Glyph = glyph;
                Detail = detail;
            }
        }

        private const int TabPitch = 44;
        private const int TabSize = 36;

        private static readonly Font BrandFont = new Font("Segoe UI Semibold", 13.5f, FontStyle.Bold);
        private static readonly Font TitleFont = new Font("Segoe UI Semibold", 10f, FontStyle.Bold);
        private static readonly Font GlyphFont = new Font("Segoe UI", 9.5f, FontStyle.Bold);
        private static readonly Font SmallFont = new Font("Segoe UI", 8.25f);

        private readonly ToolTip tip = new ToolTip { InitialDelay = 350 };
        private Page[] pages = new Page[0];
        private int selected;
        private int hoverTab = -1;
        private int hoverButton = -1;

        public event EventHandler SelectedIndexChanged;
        public event EventHandler CloseRequested;
        public event EventHandler MinimizeRequested;

        public HeaderBar()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Theme.Bg;
            ForeColor = Theme.Text;
            Height = 62;
        }

        public int SelectedIndex
        {
            get => selected;
            set
            {
                if (value < 0 || value >= pages.Length || value == selected)
                    return;

                selected = value;
                Invalidate();
                SelectedIndexChanged?.Invoke(this, EventArgs.Empty);
            }
        }

        public void SetPages(Page[] value)
        {
            pages = value ?? new Page[0];
            selected = 0;
            Invalidate();
        }

        private Rectangle TabRect(int index)
        {
            int n = pages.Length;
            if (n == 0)
                return Rectangle.Empty;

            int span = TabPitch * (n - 1) + TabSize;
            int x0 = (Width - span) / 2;
            return new Rectangle(x0 + TabPitch * index, 13, TabSize, TabSize);
        }

        private Rectangle MinRect => new Rectangle(Width - 62, 19, 24, 24);
        private Rectangle CloseRect => new Rectangle(Width - 34, 19, 24, 24);

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(Theme.Bg);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            RectangleF card = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            using (GraphicsPath path = Theme.Round(card, 8))
            {
                using (Brush fill = new SolidBrush(Theme.Bg))
                    g.FillPath(fill, path);
                using (Pen border = new Pen(Theme.Line))
                    g.DrawPath(border, path);
            }

            // Brand mark + name.
            RectangleF mark = new RectangleF(22f, 16f, 30f, 30f);
            using (GraphicsPath path = Theme.Round(mark, 7))
            using (Brush fill = new SolidBrush(Theme.Yellow))
                g.FillPath(fill, path);
            TextRenderer.DrawText(g, "A", BrandFont, Rectangle.Round(mark), Theme.OnAccent,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);

            string brand = "ARISE - RTM";
            Size brandSize = TextRenderer.MeasureText(g, brand, BrandFont, Size.Empty, TextFormatFlags.NoPadding);
            TextRenderer.DrawText(g, brand, BrandFont, new Point(60, (Height - brandSize.Height) / 2), Theme.Text,
                TextFormatFlags.NoPadding);

            int dividerX = 60 + brandSize.Width + 16;
            using (Pen line = new Pen(Theme.Line))
                g.DrawLine(line, dividerX, 17, dividerX, Height - 17);

            // Active page title and breadcrumb.
            if (pages.Length > 0)
            {
                Page page = pages[Math.Min(selected, pages.Length - 1)];
                int left = dividerX + 14;
                TextRenderer.DrawText(g, page.Name, TitleFont, new Point(left, 12), Theme.Text, TextFormatFlags.NoPadding);

                Size name = TextRenderer.MeasureText(g, page.Name, SmallFont, Size.Empty, TextFormatFlags.NoPadding);
                int y = 33;
                TextRenderer.DrawText(g, page.Name, SmallFont, new Point(left, y), Theme.Yellow, TextFormatFlags.NoPadding);
                TextRenderer.DrawText(g, ">", SmallFont, new Point(left + name.Width + 5, y), Theme.Muted, TextFormatFlags.NoPadding);
                TextRenderer.DrawText(g, page.Detail ?? string.Empty, SmallFont,
                    new Point(left + name.Width + 18, y), Theme.Muted, TextFormatFlags.NoPadding);
            }

            // Page icon tabs (centred).
            for (int i = 0; i < pages.Length; i++)
            {
                Rectangle tab = TabRect(i);
                bool active = i == selected;
                bool hover = i == hoverTab;

                if (active || hover)
                {
                    RectangleF box = new RectangleF(tab.X, tab.Y, tab.Width, tab.Height);
                    using (GraphicsPath path = Theme.Round(box, 7))
                    using (Brush fill = new SolidBrush(active ? Theme.TileHover : Theme.Mix(Theme.Bg, Theme.TileHover, 0.55f)))
                        g.FillPath(fill, path);
                }

                Color ink = active || hover ? Theme.Text : Theme.Muted;
                TextRenderer.DrawText(g, pages[i].Glyph, GlyphFont, tab, ink,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            }

            // Window buttons.
            if (hoverButton == 0)
                using (Brush b = new SolidBrush(Theme.TileHover))
                    g.FillEllipse(b, MinRect);
            if (hoverButton == 1)
                using (Brush b = new SolidBrush(Theme.Bad))
                    g.FillEllipse(b, CloseRect);

            Rectangle min = MinRect;
            using (Pen p = new Pen(hoverButton == 0 ? Theme.Text : Theme.Muted, 1.6f))
                g.DrawLine(p, min.Left + 8, min.Top + 12, min.Right - 8, min.Top + 12);

            Rectangle close = CloseRect;
            using (Pen p = new Pen(hoverButton == 1 ? Theme.Text : Theme.Muted, 1.6f))
            {
                g.DrawLine(p, close.Left + 8, close.Top + 8, close.Right - 8, close.Bottom - 8);
                g.DrawLine(p, close.Right - 8, close.Top + 8, close.Left + 8, close.Bottom - 8);
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);

            int tab = -1;
            for (int i = 0; i < pages.Length; i++)
            {
                if (TabRect(i).Contains(e.Location))
                {
                    tab = i;
                    break;
                }
            }

            int button = CloseRect.Contains(e.Location) ? 1 : MinRect.Contains(e.Location) ? 0 : -1;
            if (tab == hoverTab && button == hoverButton)
                return;

            hoverTab = tab;
            hoverButton = button;
            Cursor = tab >= 0 || button >= 0 ? Cursors.Hand : Cursors.Default;
            if (tab >= 0)
                tip.Show(pages[tab].Name, this, e.X + 14, e.Y + 22, 1500);
            else
                tip.Hide(this);

            Invalidate();
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            hoverTab = -1;
            hoverButton = -1;
            tip.Hide(this);
            Invalidate();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left)
                return;

            if (CloseRect.Contains(e.Location))
            {
                CloseRequested?.Invoke(this, EventArgs.Empty);
                return;
            }

            if (MinRect.Contains(e.Location))
            {
                MinimizeRequested?.Invoke(this, EventArgs.Empty);
                return;
            }

            for (int i = 0; i < pages.Length; i++)
            {
                if (TabRect(i).Contains(e.Location))
                {
                    SelectedIndex = i;
                    return;
                }
            }

            Theme.Drag(FindForm());
        }
    }

    /// <summary>The small square switch used by the Overwatch menu: 13 px rounded box, accent fill when on.</summary>
    internal sealed class FlatCheck : CheckBox
    {
        private bool hover;

        public FlatCheck()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            ForeColor = Theme.Text;
            Font = Theme.Body;
            Cursor = Cursors.Hand;
            UseMnemonic = false;
        }

        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnCheckedChanged(EventArgs e) { Invalidate(); base.OnCheckedChanged(e); }
        protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(Parent != null ? Parent.BackColor : Theme.Bg);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            const int size = 13;
            float top = (Height - size) / 2f;
            RectangleF box = new RectangleF(1.5f, top + 0.5f, size - 1, size - 1);

            bool on = Checked && Enabled;
            using (GraphicsPath path = Theme.Round(box, 2.5f))
            {
                using (Brush fill = new SolidBrush(on ? Theme.Yellow : (hover && Enabled ? Theme.TileHover : Theme.Tile)))
                    g.FillPath(fill, path);
                using (Pen border = new Pen(on ? Theme.Yellow
                    : hover && Enabled ? Theme.Mix(Theme.LineStrong, Theme.Yellow, 0.5f) : Theme.LineStrong))
                    g.DrawPath(border, path);
            }

            if (on)
            {
                RectangleF box2 = new RectangleF(box.X - 2, box.Y - 2, box.Width + 4, box.Height + 4);
                using (GraphicsPath halo = Theme.Round(box2, 4))
                using (Pen pen = new Pen(Color.FromArgb(90, Theme.Yellow)))
                    g.DrawPath(pen, halo);
            }

            Color ink = !Enabled ? Theme.Dimmer : on || hover ? Theme.Text : Theme.Muted;
            const int textX = 21;
            TextRenderer.DrawText(g, Text, Font, new Rectangle(textX, 0, Math.Max(8, Width - textX), Height), ink,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }
    }
}
