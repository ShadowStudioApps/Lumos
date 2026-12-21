using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Prism
{
    // Scans and configures the hardware shown in the Devices page.
    sealed partial class DevicesPanel : UserControl
    {
        readonly LightingService lighting;
        readonly Settings settings;
        readonly Action applyNow;
        readonly Func<Task> redetectScreen;
        bool takingScreen;
        List<ScanItem> lastScan = new List<ScanItem>();
        bool scanning;
        bool scanAgain;

        public bool HasScanned { get; private set; }

        public DevicesPanel(LightingService lighting, Settings settings, Action applyNow, Func<Task> redetectScreen)
        {
            this.lighting = lighting;
            this.settings = settings;
            this.applyNow = applyNow;
            this.redetectScreen = redetectScreen;
            Dock = DockStyle.Fill;
            BuildPage();
        }

        static string Type(string category)
        {
            switch (category)
            {
                case "motherboard": return "Motherboard";
                case "gpu": return "Graphics card";
                case "ram": return "Memory";
                default: return "Other";
            }
        }

        public void Scan()
        {
            if (scanning)
            {
                scanAgain = true;
                return;
            }
            scanning = true;
            HasScanned = true;
            rescan.Enabled = false;
            rescan.Text = "Scanning…";
            var active = lighting.Devices;
            Control dispatcher = FindForm();
            if (dispatcher == null) dispatcher = this;
            var t = new Thread(delegate ()
            {
                List<ScanItem> items;
                try { items = Scanner.Run(active); }
                catch (Exception ex) { items = new List<ScanItem> { new ScanItem { Category = "Scan", Name = "Scan failed", Note = ex.Message } }; }
                if (IsDisposed || !dispatcher.IsHandleCreated) return;
                try { dispatcher.BeginInvoke(new Action(delegate { if (!IsDisposed) CompleteScan(items); })); }
                catch (InvalidOperationException) { } // window closed meanwhile
            });
            t.IsBackground = true;
            t.Start();
        }

        void CompleteScan(List<ScanItem> items)
        {
            lastScan = items;
            scanning = false;
            rescan.Enabled = !takingScreen;
            rescan.Text = "Auto Detect";
            Populate();
            if (scanAgain)
            {
                scanAgain = false;
                Scan();
                return;
            }

            var export = pendingExport;
            pendingExport = null;
            if (export != null) export();
        }

        async void TakeScreen(DeviceEntry entry)
        {
            if (takingScreen || entry == null) return;
            var answer = MessageBox.Show(this,
                "Stop L-Connect 3 and let Lumos control the screen's frame LEDs?\n\n" +
                "L-Connect's screen content and fan or pump control may stop until you start L-Connect again " +
                "or restart Windows. If the app stays open, Lumos will force it to close.",
                "Stop L-Connect 3?", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
            // A scheduled retry can rebuild the card while the confirmation is open.
            var report = lighting.LastReport;
            if (answer != DialogResult.Yes || takingScreen || IsDisposed || report == null ||
                report.BusyScreen == null || report.BusyScreen.Id != entry.Id ||
                !report.LConnectRunning || settings.ExcludedDevices.Contains(entry.Id)) return;

            takingScreen = true;
            cards.Enabled = false;
            rescan.Enabled = false;
            LumosLayout.SetBanner(banner, "Waiting for L-Connect 3 to release the screen...");
            Log.Info("User confirmed stopping L-Connect 3 for " + entry.Id);
            Task detect = null;
            try
            {
                await LConnect.StopAsync();
                if (IsDisposed || Disposing) return;
                LumosLayout.SetBanner(banner, "Checking the Lian Li screen...");
                detect = redetectScreen();
                if (await Task.WhenAny(detect, Task.Delay(15000)) != detect)
                {
                    // A hardware call cannot safely be aborted. Leave the service's
                    // device lock alone and let its normal refresh finish later.
                    LConnect.ObserveLateFailure(detect, "Screen detection");
                    ReportStopFailure("Screen detection timed out. Check the USB connection.");
                    return;
                }
                await detect;
                if (IsDisposed || Disposing) return;
                if (!lighting.Devices.Exists(d => d.Entry.Id == entry.Id))
                    ReportStopFailure("Lumos could not take control of the screen. Check the USB connection and choose Auto Detect.");
                else Log.Info("Lumos took control of the Lian Li screen frame LEDs.");
            }
            catch (Exception ex)
            {
                ReportStopFailure("Could not take control of the screen: " + ex.Message);
            }
            finally
            {
                takingScreen = false;
                if (!IsDisposed && !Disposing)
                {
                    cards.Enabled = true;
                    rescan.Enabled = !scanning;
                    if (detect == null || detect.IsCompleted) Populate();
                    else LumosLayout.SetBanner(banner, "Screen detection is still pending.");
                }
            }
        }

        void ReportStopFailure(string message)
        {
            Log.Error("L-Connect 3: " + message);
            if (!IsDisposed && !Disposing)
                MessageBox.Show(this, message + "\n\nIf fan or pump control stopped, start L-Connect 3 again.",
                    "Lian Li screen", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        // Exclude: Lumos stops talking to this device completely (its lights keep their last
        // state). Include: it is detected and controlled again.
        void ToggleExcluded(DeviceEntry e)
        {
            if (e == null) return;
            if (settings.ExcludedDevices.Contains(e.Id)) settings.ExcludedDevices.Remove(e.Id);
            else
            {
                var answer = MessageBox.Show(this,
                    "Exclude \"" + e.Name + "\" from Lumos?\n\nLumos will stop sending anything to it. Its lights stay as they were until you include it again.",
                    "Exclude device", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                if (answer != DialogResult.Yes) return;
                settings.ExcludedDevices.Add(e.Id);
            }
            Log.Info((settings.ExcludedDevices.Contains(e.Id) ? "Excluded " : "Included ") + e.Id);
            lighting.Redetect();
            applyNow();
            Populate();
            if (LampArraySelection.IsLampArray(e) && settings.ExcludedDevices.Contains(e.Id)) Scan();
        }

        void ToggleExperimental(DeviceEntry e)
        {
            if (e == null || e.Status != DeviceStatus.Experimental) return;
            bool disabling = settings.EnabledExperimental.Contains(e.Id);
            if (disabling)
            {
                settings.EnabledExperimental.Remove(e.Id);
            }
            else
            {
                var answer = MessageBox.Show(this,
                    "\"" + e.Name + "\" has not been tested on real hardware yet.\n\n" +
                    "Lumos will talk to it only with the driver's safe commands, but colors or effects may not work as expected.\n\nEnable it?",
                    "Experimental device", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
                if (answer != DialogResult.Yes) return;
                settings.EnabledExperimental.Add(e.Id);
            }
            lighting.Redetect();
            applyNow();
            Populate();
            if (LampArraySelection.IsLampArray(e) && disabling) Scan();
        }

        // How many LEDs are on each ARGB header: the board cannot report it, and per-LED
        // effects need it to spread colors correctly. 0 leaves a header unused.
        void EditLedCounts(ILedDevice dev)
        {
            if (dev == null || dev.FixedLedCounts) return;
            int[] current = settings.StripCounts(dev);
            using (var dlg = new Form
            {
                Text = "LED counts - " + dev.Name, FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false,
                StartPosition = FormStartPosition.CenterParent, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(Dpi.S(12)),
            })
            {
                var t = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, Dock = DockStyle.Fill };
                t.Controls.Add(new Label { AutoSize = true, MaximumSize = new Size(Dpi.S(380), 0), Margin = new Padding(0, 0, 0, Dpi.S(10)),
                    Text = "Total LEDs connected to each header (for example 3 fans with 16 LEDs = 48). Use 0 for an empty header." });
                t.SetColumnSpan(t.Controls[0], 2);
                var boxes = new NumericUpDown[dev.StripNames.Length];
                for (int i = 0; i < boxes.Length; i++)
                {
                    t.Controls.Add(new Label { Text = dev.StripNames[i], AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, Dpi.S(6), Dpi.S(12), 0) });
                    boxes[i] = new NumericUpDown { Minimum = 0, Maximum = Fusion2.MaxStripLeds, Value = current[i], Width = Dpi.S(90) };
                    t.Controls.Add(boxes[i]);
                }
                var ok = new Button { Text = "Save", DialogResult = DialogResult.OK, AutoSize = true };
                var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, AutoSize = true };
                var buttons = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Dock = DockStyle.Fill, Margin = new Padding(0, Dpi.S(10), 0, 0) };
                buttons.Controls.Add(cancel);
                buttons.Controls.Add(ok);
                t.Controls.Add(buttons);
                t.SetColumnSpan(buttons, 2);
                dlg.Controls.Add(t);
                dlg.AcceptButton = ok;
                dlg.CancelButton = cancel;
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                var counts = new int[boxes.Length];
                for (int i = 0; i < boxes.Length; i++) counts[i] = (int)boxes[i].Value;
                settings.StripLeds[dev.Key] = counts;
            }
            applyNow();
        }

        // Shifts where a device's built-in rainbow starts relative to the wave, live, until its
        // colors line up with the fans. Each change restarts it at the next matching moment.
        void EditSyncOffset(IDevice dev)
        {
            if (!(dev is ITimedHardwareEffect)) return;
            int start = settings.PhaseFor(dev.Key);
            using (var dlg = new Form
            {
                Text = "Sync with wave - " + dev.Name, FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false,
                StartPosition = FormStartPosition.CenterParent, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(Dpi.S(12)),
            })
            {
                var t = new TableLayoutPanel { ColumnCount = 1, AutoSize = true, Dock = DockStyle.Fill };
                t.Controls.Add(new Label { AutoSize = true, MaximumSize = new Size(Dpi.S(420), 0),
                    Text = "With Rainbow wave running, move the slider until this device shows the same colors as the fans at the same moment. It restarts at the next matching moment after each change, so wait a few seconds." });
                var bar = new TrackBar { Minimum = 0, Maximum = 71, TickFrequency = 6, Value = start / 5, Width = Dpi.S(420) };
                var value = new Label { AutoSize = true, Text = start + "°" };
                t.Controls.Add(bar);
                t.Controls.Add(value);
                var ok = new Button { Text = "Done", DialogResult = DialogResult.OK, AutoSize = true, Anchor = AnchorStyles.Right };
                t.Controls.Add(ok);
                dlg.Controls.Add(t);
                dlg.AcceptButton = ok;
                var wait = new System.Windows.Forms.Timer { Interval = 400 };
                wait.Tick += delegate { wait.Stop(); applyNow(); };
                bar.ValueChanged += delegate
                {
                    settings.Phases[dev.Key] = bar.Value * 5;
                    value.Text = bar.Value * 5 + "°";
                    wait.Stop();
                    wait.Start();
                };
                dlg.ShowDialog(this);
                wait.Dispose();
            }
            applyNow();
        }

        // Both reports use the same device scan and one user-selected destination.
        public void Export(bool problem, Action<string, bool> completed)
        {
            if (!HasScanned || scanning)
            {
                pendingExport = delegate { SaveReport(problem, completed); };
                if (!HasScanned) Scan();
                return;
            }
            SaveReport(problem, completed);
        }

        void SaveReport(bool problem, Action<string, bool> completed)
        {
            bool saved = false;
            string error = null;
            try
            {
                using (var dlg = new SaveFileDialog { FileName = problem ? "lumos-problem.txt" : "lumos-devices.txt", Filter = "Text file (*.txt)|*.txt" })
                    if (dlg.ShowDialog(FindForm()) == DialogResult.OK)
                    {
                        File.WriteAllText(dlg.FileName, ProblemReport.Create(ReportText(), problem), Encoding.UTF8);
                        saved = true;
                    }
            }
            catch (Exception ex) { error = "Export failed: " + ex.Message; }
            completed(error, saved);
        }

        // Called after every apply, so cards follow reconnects and errors.
        public void RefreshDevices()
        {
            if (HasScanned && !scanning) Populate();
        }
    }
}
