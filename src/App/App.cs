using System;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

namespace Prism
{
    // Saved lighting state, stored as key=value lines in %APPDATA%\Lumos\settings.ini.
    sealed class Settings
    {
        public Effect Effect = Effect.Static;
        public Color Color = Color.White;
        public int Brightness = 100; // percent
        public int Speed = 5;        // 0 fast .. 9 slow
        public bool Off;
        public bool AllowCodePlugins;
        public bool OpenRgbEnabled;
        public int OpenRgbPort = OpenRgbSdk.DefaultPort;
        public readonly System.Collections.Generic.HashSet<string> OpenRgbApprovals =
            new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase);
        public bool AutoUpdates;
        public bool OffOnPowerDown = true;
        public long LastUpdateCheckUtcTicks;
        // Id of a software effect (Effects\*); empty = the hardware effect above.
        public string SoftwareEffect = "";
        // Channel order per device: the color each device shows for our red, green and blue
        // channels, found with the calibration wizard. "RGB" means no correction.
        // Keyed by device key (see IDevice.Key); stored as order.<key>=XYZ.
        public readonly System.Collections.Generic.Dictionary<string, string> Orders =
            new System.Collections.Generic.Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        // Experimental database entries the user chose to enable.
        public readonly System.Collections.Generic.List<string> EnabledExperimental = new System.Collections.Generic.List<string>();
        // Database entries the user excluded: Lumos does not probe or write to them at all.
        public readonly System.Collections.Generic.List<string> ExcludedDevices = new System.Collections.Generic.List<string>();

        // LED count per strip of addressable devices; stored as leds.<key>=n1,n2.
        public readonly System.Collections.Generic.Dictionary<string, int[]> StripLeds =
            new System.Collections.Generic.Dictionary<string, int[]>(StringComparer.OrdinalIgnoreCase);

        public int[] StripCounts(IDevice d)
        {
            var led = d as ILedDevice;
            if (led == null) return new int[0];
            var result = new int[led.StripNames.Length];
            int[] saved = null;
            if (!led.FixedLedCounts) StripLeds.TryGetValue(d.Key, out saved);
            for (int i = 0; i < result.Length; i++)
                result[i] = saved != null && i < saved.Length ? saved[i] : led.DefaultStripLeds;
            return result;
        }

        // Sync offset in degrees for devices that run a built-in effect in step with the
        // wave (see ITimedHardwareEffect); stored as phase.<key>=deg.
        public readonly System.Collections.Generic.Dictionary<string, int> Phases =
            new System.Collections.Generic.Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        public int PhaseFor(string key)
        {
            int v;
            return Phases.TryGetValue(key, out v) ? v : 0;
        }

        public string OrderFor(string key)
        {
            string v;
            return Orders.TryGetValue(key, out v) ? v : "RGB";
        }

        // Take a stable copy on the UI thread before background redetection.
        public Settings LightingSnapshot()
        {
            var copy = new Settings { Effect = Effect, Color = Color, Brightness = Brightness,
                Speed = Speed, Off = Off, SoftwareEffect = SoftwareEffect, OpenRgbEnabled = OpenRgbEnabled, OpenRgbPort = OpenRgbPort };
            copy.EnabledExperimental.AddRange(EnabledExperimental);
            copy.OpenRgbApprovals.UnionWith(OpenRgbApprovals);
            copy.ExcludedDevices.AddRange(ExcludedDevices);
            foreach (var pair in Orders) copy.Orders.Add(pair.Key, pair.Value);
            foreach (var pair in Phases) copy.Phases.Add(pair.Key, pair.Value);
            foreach (var pair in StripLeds) copy.StripLeds.Add(pair.Key, (int[])pair.Value.Clone());
            return copy;
        }

        public static bool IsOrder(string v)
        {
            return v != null && v.Length == 3 && v.IndexOf('R') >= 0 && v.IndexOf('G') >= 0 && v.IndexOf('B') >= 0;
        }

        static readonly string Dir = LumosData.Folder;
        static readonly string FilePath = Path.Combine(Dir, "settings.ini");

        public static Settings Load()
        {
            var s = new Settings();
            try
            {
                if (!File.Exists(FilePath)) return s;
                foreach (string line in File.ReadAllLines(FilePath))
                {
                    int eq = line.IndexOf('=');
                    if (eq <= 0) continue;
                    string k = line.Substring(0, eq).Trim(), v = line.Substring(eq + 1).Trim();
                    int n;
                    switch (k)
                    {
                        case "effect":
                            Effect e;
                            if (Enum.TryParse(v, out e) && Enum.IsDefined(typeof(Effect), e)) s.Effect = e;
                            break;
                        case "color":
                            if (int.TryParse(v, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out n))
                                s.Color = Color.FromArgb(255, Color.FromArgb(n));
                            break;
                        case "brightness":
                            if (int.TryParse(v, out n)) s.Brightness = Math.Max(0, Math.Min(100, n));
                            break;
                        case "speed":
                            if (int.TryParse(v, out n)) s.Speed = Math.Max(0, Math.Min(9, n));
                            break;
                        case "offOnPowerDown": s.OffOnPowerDown = v != "0"; break;
                        case "autoUpdates": s.AutoUpdates = v == "1"; break;
                        case "lastUpdateCheckUtc":
                            long ticks;
                            if (long.TryParse(v, NumberStyles.None, CultureInfo.InvariantCulture, out ticks)
                                && ticks <= DateTime.MaxValue.Ticks) s.LastUpdateCheckUtcTicks = ticks;
                            break;
                        case "plugins":
                            s.AllowCodePlugins = v == "1";
                            break;
                        case "openRgb": s.OpenRgbEnabled = v == "1"; break;
                        case "openRgbPort":
                            if (int.TryParse(v, out n) && n >= 1 && n <= 65535) s.OpenRgbPort = n;
                            break;
                        case "openRgbApprovals":
                            foreach (string hash in v.Split(','))
                                if (hash.Length == 64 && hash.All(Uri.IsHexDigit)) s.OpenRgbApprovals.Add(hash);
                            break;
                        case "off":
                            s.Off = v == "1";
                            break;
                        case "software":
                            s.SoftwareEffect = v;
                            break;
                        // Pre-database keys, mapped to the device keys of the original three parts.
                        case "order_board":
                            if (IsOrder(v) && !s.Orders.ContainsKey("gigabyte-fusion2-it5711")) s.Orders["gigabyte-fusion2-it5711"] = v;
                            break;
                        case "order_gpu":
                            if (IsOrder(v) && !s.Orders.ContainsKey("gigabyte-rtx5070ti-eagle-oc-ice")) s.Orders["gigabyte-rtx5070ti-eagle-oc-ice"] = v;
                            break;
                        case "order_ram":
                            if (IsOrder(v) && !s.Orders.ContainsKey("kingston-fury-ddr5")) s.Orders["kingston-fury-ddr5"] = v;
                            break;
                        case "experimental":
                            foreach (string id in v.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries))
                                if (!s.EnabledExperimental.Contains(id.Trim())) s.EnabledExperimental.Add(id.Trim());
                            break;
                        case "excluded":
                            foreach (string id in v.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries))
                                if (!s.ExcludedDevices.Contains(id.Trim())) s.ExcludedDevices.Add(id.Trim());
                            break;
                        default:
                            if (k.StartsWith("order.", StringComparison.Ordinal) && IsOrder(v)) s.Orders[k.Substring(6)] = v;
                            else if (k.StartsWith("phase.", StringComparison.Ordinal) && int.TryParse(v, out n))
                                s.Phases[k.Substring(6)] = ((n % 360) + 360) % 360;
                            else if (k.StartsWith("leds.", StringComparison.Ordinal))
                            {
                                var parts = v.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries);
                                var counts = new int[parts.Length];
                                for (int i = 0; i < parts.Length; i++)
                                    counts[i] = int.TryParse(parts[i].Trim(), out n) ? Math.Max(0, Math.Min(Fusion2.MaxStripLeds, n)) : 0;
                                s.StripLeds[k.Substring(5)] = counts;
                            }
                            break;
                    }
                }
            }
            catch
            {
                // A damaged file falls back to defaults.
            }
            // Removed live effects fall back to the hardware Static effect.
            if (string.Equals(s.SoftwareEffect, "music", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(s.SoftwareEffect, "screen", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(s.SoftwareEffect, LibraryEffects.RetiredGalaxyId, StringComparison.OrdinalIgnoreCase))
            {
                s.SoftwareEffect = "";
                s.Effect = Effect.Static;
            }
            // Built-in moving effects became live effects.
            if (string.IsNullOrEmpty(s.SoftwareEffect) && s.Effect == Effect.Pulse) { s.SoftwareEffect = "breathing"; s.Effect = Effect.Static; }
            if (string.IsNullOrEmpty(s.SoftwareEffect) && s.Effect == Effect.Flash) { s.SoftwareEffect = "flash"; s.Effect = Effect.Static; }
            if (string.IsNullOrEmpty(s.SoftwareEffect) && s.Effect == Effect.ColorCycle) { s.SoftwareEffect = "color-cycle"; s.Effect = Effect.Static; }
            if (string.IsNullOrEmpty(s.SoftwareEffect) && s.Effect == Effect.Wave) { s.SoftwareEffect = "rainbow-sync"; s.Effect = Effect.Static; }
            return s;
        }

        public void Save()
        {
            Directory.CreateDirectory(Dir);
            string tmp = FilePath + ".tmp";
            var lines = new System.Collections.Generic.List<string>
            {
                "effect=" + Effect,
                "color=" + (Color.ToArgb() & 0xFFFFFF).ToString("X6"),
                "brightness=" + Brightness,
                "speed=" + Speed,
                "offOnPowerDown=" + (OffOnPowerDown ? "1" : "0"),
                "autoUpdates=" + (AutoUpdates ? "1" : "0"),
                "lastUpdateCheckUtc=" + LastUpdateCheckUtcTicks.ToString(CultureInfo.InvariantCulture),
                "plugins=" + (AllowCodePlugins ? "1" : "0"),
                "openRgb=" + (OpenRgbEnabled ? "1" : "0"),
                "openRgbPort=" + OpenRgbPort,
                "openRgbApprovals=" + string.Join(",", OpenRgbApprovals.OrderBy(hash => hash, StringComparer.Ordinal)),
                "off=" + (Off ? "1" : "0"),
                "software=" + SoftwareEffect,
                "experimental=" + string.Join(",", EnabledExperimental),
                "excluded=" + string.Join(",", ExcludedDevices),
            };
            foreach (var kv in Orders) lines.Add("order." + kv.Key + "=" + kv.Value);
            foreach (var kv in Phases) lines.Add("phase." + kv.Key + "=" + kv.Value);
            foreach (var kv in StripLeds) lines.Add("leds." + kv.Key + "=" + string.Join(",", kv.Value));
            File.WriteAllLines(tmp, lines);
            if (File.Exists(FilePath)) File.Replace(tmp, FilePath, null);
            else File.Move(tmp, FilePath);
        }
    }

    sealed partial class MainForm : Form
    {
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        readonly Settings settings;
        readonly LightingService lighting;
        readonly DevicesPanel devices;
        readonly NotifyIcon tray;
        readonly LumosButton colorButton = new LumosButton { Text = "Pick color", AccessibleName = "Pick color" };
        readonly TextBox hexBox = new TextBox { MaxLength = 7, CharacterCasing = CharacterCasing.Upper };
        readonly LumosButton hexApply = new LumosButton { Text = "Apply", AccessibleName = "Apply hex color" };
        readonly LumosSlider brightness = new LumosSlider("Brightness", 100);
        readonly LumosSlider speed = new LumosSlider("Speed", 9);
        readonly LumosButton autostart = new LumosButton { Switch = true, AccessibleName = "Start with Windows", AccessibleRole = AccessibleRole.CheckButton };
        readonly Label status = LumosLayout.MakeBanner();
        readonly System.Windows.Forms.Timer debounce = new System.Windows.Forms.Timer { Interval = 150 };
        System.Collections.Generic.List<IEffect> softwareEffects;
        // Retries failed devices while a problem is shown.
        readonly System.Windows.Forms.Timer retry = new System.Windows.Forms.Timer { Interval = 15000 };
        bool loading = true;
        bool exiting;
        readonly bool startHidden;

        public MainForm(Settings settings, LightingService lighting, bool startHidden)
        {
            this.settings = settings;
            this.lighting = lighting;
            this.startHidden = startHidden;

            softwareEffects = lighting.Effects;
            activeEffect = softwareEffects.Find(e => IsEffect(e.Id, settings.SoftwareEffect));
            devices = new DevicesPanel(lighting, settings, ApplyNow, RedetectScreenAsync);
            BuildWindow();
            brightness.Value = settings.Brightness;
            speed.Value = settings.Speed;
            UpdateColorButton();
            UpdateLightingControls();
            if (LumosData.IsTest) autostart.Enabled = false;
            else
            {
                MigrateAutostart();
                UpdateAutostartSwitch(IsAutostart());
            }

            brightness.ValueChanged += delegate { if (loading) return; DisplaySettings.Brightness = brightness.Value; Changed(); };
            speed.ValueChanged += delegate { if (loading) return; DisplaySettings.Speed = speed.Value; Changed(); };
            colorButton.Click += delegate { PickColor(); };
            hexApply.Click += delegate { ApplyHex(); };
            hexBox.TextChanged += delegate
            {
                if (draft == null || loading || !showColor) return;
                string hex = hexBox.Text.TrimStart('#');
                int rgb;
                if (hex.Length != 6 || !int.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out rgb)) return;
                draft.Color = Color.FromArgb(255, Color.FromArgb(rgb));
                colorButton.Swatch = draft.Color;
                colorButton.Invalidate();
                UpdateLightingControls();
            };
            hexBox.KeyDown += (sender, e) =>
            {
                if (e.KeyCode != Keys.Enter) return;
                e.SuppressKeyPress = true;
                ApplyHex();
            };
            powerButton.Click += delegate { DisplaySettings.Off = !DisplaySettings.Off; Changed(); };
            autostart.Click += delegate { SetAutostart(!autostart.Selected); };
            debounce.Tick += delegate { debounce.Stop(); ApplyNow(); };
            retry.Tick += delegate { if (!lighting.PoweringDown && lighting.HasErrors) ApplyNow(); };
            retry.Start();
            var openRgbPoll = new System.Windows.Forms.Timer { Interval = 500 };
            openRgbPoll.Tick += delegate
            {
                if (settings.OpenRgbEnabled && !lighting.PoweringDown && lighting.OpenRgbChanged)
                    ShowApplyResult(lighting.Apply(settings));
            };
            openRgbPoll.Start();
            Disposed += delegate { openRgbPoll.Dispose(); };

            var menu = new ContextMenuStrip();
            // Open (the double-click action, so bold), then the lights, then the app itself.
            var openItem = new ToolStripMenuItem("Open Lumos", null, delegate { ShowWindow(); });
            openItem.Font = new Font(menu.Font, FontStyle.Bold);
            menu.Items.Add(openItem);
            menu.Items.Add(new ToolStripSeparator());
            // One item for the lights: it offers only the action that makes sense right now.
            var powerItem = new ToolStripMenuItem("Turn off", null, delegate { settings.Off = !settings.Off; ApplyNow(); });
            menu.Items.Add(powerItem);
            menu.Opening += delegate { powerItem.Text = settings.Off ? "Turn lights on" : "Turn lights off"; };
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Restart Lumos", null, delegate { RestartApp(); });
            menu.Items.Add("Exit", null, delegate { exiting = true; Close(); });
            var trayIcon = LumosIcons.Load(SystemInformation.SmallIconSize);
            tray = new NotifyIcon { Icon = trayIcon, Text = "Lumos", ContextMenuStrip = menu, Visible = true };
            Disposed += delegate { tray.Dispose(); trayIcon.Dispose(); menu.Dispose(); };
            tray.DoubleClick += delegate { ShowWindow(); };

            // The controller loses its state on sleep; reapply when the PC wakes up.
            SystemEvents.PowerModeChanged += OnPowerModeChanged;

            if (startHidden)
            {
                ShowInTaskbar = false;
                WindowState = FormWindowState.Minimized;
            }
            loading = false;
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            if (startHidden && !ShowInTaskbar) Hide();
            ApplyNow();
            ScheduleLightingReapply(20000, "startup");
            ScheduleLightingReapply(60000, "startup");
            StartUpdateSchedule();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (!exiting && e.CloseReason == CloseReason.UserClosing)
            {
                // Closing the window keeps Lumos running in the tray.
                e.Cancel = true;
                Hide();
                return;
            }
            SystemEvents.PowerModeChanged -= OnPowerModeChanged;
            tray.Visible = false;
            base.OnFormClosing(e);
        }

        void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
        {
            if (e.Mode == PowerModes.Suspend)
            {
                if (settings.OffOnPowerDown) lighting.PowerDown("Sleep");
                else Log.Info("PC going to sleep");
            }
            if (e.Mode != PowerModes.Resume) return;
            lighting.Resume();
            Log.Info("PC woke up");
            BeginInvoke(new Action(delegate
            {
                ScheduleLightingReapply(3000, "resume");
                ScheduleLightingReapply(20000, "resume");
            }));
        }

        void ScheduleLightingReapply(int delayMs, string reason)
        {
            var timer = new System.Windows.Forms.Timer { Interval = delayMs };
            timer.Tick += delegate
            {
                timer.Stop();
                timer.Dispose();
                if (IsDisposed || Disposing || lighting.PoweringDown) return;
                Log.Info(string.Format("Reapplying lighting ({0}, {1} s retry)", reason, delayMs / 1000));
                lighting.Redetect();
                ApplyNow();
            };
            timer.Start();
        }

        // Starts a second copy that waits for this one to exit, then closes this one cleanly
        // (lighting threads are stopped and devices released before the new copy takes over).
        // A copy started while the window is hidden or minimized stays in the tray.
        void RestartApp()
        {
            try
            {
                var args = new System.Text.StringBuilder("--restart " + System.Diagnostics.Process.GetCurrentProcess().Id);
                if (!Visible || WindowState == FormWindowState.Minimized) args.Append(" --hidden");
                if (Array.IndexOf(Environment.GetCommandLineArgs(), "--test-profile") >= 0) args.Append(" --test-profile");
                foreach (string arg in Environment.GetCommandLineArgs())
                    if (arg.StartsWith(LampArraySelection.TestSwitch, StringComparison.OrdinalIgnoreCase))
                        args.Append(" ").Append(arg);
                var psi = new System.Diagnostics.ProcessStartInfo(Application.ExecutablePath, args.ToString())
                {
                    UseShellExecute = false,
                    WorkingDirectory = AppDomain.CurrentDomain.BaseDirectory
                };
                System.Diagnostics.Process.Start(psi);
            }
            catch (Exception ex)
            {
                Log.Error("Could not restart Lumos", ex);
                return;
            }
            Log.Info("Restarting Lumos");
            exiting = true;
            Close();
        }

        // A restarted copy waits for the previous one to finish so the single-instance
        // lock and the device handles are free.
        internal static void WaitForPreviousInstance(string[] args)
        {
            int index = Array.IndexOf(args, "--restart");
            int pid;
            if (index < 0 || index + 1 >= args.Length || !int.TryParse(args[index + 1], out pid)) return;
            try
            {
                using (var previous = System.Diagnostics.Process.GetProcessById(pid))
                {
                    if (previous.ProcessName.Equals(System.Diagnostics.Process.GetCurrentProcess().ProcessName, StringComparison.OrdinalIgnoreCase))
                        previous.WaitForExit(15000);
                }
            }
            catch { } // the previous copy is already gone
        }

        void ShowWindow()
        {
            ShowInTaskbar = true;
            Show();
            WindowState = FormWindowState.Normal;
            Activate();
        }

        void Changed()
        {
            if (loading) return;
            UpdateLightingControls();
            if (draft != null) return;
            debounce.Stop();
            debounce.Start();
        }

        async Task RedetectScreenAsync()
        {
            Settings snapshot = settings.LightingSnapshot();
            // The retry poll also takes the device lock. Do not block the UI on
            // that lock while the background detection is in progress.
            retry.Stop();
            try
            {
                bool ok = await Task.Run(delegate
                {
                    lighting.Redetect();
                    return lighting.Apply(snapshot);
                });
                if (!IsDisposed && !Disposing) ShowApplyResult(ok);
            }
            finally
            {
                if (!IsDisposed && !Disposing) retry.Start();
            }
        }

        void ApplyNow()
        {
            if (lighting.PoweringDown) return;
            ShowApplyResult(lighting.Apply(settings));
            try { settings.Save(); }
            catch (Exception ex) { LumosLayout.SetBanner(status, "Settings not saved: " + ex.Message); Log.Problem("Settings", ex.Message); }
        }

        void ShowApplyResult(bool ok)
        {
            UpdateOpenRgbStatus();
            retry.Interval = lighting.RetryPending ? 1000 : 15000;
            preview.Configure(lighting.Devices, settings);
            UpdateLightingControls();
            bool anyError = !ok || lighting.HasErrors;
            devices.RefreshDevices();
            var report = lighting.LastReport;
            string warning = anyError ? "A device needs attention. See Devices for details." : "";
            if (report != null && report.BusyScreen != null) warning = report.ScreenWarning + " See Devices.";
            LumosLayout.SetBanner(status, warning);
        }
        void PickColor()
        {
            using (var dlg = new ColorDialog { Color = DisplaySettings.Color, FullOpen = true })
            {
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                DisplaySettings.Color = dlg.Color;
                DisplaySettings.Off = false;
                UpdateColorButton();
                Changed();
            }
        }

        // Accepts #RRGGBB, RRGGBB or the short #RGB form.
        bool ApplyHex()
        {
            string t = hexBox.Text.Trim().TrimStart('#');
            if (t.Length == 3) t = new string(new[] { t[0], t[0], t[1], t[1], t[2], t[2] });
            int value;
            if (t.Length != 6 || !int.TryParse(t, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value))
            {
                LumosLayout.SetBanner(status, "Invalid color code. Use #RRGGBB, for example #FF8040.");
                return false;
            }
            DisplaySettings.Color = Color.FromArgb(255, Color.FromArgb(value));
            DisplaySettings.Off = false;
            UpdateColorButton();
            if (draft == null) ApplyNow(); else UpdateLightingControls();
            return true;
        }

        void UpdateColorButton()
        {
            colorButton.Swatch = DisplaySettings.Color;
            colorButton.Invalidate();
            hexBox.Text = "#" + (DisplaySettings.Color.ToArgb() & 0xFFFFFF).ToString("X6");
        }
        // Autostart uses a logon task with highest privileges: Lumos runs as administrator
        // (needed for the RAM), and a plain Run key cannot start an elevated program.
        const string TaskName = "Lumos";
        const string LegacyTaskName = "Prism";

        static int Schtasks(string args)
        {
            var psi = new System.Diagnostics.ProcessStartInfo("schtasks.exe", args)
            {
                CreateNoWindow = true, UseShellExecute = false,
                RedirectStandardOutput = true, RedirectStandardError = true,
            };
            using (var p = System.Diagnostics.Process.Start(psi))
            {
                p.StandardOutput.ReadToEnd();
                p.StandardError.ReadToEnd();
                p.WaitForExit(15000);
                return p.HasExited ? p.ExitCode : -1;
            }
        }

        static bool IsAutostart()
        {
            return Schtasks("/Query /TN " + TaskName) == 0;
        }

        static int RegisterAutostart()
        {
            string user = Environment.UserDomainName + "\\" + Environment.UserName;
            string run = "\\\"" + Application.ExecutablePath + "\\\" --hidden";
            return Schtasks("/Create /F /TN " + TaskName + " /SC ONLOGON /DELAY 0000:10 /RL HIGHEST /IT /RU \"" + user + "\" /TR \"" + run + "\"");
        }

        void SetAutostart(bool on)
        {
            try
            {
                int code = on ? RegisterAutostart() : Schtasks("/Delete /F /TN " + TaskName);
                if (code != 0) { LumosLayout.SetBanner(settingsStatus, "Autostart error: schtasks exit code " + code); Log.Error("Autostart: schtasks exit code " + code); }
                else { UpdateAutostartSwitch(on); LumosLayout.SetBanner(settingsStatus, ""); Log.Info("Autostart " + (on ? "on" : "off")); }
            }
            catch (Exception ex)
            {
                LumosLayout.SetBanner(settingsStatus, "Autostart error: " + ex.Message);
                Log.Error("Autostart", ex);
            }
        }

        // Leave the legacy startup entry in place until the new logon task is registered.
        void MigrateAutostart()
        {
            try
            {
                bool legacyTask = Schtasks("/Query /TN " + LegacyTaskName) == 0;
                using (var k = Registry.CurrentUser.OpenSubKey(RunKey, true))
                {
                    bool legacyRun = k != null && k.GetValue(LegacyTaskName) != null;
                    if (!legacyTask && !legacyRun) return;

                    int result = RegisterAutostart();
                    if (result != 0)
                    {
                        ReportAutostartMigrationError("Could not create the Lumos logon task (exit code " + result + "). The legacy startup entry was kept.");
                        return;
                    }
                    Log.Info("Created Lumos logon task during autostart migration.");

                    if (legacyTask)
                    {
                        result = Schtasks("/Delete /F /TN " + LegacyTaskName);
                        if (result != 0) ReportAutostartMigrationError("Lumos starts with Windows, but the Prism task could not be removed (exit code " + result + ").");
                        else Log.Info("Removed legacy Prism logon task.");
                    }
                    if (legacyRun)
                    {
                        k.DeleteValue(LegacyTaskName, false);
                        Log.Info("Removed legacy Prism Run entry.");
                    }
                }
            }
            catch (Exception ex) { ReportAutostartMigrationError("Autostart migration failed: " + ex.Message); }
        }

        void ReportAutostartMigrationError(string message)
        {
            LumosLayout.SetBanner(settingsStatus, message);
            Log.Problem("Autostart", message);
        }
    }

    // Pixel scaling for high-DPI screens (the process is DPI aware, so sizes are in real pixels).
    static class Dpi
    {
        public static readonly float Scale;

        static Dpi()
        {
            using (var g = Graphics.FromHwnd(IntPtr.Zero)) Scale = g.DpiX / 96f;
        }

        public static int S(int value)
        {
            return (int)Math.Round(value * Scale);
        }
    }

    static class Program
    {
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern bool SetProcessDPIAware();

        // Environment.OSVersion reports 6.2 to programs without a compatibility manifest.
        internal static string WindowsBuild()
        {
            try
            {
                using (var k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion"))
                    return k == null ? "?" : k.GetValue("CurrentBuildNumber") + "." + k.GetValue("UBR");
            }
            catch { return "?"; }
        }

        [STAThread]
        static void Main(string[] args)
        {
            string lampArrayTestTarget = null;
            foreach (string arg in args)
            {
                if (!arg.StartsWith("--test-lamparray", StringComparison.OrdinalIgnoreCase)) continue;
                try
                {
                    if (!arg.StartsWith(LampArraySelection.TestSwitch, StringComparison.OrdinalIgnoreCase) ||
                        lampArrayTestTarget != null)
                        throw new FormatException("Use one --test-lamparray=VID:PID argument.");
                    string target = arg.Substring(LampArraySelection.TestSwitch.Length);
                    LampArraySelection.ParseTarget(target);
                    if (!LumosData.IsTest)
                        throw new InvalidOperationException("LampArray test mode requires a test build or --test-profile.");
                    lampArrayTestTarget = target;
                }
                catch (Exception ex)
                {
                    MessageBox.Show(ex.Message, "Lumos", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    return;
                }
            }
            MainForm.WaitForPreviousInstance(args);
            bool legacyCreated, created;
            // Reserve the old name first. The old executable also refuses to start if it exists.
            using (var legacyMutex = new Mutex(true, @"Local\Prism.SingleInstance", out legacyCreated))
            using (var mutex = new Mutex(true, @"Local\Lumos.SingleInstance", out created))
            {
                if (!legacyCreated || !created)
                {
                    if (lampArrayTestTarget != null)
                        MessageBox.Show("Exit Lumos or Prism from the tray before starting a LampArray test.",
                            "Lumos", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }
                try
                {
                    if (LumosData.MigrateFromPrism()) Log.Info("Copied Prism settings, device overrides, and available logs to Lumos.");
                }
                catch (Exception ex)
                {
                    MessageBox.Show("Could not copy the existing Prism data. Lumos will retry on the next launch.\n\n" + ex.Message,
                        "Lumos", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    return;
                }
                Log.Info(string.Format("Lumos started (v{0}, build {1:yyyy-MM-dd HH:mm}, Windows {2}, administrator: {3})",
                    AppVersion.Display, File.GetLastWriteTime(Application.ExecutablePath), WindowsBuild(), LightingService.IsAdmin()));
                // Any unhandled error is written to the log before Windows ends the program.
                Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
                Application.ThreadException += (sender, e) => Log.Error("Unhandled error in the window", e.Exception);
                AppDomain.CurrentDomain.UnhandledException += (sender, e) =>
                    Log.Error("Crash" + (e.IsTerminating ? " (Lumos is closing)" : ""), e.ExceptionObject as Exception ?? new Exception(Convert.ToString(e.ExceptionObject)));
                SetProcessDPIAware(); // crisp text on scaled displays
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                bool hidden = Array.IndexOf(args, "--hidden") >= 0;
                var settings = Settings.Load();
                using (var lighting = new LightingService(settings.AllowCodePlugins, lampArrayTestTarget))
                    Application.Run(new MainForm(settings, lighting, hidden));
                Log.Info("Lumos closed");
            }
        }
    }
}
