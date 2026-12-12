using System;
using System.Drawing;
using System.Windows.Forms;

namespace Prism
{
    static class LumosLayout
    {
        public static TableLayoutPanel Column()
        {
            var column = new TableLayoutPanel { ColumnCount = 1, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Top, Margin = Padding.Empty };
            column.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            return column;
        }

        public static void AddBlock(TableLayoutPanel layout, Control control)
        {
            control.Dock = DockStyle.Top;
            layout.Controls.Add(control, 0, layout.RowCount++);
        }

        public static void AddScrollableRows(Panel page, TableLayoutPanel rows)
        {
            // A docked auto-size panel can change height after the viewport has laid out.
            bool layoutQueued = false;
            rows.SizeChanged += delegate
            {
                if (!page.IsHandleCreated || layoutQueued || !page.VerticalScroll.Visible || rows.Height > page.ClientSize.Height) return;
                layoutQueued = true;
                page.BeginInvoke(new Action(delegate
                {
                    layoutQueued = false;
                    if (page.IsDisposed || !page.VerticalScroll.Visible || rows.Height > page.ClientSize.Height) return;
                    page.AutoScroll = false;
                    page.AutoScroll = true;
                }));
            };
            page.Controls.Add(rows);
        }

        public static Label TextLabel(string text, Color color, float points, bool bold)
        {
            return new Label { Text = text, ForeColor = color, Font = new Font("Segoe UI", points, bold ? FontStyle.Bold : FontStyle.Regular), AutoSize = true, Margin = Padding.Empty };
        }

        public static Label SectionHeading(string text)
        {
            var label = TextLabel(text, LumosTheme.Text, 13, true);
            label.Margin = new Padding(0, 0, 0, Dpi.S(8));
            return label;
        }

        public static Label MakeBanner()
        {
            return new Label { AutoSize = true, ForeColor = Color.FromArgb(255, 205, 208), BackColor = Color.FromArgb(62, 30, 38), Padding = new Padding(Dpi.S(12)), Margin = new Padding(0, 0, 0, Dpi.S(12)) };
        }

        public static void SetBanner(Label banner, string text)
        {
            banner.Text = text;
            banner.Visible = text.Length != 0;
        }
    }
}
