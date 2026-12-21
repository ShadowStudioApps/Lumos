using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Windows.Forms;

namespace Prism
{
    // The process uses one system DPI for its lifetime. Render both sizes once
    // at that DPI and keep them until the tray application exits.
    sealed class StudioBranding : IDisposable
    {
        public readonly Bitmap About;
        public readonly Bitmap Sidebar;

        public StudioBranding()
        {
            using (var stream = typeof(StudioBranding).Assembly.GetManifestResourceStream("Lumos.ShadowStudio.png"))
            using (var source = Image.FromStream(stream))
            {
                About = Render(source, Dpi.S(64), Dpi.S(10), 1f);
                Sidebar = Render(source, Dpi.S(28), Dpi.S(6), 0.66f);
            }
        }

        static Bitmap Render(Image source, int size, int radius, float opacity)
        {
            using (var scaled = new Bitmap(size, size, PixelFormat.Format32bppPArgb))
            using (var attributes = new ImageAttributes())
            using (var path = new GraphicsPath())
            {
                attributes.SetWrapMode(WrapMode.TileFlipXY);
                attributes.SetColorMatrix(new ColorMatrix { Matrix33 = opacity });
                using (var g = Graphics.FromImage(scaled))
                {
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    g.DrawImage(source, new Rectangle(0, 0, size, size), 0, 0, source.Width, source.Height,
                        GraphicsUnit.Pixel, attributes);
                }

                int d = radius * 2;
                path.AddArc(0, 0, d, d, 180, 90);
                path.AddArc(size - d, 0, d, d, 270, 90);
                path.AddArc(size - d, size - d, d, d, 0, 90);
                path.AddArc(0, size - d, d, d, 90, 90);
                path.CloseFigure();
                var result = new Bitmap(size, size, PixelFormat.Format32bppPArgb);
                using (var g = Graphics.FromImage(result))
                using (var texture = new TextureBrush(scaled))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.FillPath(texture, path);
                }
                return result;
            }
        }

        public void Dispose()
        {
            About.Dispose();
            Sidebar.Dispose();
        }
    }

    sealed class StudioLink : Button
    {
        readonly Bitmap mark;
        bool hover;

        public StudioLink(Bitmap mark)
        {
            this.mark = mark;
            Text = "Shadow Studio";
            AccessibleName = "Shadow Studio, open About";
            Font = new Font("Segoe UI", 9f);
            Cursor = Cursors.Hand;
            Dock = DockStyle.Bottom;
            Height = Dpi.S(42);
            FlatStyle = FlatStyle.Flat;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hover = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hover = false; Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            bool focus = Focused && ShowFocusCues;
            e.Graphics.Clear(LumosTheme.Sidebar);
            if (hover || focus)
                LumosTheme.Rounded(e.Graphics, ClientRectangle, Dpi.S(9), LumosTheme.Hover, focus ? LumosTheme.Accent : Color.Empty);
            int mx = Dpi.S(5), my = (Height - mark.Height) / 2;
            e.Graphics.DrawImage(mark, new Rectangle(mx, my, mark.Width, mark.Height),
                0, 0, mark.Width, mark.Height, GraphicsUnit.Pixel);
            int start = Dpi.S(39);
            TextRenderer.DrawText(e.Graphics, Text, Font, new Rectangle(start, 0, Width - start, Height),
                hover || focus ? LumosTheme.Text : LumosTheme.Muted,
                TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
        }
    }
}
