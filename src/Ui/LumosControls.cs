using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Windows.Forms;

namespace Prism
{
    static class LumosTheme
    {
        public static readonly Color Background = Color.FromArgb(16, 17, 23);
        public static readonly Color Sidebar = Color.FromArgb(20, 21, 29);
        public static readonly Color Surface = Color.FromArgb(25, 27, 37);
        public static readonly Color Hover = Color.FromArgb(34, 36, 49);
        public static readonly Color Border = Color.FromArgb(49, 52, 69);
        public static readonly Color Field = Color.FromArgb(17, 19, 27);
        public static readonly Color Accent = Color.FromArgb(165, 144, 255);
        public static readonly Color Selection = Color.FromArgb(43, 36, 67);
        public static readonly Color IconTile = Color.FromArgb(53, 45, 82);
        public static readonly Color Text = Color.FromArgb(242, 241, 247);
        public static readonly Color Muted = Color.FromArgb(175, 177, 195);

        public static void Rounded(Graphics g, Rectangle bounds, int radius, Color fill, Color border)
        {
            if (bounds.Width < 2 || bounds.Height < 2) return;
            int diameter = Math.Min(radius * 2, Math.Min(bounds.Width - 1, bounds.Height - 1));
            if (diameter < 2) return;
            using (var path = new GraphicsPath())
            {
                int right = bounds.Right - diameter - 1, bottom = bounds.Bottom - diameter - 1;
                path.AddArc(bounds.Left, bounds.Top, diameter, diameter, 180, 90);
                path.AddArc(right, bounds.Top, diameter, diameter, 270, 90);
                path.AddArc(right, bottom, diameter, diameter, 0, 90);
                path.AddArc(bounds.Left, bottom, diameter, diameter, 90, 90);
                path.CloseFigure();
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using (var brush = new SolidBrush(fill)) g.FillPath(brush, path);
                if (!border.IsEmpty)
                    using (var pen = new Pen(border)) g.DrawPath(pen, path);
            }
        }
    }

    sealed class LumosCard : Panel
    {
        public LumosCard()
        {
            DoubleBuffered = true;
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            e.Graphics.Clear(Parent == null ? LumosTheme.Background : Parent.BackColor);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Color fill = BackColor == LumosTheme.Field ? LumosTheme.Field : LumosTheme.Surface;
            LumosTheme.Rounded(e.Graphics, ClientRectangle, Dpi.S(10), fill, LumosTheme.Border);
            base.OnPaint(e);
        }
    }

    sealed class LumosButton : Button
    {
        static readonly Font BadgeFont = new Font("Segoe UI", 8, FontStyle.Bold);
        static readonly Font Symbols = new Font("Segoe MDL2 Assets", 11f);
        bool selected;
        bool hovered;
        public string Glyph;
        public bool Caption;
        public bool Navigation;
        public bool Switch;
        public bool RainbowGlyph;
        public bool Edited;
        public Color Swatch;
        public Color[] Palette;

        public LumosButton()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
            FlatStyle = FlatStyle.Flat;
            UseVisualStyleBackColor = false;
            Cursor = Cursors.Hand;
        }

        bool active;
        public bool Active
        {
            get { return active; }
            set { if (active != value) { active = value; Invalidate(); } }
        }

        public bool Selected
        {
            get { return selected; }
            set
            {
                if (selected == value) return;
                selected = value;
                Invalidate();
                if (IsHandleCreated) AccessibilityNotifyClients(AccessibleEvents.StateChange, -1);
            }
        }

        protected override void OnMouseEnter(EventArgs e) { hovered = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hovered = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }

        protected override AccessibleObject CreateAccessibilityInstance() { return new LumosButtonAccessibleObject(this); }

        sealed class LumosButtonAccessibleObject : ControlAccessibleObject
        {
            readonly LumosButton button;

            public LumosButtonAccessibleObject(LumosButton button) : base(button) { this.button = button; }
            public override string DefaultAction { get { return "Press"; } }
            public override void DoDefaultAction() { button.PerformClick(); }
            public override AccessibleRole Role { get { return button.AccessibleRole == AccessibleRole.Default ? AccessibleRole.PushButton : button.AccessibleRole; } }
            public override AccessibleStates State { get { return button.Selected ? base.State | AccessibleStates.Checked : base.State; } }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            Color background = Parent == null ? LumosTheme.Background : Parent.BackColor;
            g.Clear(Parent is LumosButton ? BackColor : background);
            Color foreground = Enabled ? LumosTheme.Text : LumosTheme.Muted;
            Rectangle bounds = ClientRectangle;
            var center = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix;
            if (Caption)
            {
                if (hovered) LumosTheme.Rounded(g, Rectangle.Inflate(bounds, -Dpi.S(4), -Dpi.S(4)), Dpi.S(6), LumosTheme.Hover, Color.Empty);
                TextRenderer.DrawText(g, Text, Symbols, bounds, foreground, center);
            }
            else if (Switch)
            {
                int y = (Height - Dpi.S(24)) / 2;
                var track = new Rectangle(Width - Dpi.S(49), y, Dpi.S(44), Dpi.S(24));
                LumosTheme.Rounded(g, track, Dpi.S(12), Selected ? LumosTheme.Accent : LumosTheme.Border, Color.Empty);
                var knob = new Rectangle(track.X + Dpi.S(Selected ? 24 : 4), track.Y + Dpi.S(4), Dpi.S(16), Dpi.S(16));
                using (var brush = new SolidBrush(Selected ? LumosTheme.Field : LumosTheme.Muted)) g.FillEllipse(brush, knob);
                TextRenderer.DrawText(g, Text, Font, new Rectangle(0, 0, track.Left - Dpi.S(5), Height), foreground, center);
            }
            else
            {
                Color fill = Selected ? LumosTheme.Selection : hovered ? LumosTheme.Hover : Navigation ? background : LumosTheme.Surface;
                Color border = Selected ? (Navigation ? Color.Empty : LumosTheme.Accent) : Navigation ? Color.Empty : LumosTheme.Border;
                LumosTheme.Rounded(g, bounds, Dpi.S(9), fill, border);
                DrawLabel(g, bounds, foreground, center);
                if (Selected && Navigation)
                    LumosTheme.Rounded(g, new Rectangle(0, Dpi.S(10), Dpi.S(3), Height - Dpi.S(20)), Dpi.S(1), LumosTheme.Accent, Color.Empty);
            }
            if (Focused && ShowFocusCues)
                LumosTheme.Rounded(g, Rectangle.Inflate(bounds, -Dpi.S(3), -Dpi.S(3)), Dpi.S(6), Color.Transparent, LumosTheme.Accent);
        }

        void DrawLabel(Graphics g, Rectangle bounds, Color foreground, TextFormatFlags center)
        {
            if (Glyph == null && Swatch.IsEmpty)
            {
                TextRenderer.DrawText(g, Text, Font, bounds, foreground, center);
                return;
            }
            bool compact = !Swatch.IsEmpty;
            int iconSize = Dpi.S(compact ? 12 : 28);
            int x = Dpi.S(compact ? 8 : 11);
            var icon = new Rectangle(x, (Height - iconSize) / 2, iconSize, iconSize);
            Color tile = Navigation || Selected ? LumosTheme.IconTile : LumosTheme.Selection;
            if (Palette != null)
            {
                int gap = Dpi.S(1);
                for (int i = 0; i < Palette.Length; i++)
                {
                    int left = icon.X + i * icon.Width / Palette.Length;
                    int rightEdge = icon.X + (i + 1) * icon.Width / Palette.Length;
                    var band = new Rectangle(left, icon.Y + Dpi.S(3), rightEdge - left - gap, icon.Height - Dpi.S(6));
                    LumosTheme.Rounded(g, band, Dpi.S(2), Palette[i], Color.Empty);
                }
            }
            else LumosTheme.Rounded(g, icon, Dpi.S(compact ? 3 : 6), compact ? Swatch : tile, Color.Empty);
            if (RainbowGlyph)
            {
                using (var pen = new Pen(LumosTheme.Accent, Dpi.S(1)))
                {
                    for (int i = 0; i < 3; i++)
                    {
                        int inset = Dpi.S(4 + i * 3);
                        int diameter = icon.Width - 2 * inset;
                        g.DrawArc(pen, icon.Left + inset, icon.Top + Dpi.S(18) - diameter / 2, diameter, diameter, 180, 180);
                    }
                }
            }
            else if (!compact && Palette == null) TextRenderer.DrawText(g, Glyph, Symbols, icon, LumosTheme.Accent, center);
            int labelX = icon.Right + Dpi.S(compact ? 4 : 8);
            int right = Width - Dpi.S(HasChildren ? 36 : 4);
            int labelHeight = Height;
            if (Active)
            {
                bool stack = TextRenderer.MeasureText(Text, Font).Width > right - labelX - Dpi.S(58);
                var badge = stack ? new Rectangle(labelX, Height - Dpi.S(24), Dpi.S(50), Dpi.S(19))
                    : new Rectangle(right - Dpi.S(58), (Height - Dpi.S(23)) / 2, Dpi.S(54), Dpi.S(23));
                LumosTheme.Rounded(g, badge, Dpi.S(8), LumosTheme.Accent, Color.Empty);
                TextRenderer.DrawText(g, "Active", BadgeFont, badge, LumosTheme.Background, center);
                if (stack) labelHeight = badge.Top;
                else right = badge.Left;
                if (Edited)
                {
                    int dot = Dpi.S(6);
                    using (var brush = new SolidBrush(LumosTheme.Accent))
                        g.FillEllipse(brush, icon.Right - dot / 2, icon.Top - dot / 2, dot, dot);
                }
            }
            else if (Edited)
            {
                bool stack = TextRenderer.MeasureText(Text, Font).Width > right - labelX - Dpi.S(58);
                var badge = stack ? new Rectangle(labelX, Height - Dpi.S(24), Dpi.S(50), Dpi.S(19))
                    : new Rectangle(right - Dpi.S(58), (Height - Dpi.S(23)) / 2, Dpi.S(54), Dpi.S(23));
                LumosTheme.Rounded(g, badge, Dpi.S(8), LumosTheme.Hover, LumosTheme.Border);
                TextRenderer.DrawText(g, "Edited", BadgeFont, badge, LumosTheme.Muted, center);
                if (stack) labelHeight = badge.Top;
                else right = badge.Left;
            }
            TextRenderer.DrawText(g, Text, Font, new Rectangle(labelX, 0, Math.Max(0, right - labelX), labelHeight), foreground,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
        }
    }

    sealed class LumosSlider : Control
    {
        readonly int max;
        int value;
        public event EventHandler ValueChanged;

        public LumosSlider(string name, int max)
        {
            Text = AccessibleName = name;
            this.max = max;
            TabStop = true;
            Cursor = Cursors.Hand;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.Selectable, true);
        }

        public int Value
        {
            get { return value; }
            set
            {
                int clamped = Math.Max(0, Math.Min(max, value));
                if (this.value == clamped) return;
                this.value = clamped;
                Invalidate();
                if (IsHandleCreated) AccessibilityNotifyClients(AccessibleEvents.ValueChange, -1);
                if (ValueChanged != null) ValueChanged(this, EventArgs.Empty);
            }
        }

        int RailWidth { get { return Math.Max(1, Width - Dpi.S(14)); } }
        public Func<int, string> FormatValue;
        string ValueText { get { return FormatValue != null ? FormatValue(value) : value.ToString(CultureInfo.CurrentCulture) + (max == 100 ? "%" : " / " + max); } }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(BackColor);
            var label = new Rectangle(0, 0, Width, Dpi.S(20));
            TextRenderer.DrawText(g, Text, Font, label, LumosTheme.Text, TextFormatFlags.Left | TextFormatFlags.VerticalCenter);
            TextRenderer.DrawText(g, ValueText, Font, label, LumosTheme.Muted, TextFormatFlags.Right | TextFormatFlags.VerticalCenter);
            var rail = new Rectangle(Dpi.S(7), Dpi.S(28), RailWidth, Dpi.S(4));
            LumosTheme.Rounded(g, rail, Dpi.S(2), LumosTheme.Border, Color.Empty);
            int fill = (int)Math.Round(RailWidth * ((double)value / max));
            LumosTheme.Rounded(g, new Rectangle(rail.X, rail.Y, fill, rail.Height), Dpi.S(2), LumosTheme.Accent, Color.Empty);
            var thumb = new Rectangle(rail.X + fill - Dpi.S(6), rail.Y - Dpi.S(4), Dpi.S(12), Dpi.S(12));
            if (Focused && ShowFocusCues)
                LumosTheme.Rounded(g, Rectangle.Inflate(thumb, Dpi.S(3), Dpi.S(3)), Dpi.S(9), Color.Transparent, LumosTheme.Text);
            using (var brush = new SolidBrush(LumosTheme.Accent)) g.FillEllipse(brush, thumb);
        }

        void SetFromMouse(int x) { Value = (int)Math.Round(max * (x - Dpi.S(7)) / (double)RailWidth); }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            Focus();
            Capture = true;
            SetFromMouse(e.X);
        }
        protected override void OnMouseMove(MouseEventArgs e) { if (Capture && e.Button == MouseButtons.Left) SetFromMouse(e.X); base.OnMouseMove(e); }
        protected override void OnMouseUp(MouseEventArgs e) { if (e.Button == MouseButtons.Left) Capture = false; base.OnMouseUp(e); }
        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }

        protected override bool IsInputKey(Keys keyData) { return HandleKey(keyData & Keys.KeyCode, false) || base.IsInputKey(keyData); }
        protected override void OnKeyDown(KeyEventArgs e) { if (HandleKey(e.KeyCode, true)) e.Handled = true; else base.OnKeyDown(e); }

        bool HandleKey(Keys key, bool apply)
        {
            int next;
            switch (key)
            {
                case Keys.Left: case Keys.Down: next = value - 1; break;
                case Keys.Right: case Keys.Up: next = value + 1; break;
                case Keys.Home: next = 0; break;
                case Keys.End: next = max; break;
                default: return false;
            }
            if (apply) Value = next;
            return true;
        }

        protected override AccessibleObject CreateAccessibilityInstance() { return new SliderAccessibleObject(this); }

        sealed class SliderAccessibleObject : ControlAccessibleObject
        {
            readonly LumosSlider slider;
            public SliderAccessibleObject(LumosSlider slider) : base(slider) { this.slider = slider; }
            public override AccessibleRole Role { get { return AccessibleRole.Slider; } }
            public override string Value
            {
                get { return slider.ValueText; }
                set { int parsed; if (int.TryParse(value, out parsed)) slider.Value = parsed; }
            }
        }
    }
}
