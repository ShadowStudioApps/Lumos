using System;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Windows.Forms;

namespace Prism
{
    sealed class UpdateDialog : Form
    {
        readonly ReleaseInfo release;
        readonly string runningExe;
        readonly bool isPortable;
        readonly bool startHidden;
        readonly Action<string> onLater;
        readonly Action<string> onOpenLink;
        readonly bool startDownloading;

        readonly Label heading;
        readonly Label message;
        readonly ProgressBarPanel progress;
        readonly Label progressText;
        readonly FlowLayoutPanel buttons;
        readonly LumosButton primaryButton;
        readonly LumosButton secondaryButton;
        readonly LumosButton viewButton;

        CancellationTokenSource cts;
        bool downloading;
        bool launched;
        bool failed;

        public UpdateDialog(ReleaseInfo release, string runningExe, bool startHidden, bool startDownloading,
            Action<string> onLater, Action<string> onOpenLink)
        {
            this.release = release;
            this.runningExe = runningExe;
            this.isPortable = !SecureInstall.IsInstalledPath(runningExe, SecureInstall.InstalledExePath);
            this.startHidden = startHidden;
            this.startDownloading = startDownloading;
            this.onLater = onLater;
            this.onOpenLink = onOpenLink;

            Text = "Lumos Update";
            FormBorderStyle = FormBorderStyle.None;
            AutoScaleMode = AutoScaleMode.None;
            ShowInTaskbar = startHidden;
            StartPosition = startHidden ? FormStartPosition.CenterScreen : FormStartPosition.CenterParent;
            BackColor = LumosTheme.Border;
            ForeColor = LumosTheme.Text;
            Padding = new Padding(1);
            ClientSize = new Size(Dpi.S(460), Dpi.S(210));
            KeyPreview = true;

            var rows = LumosLayout.Column();
            rows.BackColor = LumosTheme.Background;
            rows.Padding = new Padding(Dpi.S(22));

            heading = LumosLayout.SectionHeading("Lumos " + release.Tag + " is available");
            LumosLayout.AddBlock(rows, heading);

            string upgradeProblem = null;
            bool canUpgrade = release.CanInstall && (LumosData.IsTest || Updates.CanUpgradeTarget(release, SecureInstall.InstalledExePath, out upgradeProblem));
            string body;
            if (!release.CanInstall)
                body = release.InstallProblem + " You can open the release page on GitHub instead.";
            else if (!canUpgrade)
                body = upgradeProblem;
            else if (isPortable)
                body = "Download and install Lumos " + release.Tag + " to " + SecureInstall.InstalledDir
                    + "? Your portable copy will not be changed or deleted, and Lumos will restart from the installed folder.";
            else
                body = "Download and install Lumos " + release.Tag + " now? Lumos will close, verify the download, replace itself, and restart automatically.";
            message = LumosLayout.TextLabel(body, LumosTheme.Muted, 10, false);
            message.UseMnemonic = false;
            message.MaximumSize = new Size(Dpi.S(412), 0);
            message.Margin = new Padding(0, 0, 0, Dpi.S(12));
            LumosLayout.AddBlock(rows, message);

            progress = new ProgressBarPanel { Height = Dpi.S(10), Visible = false, Margin = new Padding(0, 0, 0, Dpi.S(6)) };
            LumosLayout.AddBlock(rows, progress);

            progressText = LumosLayout.TextLabel("", LumosTheme.Muted, 9, false);
            progressText.Visible = false;
            progressText.Margin = new Padding(0, 0, 0, Dpi.S(10));
            LumosLayout.AddBlock(rows, progressText);

            buttons = new FlowLayoutPanel
            {
                FlowDirection = FlowDirection.RightToLeft,
                AutoSize = true,
                Margin = new Padding(0, Dpi.S(10), 0, 0),
                BackColor = LumosTheme.Background,
            };

            primaryButton = new LumosButton { Text = "Update", Primary = true, Size = new Size(Dpi.S(112), Dpi.S(38)) };
            secondaryButton = new LumosButton { Text = "Later", Size = new Size(Dpi.S(112), Dpi.S(38)) };
            viewButton = new LumosButton { Text = "View release", Size = new Size(Dpi.S(126), Dpi.S(38)) };

            primaryButton.Visible = canUpgrade;
            viewButton.Visible = !release.CanInstall;

            primaryButton.Click += delegate { BeginUpdate(); };
            secondaryButton.Click += delegate { HandleSecondary(); };
            viewButton.Click += delegate { if (onOpenLink != null) onOpenLink(release.PageUrl); };

            buttons.Controls.Add(primaryButton);
            buttons.Controls.Add(viewButton);
            buttons.Controls.Add(secondaryButton);
            LumosLayout.AddBlock(rows, buttons);

            Controls.Add(rows);
            AcceptButton = canUpgrade ? primaryButton : (viewButton.Visible ? viewButton : secondaryButton);
            CancelButton = secondaryButton;

            Load += delegate
            {
                ClientSize = new Size(ClientSize.Width, rows.Height + 2);
                if (startDownloading && canUpgrade) BeginUpdate();
            };
            FormClosing += delegate
            {
                if (cts != null)
                {
                    cts.Cancel();
                    cts.Dispose();
                    cts = null;
                }
            };
            Shown += delegate
            {
                if (startHidden) Activate();
            };

            rows.Layout += delegate
            {
                if (IsHandleCreated) ClientSize = new Size(ClientSize.Width, rows.Height + 2);
            };
        }

        void HandleSecondary()
        {
            if (downloading)
            {
                if (cts != null) cts.Cancel();
                return;
            }
            if (!launched && !failed && !progress.Visible && onLater != null) onLater(release.Tag);
            DialogResult = DialogResult.Cancel;
            Close();
        }

        async void BeginUpdate()
        {
            if (downloading || launched) return;
            if (LumosData.IsTest)
            {
                ShowFailure("Self-update is disabled in test builds.");
                return;
            }
            if (!release.CanInstall)
            {
                ShowFailure(release.InstallProblem ?? "This release cannot be installed automatically.");
                return;
            }

            downloading = true;
            heading.Text = "Updating Lumos";
            message.Text = "Downloading Lumos " + release.Tag + " from GitHub...";
            progress.Value = 0;
            progress.Visible = true;
            progressText.Text = "Connecting...";
            progressText.Visible = true;
            primaryButton.Visible = false;
            viewButton.Visible = false;
            secondaryButton.Text = "Cancel";
            AcceptButton = null;

            cts = new CancellationTokenSource();
            string staged = null;
            try
            {
                staged = await Updates.DownloadAsync(release, delegate(long done, long total)
                {
                    if (IsDisposed || Disposing) return;
                    try
                    {
                        BeginInvoke(new Action(delegate
                        {
                            if (IsDisposed || Disposing) return;
                            if (total > 0)
                            {
                                double pct = Math.Min(1.0, Math.Max(0.0, done / (double)total));
                                progress.Value = pct;
                                progressText.Text = string.Format("{0:0.0} / {1:0.0} MB ({2}%)",
                                    done / (1024.0 * 1024.0), total / (1024.0 * 1024.0), (int)Math.Round(pct * 100.0));
                            }
                            else
                            {
                                progressText.Text = string.Format("{0:0.0} MB downloaded", done / (1024.0 * 1024.0));
                            }
                        }));
                    }
                    catch (InvalidOperationException) { }
                }, cts.Token);

                if (IsDisposed || Disposing)
                {
                    Updates.CleanupStage(staged);
                    return;
                }

                progress.Value = 1.0;
                message.Text = "Verified SHA-256 checksum. Starting updater and closing Lumos...";
                progressText.Text = "SHA-256 OK";
                secondaryButton.Enabled = false;

                string[] launchArgs = startHidden ? new[] { "--hidden" } : null;
                Updates.LaunchInstaller(staged, release, System.Diagnostics.Process.GetCurrentProcess().Id, launchArgs);
                launched = true;
                downloading = false;
                DialogResult = DialogResult.OK;
                Close();
            }
            catch (OperationCanceledException)
            {
                if (!string.IsNullOrEmpty(staged)) Updates.CleanupStage(staged);
                downloading = false;
                if (!IsDisposed && !Disposing)
                {
                    DialogResult = DialogResult.Cancel;
                    Close();
                }
            }
            catch (Exception ex)
            {
                if (!string.IsNullOrEmpty(staged)) Updates.CleanupStage(staged);
                Log.Warn("Update install failed: " + ex.Message);
                downloading = false;
                if (!IsDisposed && !Disposing) ShowFailure(ex.Message);
            }
        }

        void ShowFailure(string error)
        {
            failed = true;
            heading.Text = "Update failed";
            message.Text = error + " Nothing was changed.";
            progress.Visible = false;
            progressText.Visible = false;
            primaryButton.Visible = false;
            viewButton.Visible = true;
            viewButton.Text = "Open releases";
            secondaryButton.Enabled = true;
            secondaryButton.Text = "Close";
            AcceptButton = secondaryButton;
        }

        sealed class ProgressBarPanel : Control
        {
            double value;
            public double Value
            {
                get { return value; }
                set
                {
                    double clamped = Math.Max(0.0, Math.Min(1.0, value));
                    if (Math.Abs(this.value - clamped) < 0.001) return;
                    this.value = clamped;
                    Invalidate();
                }
            }

            public ProgressBarPanel()
            {
                SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                var g = e.Graphics;
                g.Clear(Parent == null ? LumosTheme.Background : Parent.BackColor);
                LumosTheme.Rounded(g, ClientRectangle, Dpi.S(5), LumosTheme.Field, LumosTheme.ControlBorder);
                int fillW = (int)Math.Round((Width - 2) * value);
                if (fillW >= 4)
                    LumosTheme.Rounded(g, new Rectangle(1, 1, fillW, Math.Max(2, Height - 2)), Dpi.S(4), LumosTheme.Accent, Color.Empty);
            }
        }
    }
}
