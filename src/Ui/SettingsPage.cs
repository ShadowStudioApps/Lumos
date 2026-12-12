using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace Prism
{
    sealed partial class MainForm
    {
        Panel settingsPage;
        Control aboutCard;

        Control BuildSettingsPage()
        {
            settingsPage = new Panel { AutoScroll = true, BackColor = LumosTheme.Background };
            DarkChrome.Scrollbars(settingsPage);
            var rows = LumosLayout.Column();
            rows.Padding = new Padding(Dpi.S(30), Dpi.S(22), Dpi.S(30), Dpi.S(18));
            var title = LumosLayout.TextLabel("Settings", LumosTheme.Text, 25, true);
            title.Margin = new Padding(0, 0, 0, Dpi.S(20));
            LumosLayout.AddBlock(rows, title);
            LumosLayout.AddBlock(rows, settingsStatus);
            settingsStatus.Hide();

            LumosLayout.AddBlock(rows, LumosLayout.SectionHeading("Startup"));
            autostart.Width = Dpi.S(104);
            LumosLayout.AddBlock(rows, SettingsCard("Start with Windows", "Launch Lumos in the tray when you sign in.", autostart));

            LumosLayout.AddBlock(rows, LumosLayout.SectionHeading("Code plugins"));
            LumosLayout.AddBlock(rows, PluginCard());

            LumosLayout.AddBlock(rows, LumosLayout.SectionHeading("Diagnostics"));
            var diagnostics = new LumosCard { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = new Padding(0, 0, 0, Dpi.S(19)) };
            var tools = LumosLayout.Column();
            tools.BackColor = LumosTheme.Surface;
            var openLog = SettingsButton("Open log", "\uE8B7");
            openLog.Click += delegate
            {
                try
                {
                    Directory.CreateDirectory(Log.Folder);
                    Process.Start("explorer.exe", "\"" + Log.Folder + "\"");
                    LumosLayout.SetBanner(settingsStatus, "");
                }
                catch (Exception ex) { LumosLayout.SetBanner(settingsStatus, "Could not open logs: " + ex.Message); }
            };
            var export = SettingsButton("Export report", "\uE896");
            export.Click += delegate
            {
                export.Enabled = false;
                devices.Export(delegate(string error)
                {
                    export.Enabled = true;
                    LumosLayout.SetBanner(settingsStatus, error ?? "");
                });
            };
            LumosLayout.AddBlock(tools, SettingsRow("Log folder", "View Lumos's activity and device errors.", openLog));
            LumosLayout.AddBlock(tools, new Panel { Height = Math.Max(1, Dpi.S(1)), BackColor = LumosTheme.Border, Margin = new Padding(Dpi.S(16), 0, Dpi.S(16), 0) });
            LumosLayout.AddBlock(tools, SettingsRow("Device report", "Save device names, connection details, and hardware IDs.", export));
            diagnostics.Padding = new Padding(Dpi.S(8));
            diagnostics.Controls.Add(tools);
            LumosLayout.AddBlock(rows, diagnostics);

            LumosLayout.AddBlock(rows, LumosLayout.SectionHeading("About"));
            aboutCard = BuildAboutCard();
            LumosLayout.AddBlock(rows, aboutCard);
            LumosLayout.AddScrollableRows(settingsPage, rows);
            return settingsPage;
        }

        Control BuildAboutCard()
        {
            string build = File.GetLastWriteTime(Application.ExecutablePath).ToString("yyyy-MM-dd HH:mm");
            Version version = typeof(MainForm).Assembly.GetName().Version;
            string prefix = version == null || version.ToString() == "0.0.0.0" ? "" : "v" + version + "  \u00b7  ";
            var card = new LumosCard { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Padding = new Padding(Dpi.S(17)), Margin = Padding.Empty };
            var row = new TableLayoutPanel { Dock = DockStyle.Top, ColumnCount = 2, AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink, BackColor = LumosTheme.Surface, Margin = Padding.Empty };
            row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            row.Controls.Add(new PictureBox { Image = studio.About, Size = studio.About.Size, Anchor = AnchorStyles.Left,
                AccessibleName = "Shadow Studio logo", Margin = new Padding(0, 0, Dpi.S(16), 0) }, 0, 0);
            var copy = LumosLayout.Column();
            LumosLayout.AddBlock(copy, LumosLayout.TextLabel("Lumos", LumosTheme.Text, 15, true));
            LumosLayout.AddBlock(copy, LumosLayout.TextLabel("by Shadow Studio", LumosTheme.Accent, 10, false));
            var details = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Margin = new Padding(0, Dpi.S(5), 0, 0) };
            var info = LumosLayout.TextLabel(prefix + "Build " + build + "  \u00b7  x64", LumosTheme.Muted, 9, false);
            info.Margin = new Padding(0, 0, Dpi.S(16), 0);
            details.Controls.Add(info);
            details.Controls.Add(LumosLayout.TextLabel("\u00A9 2026 Shadow Studio", LumosTheme.Muted, 8.5f, false));
            LumosLayout.AddBlock(copy, details);
            copy.Dock = DockStyle.None;
            copy.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            row.Controls.Add(copy, 1, 0);
            card.Controls.Add(row);
            return card;
        }

        const string PluginWarning = "Lets Lumos load driver and effect DLLs. They run with administrator rights. Only enable this for files you trust.";

        Control PluginCard()
        {
            var plugins = lighting.Plugins;
            var toggle = new LumosButton { Switch = true, AccessibleName = "Allow code plugins",
                AccessibleRole = AccessibleRole.CheckButton, Width = Dpi.S(104) };
            var restart = LumosLayout.MakeBanner();
            restart.Margin = new Padding(Dpi.S(9), Dpi.S(6), Dpi.S(9), Dpi.S(7));
            restart.BackColor = LumosTheme.Selection;
            restart.ForeColor = LumosTheme.Text;
            var card = new LumosCard { Padding = new Padding(Dpi.S(8)), AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = new Padding(0, 0, 0, Dpi.S(19)) };
            var rows = LumosLayout.Column();
            rows.BackColor = LumosTheme.Surface;
            LumosLayout.AddBlock(rows, SettingsRow("Allow code plugins", PluginWarning + " Changes apply on next start.", toggle));
            string count = plugins.Found + (plugins.Found == 1 ? " plugin file" : " plugin files");
            string summary = !plugins.Enabled ? count + " found, not loaded" :
                plugins.Loaded == plugins.Found ? count + " loaded" :
                count + " found, " + plugins.Loaded + " loaded. See log for details.";
            var statusLabel = LumosLayout.TextLabel(summary, LumosTheme.Accent, 9, false);
            statusLabel.Margin = new Padding(Dpi.S(9), 0, Dpi.S(9), Dpi.S(7));
            LumosLayout.AddBlock(rows, statusLabel);
            LumosLayout.AddBlock(rows, restart);
            card.Controls.Add(rows);

            Action update = delegate
            {
                toggle.Selected = settings.AllowCodePlugins;
                toggle.Text = toggle.Selected ? "On" : "Off";
                LumosLayout.SetBanner(restart, toggle.Selected == plugins.Enabled ? "" : "Restart Lumos to apply");
            };
            toggle.Click += delegate
            {
                bool enable = !settings.AllowCodePlugins;
                if (enable && !ConfirmAction("Enable code plugins?", PluginWarning, "Enable")) return;
                settings.AllowCodePlugins = enable;
                try { settings.Save(); }
                catch (Exception ex)
                {
                    settings.AllowCodePlugins = !enable;
                    LumosLayout.SetBanner(settingsStatus, "Could not save plugin settings: " + ex.Message);
                    Log.Problem("Plugin settings", ex.Message);
                    return;
                }
                update();
            };
            update();
            return card;
        }

        void UpdateAutostartSwitch(bool enabled)
        {
            autostart.Selected = enabled;
            autostart.Text = enabled ? "On" : "Off";
        }

        static LumosButton SettingsButton(string text, string icon)
        {
            return new LumosButton { Text = text, Glyph = icon, Width = Dpi.S(145), Height = Dpi.S(40), BackColor = LumosTheme.Surface };
        }

        static Control SettingsCard(string title, string detail, LumosButton action)
        {
            var card = new LumosCard { Padding = new Padding(Dpi.S(8)), AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = new Padding(0, 0, 0, Dpi.S(19)) };
            var row = SettingsRow(title, detail, action);
            row.Dock = DockStyle.Top;
            card.Controls.Add(row);
            return card;
        }

        static Control SettingsRow(string title, string detail, LumosButton action)
        {
            var row = new TableLayoutPanel
            {
                AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, BackColor = LumosTheme.Surface,
                ColumnCount = action == null ? 1 : 2, Margin = Padding.Empty, Padding = new Padding(Dpi.S(9), Dpi.S(7), Dpi.S(9), Dpi.S(7))
            };
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            var copy = LumosLayout.Column();
            copy.Dock = DockStyle.Fill;
            var label = LumosLayout.TextLabel(title, LumosTheme.Text, 11, true);
            label.Margin = new Padding(0, 0, 0, Dpi.S(4));
            var caption = LumosLayout.TextLabel(detail, LumosTheme.Muted, 9, false);
            copy.SizeChanged += delegate { caption.MaximumSize = new Size(copy.ClientSize.Width, 0); };
            LumosLayout.AddBlock(copy, label);
            LumosLayout.AddBlock(copy, caption);
            row.Controls.Add(copy, 0, 0);
            if (action != null)
            {
                row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
                action.Anchor = AnchorStyles.Right;
                action.Height = Dpi.S(40);
                action.Margin = new Padding(Dpi.S(12), 0, 0, 0);
                row.Controls.Add(action, 1, 0);
            }
            return row;
        }
    }
}
