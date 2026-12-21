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
        Panel aboutPage;
        Control aboutCard;
        Label openRgbStatus;

        void UpdateOpenRgbStatus()
        {
            if (openRgbStatus != null) openRgbStatus.Text = lighting.OpenRgbStatus;
        }

        Control BuildSettingsPage()
        {
            settingsPage = new Panel { AutoScroll = true, BackColor = LumosTheme.Background };
            DarkChrome.Scrollbars(settingsPage);
            var rows = LumosLayout.Column();
            rows.Padding = new Padding(Dpi.S(22), Dpi.S(20), Dpi.S(22), Dpi.S(18));
            var title = LumosLayout.TextLabel("Settings", LumosTheme.Text, 19, true);
            title.Margin = new Padding(0, 0, 0, Dpi.S(16));
            LumosLayout.AddBlock(rows, title);
            LumosLayout.AddBlock(rows, settingsStatus);
            settingsStatus.Hide();

            LumosLayout.AddBlock(rows, LumosLayout.SectionHeading("Startup"));
            autostart.Width = Dpi.S(104);
            LumosLayout.AddBlock(rows, SettingsCard("Start with Windows", "Launch Lumos in the tray when you sign in.", autostart));

            const string powerLabel = "Turn lights off on shutdown and sleep";
            var power = new LumosButton { Switch = true, Width = Dpi.S(104),
                AccessibleRole = AccessibleRole.CheckButton, AccessibleName = powerLabel,
                Selected = settings.OffOnPowerDown, Text = settings.OffOnPowerDown ? "On" : "Off" };
            power.Click += delegate
            {
                settings.OffOnPowerDown = !settings.OffOnPowerDown;
                try { settings.Save(); }
                catch (Exception ex)
                {
                    settings.OffOnPowerDown = !settings.OffOnPowerDown;
                    LumosLayout.SetBanner(settingsStatus, "Could not save power settings: " + ex.Message);
                    return;
                }
                power.Selected = settings.OffOnPowerDown;
                power.Text = power.Selected ? "On" : "Off";
            };
            LumosLayout.AddBlock(rows, SettingsCard(powerLabel,
                "Also applies on restart and sign-out. Your saved lighting returns on startup or wake.", power));

            LumosLayout.AddBlock(rows, LumosLayout.SectionHeading("Code plugins"));
            LumosLayout.AddBlock(rows, PluginCard());

            const string bridgeLabel = "OpenRGB SDK bridge";
            LumosLayout.AddBlock(rows, LumosLayout.SectionHeading("Lighting bridge"));
            var bridgeToggle = new LumosButton { Switch = true, Width = Dpi.S(104),
                AccessibleRole = AccessibleRole.CheckButton, AccessibleName = bridgeLabel,
                Selected = settings.OpenRgbEnabled, Text = settings.OpenRgbEnabled ? "On" : "Off" };
            bridgeToggle.Click += delegate
            {
                settings.OpenRgbEnabled = !settings.OpenRgbEnabled;
                try { settings.Save(); }
                catch (Exception ex)
                {
                    settings.OpenRgbEnabled = !settings.OpenRgbEnabled;
                    LumosLayout.SetBanner(settingsStatus, "Could not save OpenRGB settings: " + ex.Message);
                    return;
                }
                bridgeToggle.Selected = settings.OpenRgbEnabled;
                bridgeToggle.Text = bridgeToggle.Selected ? "On" : "Off";
                ShowApplyResult(lighting.Apply(settings));
            };
            LumosLayout.AddBlock(rows, SettingsCard(bridgeLabel,
                string.Format("Connect to a running SDK server at 127.0.0.1:{0}. Enable individual controllers in Devices.", settings.OpenRgbPort),
                bridgeToggle));
            openRgbStatus = LumosLayout.TextLabel(lighting.OpenRgbStatus, LumosTheme.Muted, 9, false);
            openRgbStatus.Margin = new Padding(0, 0, 0, Dpi.S(14));
            LumosLayout.AddBlock(rows, openRgbStatus);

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
            var problem = SettingsButton("Report a problem", "\uE90A");
            problem.Width = Dpi.S(196);
            export.Click += delegate { SaveDiagnostics(false, export, problem); };
            problem.Click += delegate { SaveDiagnostics(true, export, problem); };
            LumosLayout.AddBlock(tools, SettingsRow("Log folder", "View Lumos's activity and device errors.", openLog));
            LumosLayout.AddBlock(tools, new Panel { Height = Math.Max(1, Dpi.S(1)), BackColor = LumosTheme.Border, Margin = new Padding(Dpi.S(16), 0, Dpi.S(16), 0) });
            LumosLayout.AddBlock(tools, SettingsRow("Device report", "Save device names, connection details, and hardware IDs.", export));
            LumosLayout.AddBlock(tools, SettingsRow("Problem report", "Save device details and up to 200 recent log lines locally. Nothing is uploaded.", problem));
            diagnostics.Padding = new Padding(Dpi.S(8));
            diagnostics.Controls.Add(tools);
            LumosLayout.AddBlock(rows, diagnostics);
            LumosLayout.AddScrollableRows(settingsPage, rows);
            return settingsPage;
        }

        Control BuildAboutPage()
        {
            aboutPage = new Panel { AutoScroll = true, BackColor = LumosTheme.Background };
            DarkChrome.Scrollbars(aboutPage);
            var rows = LumosLayout.Column();
            rows.Padding = new Padding(Dpi.S(22), Dpi.S(20), Dpi.S(22), Dpi.S(18));
            var title = LumosLayout.TextLabel("About", LumosTheme.Text, 19, true);
            title.Margin = new Padding(0, 0, 0, Dpi.S(16));
            LumosLayout.AddBlock(rows, title);
            aboutCard = BuildAboutCard();
            LumosLayout.AddBlock(rows, aboutCard);
            LumosLayout.AddScrollableRows(aboutPage, rows);
            return aboutPage;
        }

        Control BuildAboutCard()
        {
            string build = File.GetLastWriteTime(Application.ExecutablePath).ToString("yyyy-MM-dd HH:mm");
            string prefix = "v" + AppVersion.Display + "  \u00b7  ";
            var card = new LumosCard { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Padding = new Padding(Dpi.S(17)), Margin = Padding.Empty };
            var row = new TableLayoutPanel { Dock = DockStyle.Top, ColumnCount = 2, AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink, BackColor = LumosTheme.Surface, Margin = Padding.Empty };
            row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            row.Controls.Add(new PictureBox { Image = studio.About, Size = studio.About.Size, Anchor = AnchorStyles.Left,
                AccessibleName = "Shadow Studio logo", Margin = new Padding(0, 0, Dpi.S(16), 0) }, 0, 0);
            var copy = LumosLayout.Column();
            LumosLayout.AddBlock(copy, LumosLayout.TextLabel("Lumos", LumosTheme.Text, 18, true));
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
            var rows = LumosLayout.Column();
            rows.BackColor = LumosTheme.Surface;
            row.Margin = new Padding(0, 0, 0, Dpi.S(14));
            LumosLayout.AddBlock(rows, row);
            LumosLayout.AddBlock(rows, new Panel { Height = Math.Max(1, Dpi.S(1)), BackColor = LumosTheme.Border, Margin = new Padding(Dpi.S(4), 0, Dpi.S(4), Dpi.S(10)) });
            checkUpdates = SettingsButton("Check for updates", "\uE895");
            checkUpdates.Width = Dpi.S(196);
            checkUpdates.Click += delegate { CheckUpdates(true); };
            installUpdate = new LumosButton { Text = "Update", Primary = true, Width = Dpi.S(112), Height = Dpi.S(40), Visible = false,
                Margin = new Padding(Dpi.S(8), 0, 0, 0) };
            installUpdate.Click += delegate { StartUpdateFromAbout(); };
            viewReleaseButton = SettingsButton("View release", "\uE8A7");
            viewReleaseButton.Width = Dpi.S(142);
            viewReleaseButton.Visible = false;
            viewReleaseButton.Margin = new Padding(Dpi.S(8), 0, 0, 0);
            viewReleaseButton.Click += delegate { if (availableRelease != null) OpenRelease(availableRelease.Tag); };
            var updateActions = new FlowLayoutPanel
            {
                AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false,
                BackColor = LumosTheme.Surface, Margin = new Padding(Dpi.S(12), 0, 0, 0), Anchor = AnchorStyles.Right,
            };
            updateActions.Controls.Add(checkUpdates);
            updateActions.Controls.Add(viewReleaseButton);
            updateActions.Controls.Add(installUpdate);
            LumosLayout.AddBlock(rows, SettingsRowWithControl("Updates", "Check GitHub for new versions, including beta releases.", updateActions, out updatesDetail));
            LumosLayout.AddBlock(rows, new Panel { Height = Math.Max(1, Dpi.S(1)), BackColor = LumosTheme.Border, Margin = new Padding(Dpi.S(4), Dpi.S(8), Dpi.S(4), Dpi.S(8)) });
            var automatic = new LumosButton { Switch = true, Width = Dpi.S(104),
                AccessibleRole = AccessibleRole.CheckButton, AccessibleName = "Check for updates automatically",
                Selected = settings.AutoUpdates, Text = settings.AutoUpdates ? "On" : "Off" };
            automatic.Click += delegate
            {
                settings.AutoUpdates = !settings.AutoUpdates;
                try { settings.Save(); }
                catch (Exception ex)
                {
                    settings.AutoUpdates = !settings.AutoUpdates;
                    MessageBox.Show(this, "Could not save update preferences: " + ex.Message, "Lumos");
                    return;
                }
                automatic.Selected = settings.AutoUpdates;
                automatic.Text = automatic.Selected ? "On" : "Off";
                CheckUpdates(false);
            };
            LumosLayout.AddBlock(rows, SettingsRow("Check for updates automatically", "At most once every 24 hours. You always choose when to install.", automatic));
            card.Controls.Add(rows);
            return card;
        }

        void SaveDiagnostics(bool problem, LumosButton export, LumosButton report)
        {
            export.Enabled = report.Enabled = false;
            devices.Export(problem, delegate(string error, bool saved)
            {
                export.Enabled = report.Enabled = true;
                LumosLayout.SetBanner(settingsStatus, error ?? "");
                if (problem && saved && ConfirmAction("Report saved", "Review the file before sharing it. Open GitHub to create an issue? You can attach the file yourself.", "Open GitHub"))
                    OpenLink(WebLinks.Repo + "/issues/new");
            });
        }

        void OpenLink(string url)
        {
            try { WebLinks.Open(url); }
            catch (Exception ex) { MessageBox.Show(this, "Could not open the link: " + ex.Message, "Lumos"); }
        }

        LumosButton checkUpdates;
        LumosButton installUpdate;
        LumosButton viewReleaseButton;
        Label updatesDetail;
        ReleaseInfo availableRelease;
        bool updateDialogOpen;

        void StartUpdateSchedule()
        {
            var timer = new Timer { Interval = 60 * 60 * 1000 };
            timer.Tick += delegate { CheckUpdates(false); };
            Disposed += delegate { timer.Dispose(); };
            tray.BalloonTipClicked += delegate { if (availableRelease != null) ShowUpdateDialog(availableRelease, false); };
            timer.Start();
            CheckUpdates(false);
        }

        void OpenRelease(string tag)
        {
            OpenLink(Updates.ReleasePageUrl(tag));
        }

        void UpdateAboutRow(ReleaseInfo release, string message)
        {
            availableRelease = release;
            if (updatesDetail != null) updatesDetail.Text = message;
            if (installUpdate != null) installUpdate.Visible = release != null && release.CanInstall;
            if (viewReleaseButton != null) viewReleaseButton.Visible = release != null && !release.CanInstall;
        }

        void StartUpdateFromAbout()
        {
            if (availableRelease == null) return;
            ShowUpdateDialog(availableRelease, true);
        }

        void ShowUpdateDialog(ReleaseInfo release, bool startDownloading)
        {
            if (release == null || updateDialogOpen || IsDisposed || Disposing) return;
            updateDialogOpen = true;
            try
            {
                bool hidden = !Visible || WindowState == FormWindowState.Minimized;
                DialogResult result;
                using (var dlg = new UpdateDialog(release, Application.ExecutablePath, hidden, startDownloading,
                    delegate(string skippedTag)
                    {
                        settings.SkippedUpdateTag = skippedTag;
                        try { settings.Save(); } catch (Exception ex) { Log.Warn("Could not save skipped update: " + ex.Message); }
                    },
                    OpenLink))
                {
                    result = !hidden ? dlg.ShowDialog(this) : dlg.ShowDialog();
                }
                if (result == DialogResult.OK)
                {
                    // Close MainForm only after UpdateDialog's modal loop has exited.
                    try { settings.Save(); } catch (Exception ex) { Log.Warn("Could not save settings before update: " + ex.Message); }
                    exiting = true;
                    Close();
                }
            }
            finally { updateDialogOpen = false; }
        }

        async void CheckUpdates(bool manual)
        {
            if (!checkUpdates.Enabled) return;
            long now = DateTime.UtcNow.Ticks;
            if (!manual && !Updates.Due(settings, now)) return;
            checkUpdates.Enabled = false;
            if (manual && updatesDetail != null) updatesDetail.Text = "Checking GitHub for updates...";
            try
            {
                // Persist the attempt before contacting GitHub, including failed checks.
                settings.LastUpdateCheckUtcTicks = now;
                settings.Save();
                ReleaseInfo release = await Updates.CheckReleaseAsync();
                if (IsDisposed || Disposing) return;
                if (release == null)
                {
                    UpdateAboutRow(null, "Lumos is up to date.");
                    if (manual) MessageBox.Show(this, "Lumos is up to date.", "Lumos");
                }
                else
                {
                    string summary = release.CanInstall
                        ? "Lumos " + release.Tag + " is available."
                        : "Lumos " + release.Tag + " is available, but cannot be installed automatically: " + release.InstallProblem;
                    UpdateAboutRow(release, summary);
                    if (!manual && Updates.ShouldNotify(settings, release.Tag))
                        tray.ShowBalloonTip(10000, "Lumos " + release.Tag + " is available", "Click to update Lumos or choose Later.", ToolTipIcon.Info);
                }
            }
            catch (Exception ex)
            {
                Log.Warn("Update check failed: " + ex.Message);
                if (!IsDisposed && !Disposing)
                {
                    if (manual && updatesDetail != null) updatesDetail.Text = "Could not check for updates: " + ex.Message;
                    if (manual) MessageBox.Show(this, "Could not check for updates: " + ex.Message, "Lumos");
                }
            }
            finally { if (!IsDisposed && !Disposing) checkUpdates.Enabled = true; }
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
            Label unused;
            if (action != null)
            {
                action.Anchor = AnchorStyles.Right;
                action.Height = Dpi.S(40);
                action.Margin = new Padding(Dpi.S(12), 0, 0, 0);
            }
            return SettingsRowWithControl(title, detail, action, out unused);
        }

        static Control SettingsRowWithControl(string title, string detail, Control action, out Label captionLabel)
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
            captionLabel = LumosLayout.TextLabel(detail, LumosTheme.Muted, 9, false);
            var caption = captionLabel;
            copy.SizeChanged += delegate
            {
                label.MaximumSize = caption.MaximumSize = new Size(copy.ClientSize.Width, 0);
            };
            LumosLayout.AddBlock(copy, label);
            LumosLayout.AddBlock(copy, caption);
            row.Controls.Add(copy, 0, 0);
            if (action != null)
            {
                row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
                row.Controls.Add(action, 1, 0);
            }
            return row;
        }
    }
}
