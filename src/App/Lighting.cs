using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;

namespace Prism
{
    // Built-in drivers and effects only. External DLL plugins are no longer supported.
    sealed class CodePlugins
    {
        public const string UnsupportedMessage = "Code plugins are no longer supported; ignoring DLL files in drivers\\ or effects\\.";
        public readonly Dictionary<string, IDriver> Drivers;
        public readonly List<IEffect> Effects;
        public readonly List<string> Problems = new List<string>();

        public CodePlugins() : this(AppDomain.CurrentDomain.BaseDirectory) { }

        internal CodePlugins(string baseDir)
        {
            Drivers = DriverRegistry.Load(Problems);
            Effects = EffectRegistry.Load(Problems);
            WarnIfExternalDllsPresent(baseDir);
        }

        internal static bool HasExternalDlls(string baseDir)
        {
            if (string.IsNullOrEmpty(baseDir) || !Directory.Exists(baseDir)) return false;
            foreach (string folder in new[] { "drivers", "effects" })
            {
                string dir = Path.Combine(baseDir, folder);
                try
                {
                    if (!Directory.Exists(dir)) continue;
                    if ((File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0) continue;
                    foreach (string entry in Directory.GetFiles(dir, "*.dll", SearchOption.TopDirectoryOnly))
                        if (string.Equals(Path.GetExtension(entry), ".dll", StringComparison.OrdinalIgnoreCase))
                            return true;
                }
                catch { }
            }
            return false;
        }

        internal static bool WarnIfExternalDllsPresent(string baseDir)
        {
            if (!HasExternalDlls(baseDir)) return false;
            Log.Info(UnsupportedMessage);
            return true;
        }
    }

    // Result of one detection pass, for the Devices page.
    sealed class DetectReport
    {
        public readonly List<string> Problems = new List<string>();
        public readonly List<DeviceEntry> ExperimentalOff = new List<DeviceEntry>(); // matched hardware might exist, not enabled
        public readonly List<string> NeedsAdmin = new List<string>();
        public readonly List<DeviceEntry> Excluded = new List<DeviceEntry>(); // the user turned these off
        public readonly Dictionary<string, DeviceEntry> Failed = new Dictionary<string, DeviceEntry>(); // by entry name
        public DeviceEntry BusyScreen;
        public bool LConnectRunning;

        public string ScreenWarning
        {
            get
            {
                if (BusyScreen == null) return "";
                return LConnectRunning ? "L-Connect 3 is using the Lian Li screen."
                    : "The Lian Li screen is in use by another program.";
            }
        }

        public int Entries;
        public int Drivers;
    }

    // Owns every connected device; detects them from the device database, reconnects on
    // failure and serializes all writes. A failing device never blocks the others.
    sealed class LightingService : IDisposable
    {
        readonly object sync = new object();
        readonly string lampArrayTestTarget;
        readonly OpenRgbBridge openRgb = new OpenRgbBridge();
        OpenRgbBridge.State appliedOpenRgb;
        readonly List<IDevice> devices = new List<IDevice>();
        readonly Dictionary<string, string> errors = new Dictionary<string, string>();
        DateTime lastDetect = DateTime.MinValue;
        bool needDetect = true;
        bool disposed;
        public bool RetryPending { get; private set; }
        readonly List<PowerOff> closing = new List<PowerOff>();
        object powerRequest;
        public bool PoweringDown { get { return Volatile.Read(ref powerRequest) != null; } }
        HashSet<string> enabledExperimental = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        EffectEngine engine = new EffectEngine();
        List<IEffect> effects;
        public readonly CodePlugins Plugins;

        public LightingService(string lampArrayTestTarget = null)
        {
            this.lampArrayTestTarget = lampArrayTestTarget;
            PawnSmbus.Report = Log.Info;
            NvI2c.Report = Log.Info;
            Plugins = new CodePlugins();
        }

        void EnsureEffects()
        {
            if (effects != null) return;
            effects = new List<IEffect>(Plugins.Effects);
            CustomFiles.Reload(effects);
        }

        // Keep immutable active definitions across edits, imports and automatic retries.
        // Publish the UI catalog only when the user commits a selection.
        public void UseEffects(List<IEffect> catalog)
        {
            lock (sync) effects = new List<IEffect>(catalog);
        }

        // Mirror the epoch at the engine start boundary, including redetection and wake.
        public readonly System.Diagnostics.Stopwatch EffectClock = new System.Diagnostics.Stopwatch();

        public List<IEffect> Effects
        {
            get
            {
                lock (sync)
                {
                    EnsureEffects();
                    return new List<IEffect>(effects);
                }
            }
        }

        public List<string> EffectProblems { get { lock (sync) return new List<string>(Plugins.Problems); } }

        public DetectReport LastReport { get; private set; }

        public static bool IsAdmin()
        {
            using (var id = WindowsIdentity.GetCurrent())
                return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
        }

        public List<IDevice> Devices
        {
            get { lock (sync) return new List<IDevice>(devices); }
        }

        internal string OpenRgbStatus { get { return openRgb.Snapshot.Status; } }
        internal bool OpenRgbChanged { get { return !ReferenceEquals(appliedOpenRgb, openRgb.Snapshot); } }

        internal OpenRgbController[] OpenRgbCandidates
        {
            get
            {
                lock (sync)
                    return openRgb.Snapshot.Controllers.Where(item => !OpenRgbBridge.DuplicatesNative(item, devices) &&
                        !devices.OfType<OpenRgbBridge.Device>().Any(device => device.Controller == item)).ToArray();
            }
        }

        internal bool IsUniqueOpenRgb(OpenRgbController controller) { return openRgb.Snapshot.IsUnique(controller); }

        internal void ApproveOpenRgb(Settings settings, OpenRgbController controller, bool enable)
        {
            lock (sync)
            {
                if (!enable) settings.OpenRgbApprovals.Remove(controller.Identity);
                else if (controller.Direct && controller.Leds > 0 && IsUniqueOpenRgb(controller) &&
                    !OpenRgbBridge.DuplicatesNative(controller, devices))
                    settings.OpenRgbApprovals.Add(controller.Identity);
            }
        }

        public string Status
        {
            get
            {
                lock (sync)
                {
                    var parts = new List<string>();
                    foreach (var d in devices) parts.Add(d.Name);
                    foreach (var kv in errors) parts.Add(kv.Key + ": " + kv.Value);
                    return parts.Count == 0 ? "No supported device connected" : string.Join("  |  ", parts);
                }
            }
        }

        public bool HasErrors { get { lock (sync) return RetryPending || errors.Count > 0 || engine.HasFailures; } }

        public Dictionary<string, string> DeviceErrors
        {
            get { lock (sync) return new Dictionary<string, string>(errors); }
        }

        // Forces a fresh detection on the next Apply (after enabling a device, for example).
        public void Redetect()
        {
            lock (sync) needDetect = true;
        }

        public void PowerDown(string reason)
        {
            var request = new object();
            if (Interlocked.CompareExchange(ref powerRequest, request, null) != null) return;
            const int budget = 1800;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            // Bound the entire operation, including the lock if a scan is in progress.
            try
            {
                var start = Task.Factory.StartNew(delegate
                {
                    lock (sync)
                    {
                        if (disposed || Volatile.Read(ref powerRequest) != request) return new PowerOff[0];
                        needDetect = true;
                        var jobs = PowerOff.Start(engine, devices);
                        closing.AddRange(jobs);
                        // A blocked writer stays with its stopped generation. A fresh
                        // engine can resume the other devices without waiting for it.
                        if (engine.Running) engine = new EffectEngine();
                        return jobs;
                    }
                }, TaskCreationOptions.LongRunning);
                string result = start.Wait(budget)
                    ? PowerOff.Wait(start.Result, Math.Max(0, budget - (int)clock.ElapsedMilliseconds))
                    : "device access timed out";
                Log.Info(reason + " - lights off: " + result);
            }
            catch (Exception ex) { Log.Warn(reason + " - lights off failed: " + ex.GetBaseException().Message); }
            finally
            {
                if (Volatile.Read(ref powerRequest) == request) openRgb.Suspend(true);
            }
        }

        public void Resume()
        {
            Interlocked.Exchange(ref powerRequest, null);
            openRgb.Suspend(false);
        }

        void Detect(Settings s)
        {
            openRgb.Allow(new OpenRgbController[0]);
            CloseDevices();
            errors.Clear();
            enabledExperimental = new HashSet<string>(s.EnabledExperimental, StringComparer.OrdinalIgnoreCase);
            var excluded = new HashSet<string>(s.ExcludedDevices, StringComparer.OrdinalIgnoreCase);

            closing.RemoveAll(job => !job.Busy);
            var report = new DetectReport();
            var entries = DeviceDatabase.Load(report.Problems);
            var drivers = Plugins.Drivers;
            report.Entries = entries.Count;
            report.Drivers = drivers.Count;
            var context = new DetectContext
            {
                LampArrays = new LampArraySelection(entries, drivers.Keys, lampArrayTestTarget),
                LampArrayProblem = (entry, name, message) =>
                {
                    errors[name] = message;
                    report.Failed[name] = entry;
                    Log.Problem(name, message);
                }
            };

            foreach (var entry in entries)
            {
                if (!context.LampArrays.AllowsEntry(entry)) continue;
                bool lampArray = LampArraySelection.IsLampArray(entry);
                if (lampArray && LampArrayDriver.Collections(context).Count == 0)
                {
                    if (context.LampArrays.IsTest)
                        context.LampArrayProblem(entry, entry.Name, "No HID LampArray collection found for " + lampArrayTestTarget + ".");
                    continue;
                }
                IDriver driver;
                if (!drivers.TryGetValue(entry.Driver, out driver))
                {
                    report.Problems.Add(entry.Id + ": unknown driver '" + entry.Driver + "'");
                    continue;
                }
                if (excluded.Contains(entry.Id))
                {
                    // Excluded by the user: never probed, never written to.
                    report.Excluded.Add(entry);
                    continue;
                }
                if (closing.Exists(job => job.Busy && (job.EntryId == null || job.EntryId == entry.Id)))
                {
                    errors[entry.Name] = "Waiting for the previous connection to close.";
                    report.Failed[entry.Name] = entry;
                    continue;
                }
                if (driver.NeedsAdministrator && !context.IsAdmin)
                {
                    report.NeedsAdmin.Add(entry.Name);
                    continue;
                }
                if ((lampArray || entry.Status == DeviceStatus.Experimental) && !enabledExperimental.Contains(entry.Id) &&
                    !(lampArray && context.LampArrays.IsTest))
                {
                    // Discovery can inspect HID metadata, but feature reports require opt-in.
                    report.ExperimentalOff.Add(entry);
                    continue;
                }
                try
                {
                    foreach (var dev in driver.Detect(entry, context)) devices.Add(dev);
                }
                catch (SmbusBusyException)
                {
                    // A busy probe does not mean the RAM disappeared.
                    RetryPending = true;
                }
                catch (Exception ex)
                {
                    if (driver is LianLiScreenLedDriver && ex is UsbDeviceInUseException)
                    {
                        report.BusyScreen = entry;
                        report.LConnectRunning = LConnect.IsRunning();
                        errors[entry.Name] = report.ScreenWarning + (report.LConnectRunning
                            ? " Open the actions menu to stop L-Connect or exclude the screen."
                            : " Close that program, then choose Auto Detect.");
                    }
                    else errors[entry.Name] = "detection failed (" + ex.Message + ")";
                    report.Failed[entry.Name] = entry;
                    Log.Problem(entry.Name, "detection failed: " + ex);
                }
            }
            LastReport = report;
            var found = new List<string>();
            foreach (var d in devices) { found.Add(d.Name + " [" + d.Detail + "]"); Log.Resolved(d.Name); }
            Log.Changed("Devices", found.Count == 0 ? "none" : string.Join("; ", found));
            if (report.NeedsAdmin.Count > 0) Log.Changed("Needs administrator", string.Join(", ", report.NeedsAdmin));
            foreach (var p in report.Problems) Log.Problem("Database", p);
            lastDetect = DateTime.UtcNow;
            needDetect = RetryPending;
        }

        public bool Apply(Settings s)
        {
            lock (sync)
            {
                if (disposed || PoweringDown) return false;
                openRgb.Configure(s.OpenRgbEnabled && lampArrayTestTarget == null, s.OpenRgbPort);
                RetryPending = false;
                // A writer keeps retrying and can clear a transient failure before
                // this poll. Only sustained hard failures request a new connection.
                if (engine.HasFailures) needDetect = true;

                IEffect fx = null;
                if (!s.Off && s.Brightness > 0 && !string.IsNullOrEmpty(s.SoftwareEffect))
                {
                    EnsureEffects();
                    fx = effects.Find(e => string.Equals(e.Id, s.SoftwareEffect, StringComparison.OrdinalIgnoreCase));
                }

                // Detect on first use, when asked, and retry failed devices at most every 15 s.
                bool redetect = needDetect || (errors.Count > 0 && DateTime.UtcNow - lastDetect > TimeSpan.FromSeconds(15));
                if ((redetect || fx == null || engine.Current != fx) && !StopWorkers()) return false;
                if (redetect) Detect(s);
                if (PoweringDown) return false;
                if (!SyncOpenRgb(s)) return false;

                if (fx != null)
                {
                    errors.Remove("Effect");
                    Func<IDevice, string> order = d => s.OrderFor(d.Key);
                    Func<IDevice, int[]> counts = d => s.StripCounts(d);
                    Func<IDevice, int> phase = d => s.PhaseFor(d.Key);
                    if (!engine.Running)
                    {
                        EffectClock.Restart();
                        engine.Start(fx, devices, order, counts, phase);
                    }
                    engine.Update(s.Brightness, s.Speed, s.Color, order, counts, phase);
                    return errors.Count == 0;
                }

                byte level = (byte)Math.Round(s.Brightness * 2.55);
                bool ok = true;
                foreach (var d in devices.ToArray())
                {
                    if (!Run(d, s.Off, s.Effect, s.Color.R, s.Color.G, s.Color.B, level, s.Speed, s.OrderFor(d.Key)))
                        ok = false;
                }
                return ok && errors.Count == 0;
            }
        }

        private bool SyncOpenRgb(Settings settings)
        {
            var snapshot = openRgb.Snapshot;
            var existing = devices.OfType<OpenRgbBridge.Device>().ToArray();
            var wanted = snapshot.Controllers.Where(controller => controller.Direct && controller.Leds > 0 &&
                snapshot.IsUnique(controller) && settings.OpenRgbApprovals.Contains(controller.Identity) &&
                !OpenRgbBridge.DuplicatesNative(controller, devices)).ToArray();
            openRgb.Allow(wanted);
            if (existing.Length != wanted.Length || existing.Any(device => !wanted.Contains(device.Controller)))
            {
                if (!StopWorkers()) return false;
                foreach (var device in existing)
                {
                    if (wanted.Contains(device.Controller)) continue;
                    devices.Remove(device);
                    device.Dispose();
                }
                foreach (var controller in wanted)
                    if (!existing.Any(device => device.Controller == controller))
                        devices.Add(new OpenRgbBridge.Device(openRgb, controller));
            }
            appliedOpenRgb = snapshot;
            return true;
        }

        bool StopWorkers()
        {
            if (engine.Stop())
            {
                Log.Resolved("Effect shutdown");
                return true;
            }
            // Do not dispose, restart or write static colors while a previous
            // generation is still inside a driver. Retry from the UI timer.
            needDetect = RetryPending = true;
            Log.Problem("Effect shutdown", "Waiting for workers to exit; device access deferred");
            return false;
        }

        // Calibration: raw static color on one device (no channel correction); the others go dark.
        public void ShowRaw(IDevice only, byte r, byte g, byte b)
        {
            lock (sync)
            {
                if (disposed || PoweringDown || !StopWorkers()) return;
                foreach (var d in devices.ToArray())
                {
                    if (d == only) Run(d, false, Effect.Static, r, g, b, 255, 0, "RGB");
                    else Run(d, true, Effect.Static, 0, 0, 0, 0, 0, "RGB");
                }
            }
        }

        // order[k] is the color the device shows for our channel k (0 red, 1 green, 2 blue).
        // To show the wanted color, channel k must carry the wanted value of order[k].
        public static void Map(string order, byte r, byte g, byte b, out byte c0, out byte c1, out byte c2)
        {
            if (!Settings.IsOrder(order)) order = "RGB";
            Func<char, byte> want = ch => ch == 'R' ? r : ch == 'G' ? g : b;
            c0 = want(order[0]); c1 = want(order[1]); c2 = want(order[2]);
        }

        bool Run(IDevice d, bool off, Effect effect, byte r, byte g, byte b, byte level, int speed, string order)
        {
            byte c0, c1, c2;
            Map(order, r, g, b, out c0, out c1, out c2);
            for (int attempt = 0; attempt < 3; attempt++)
            {
                try
                {
                    if (off) d.Off(); else d.Set(effect, c0, c1, c2, level, speed);
                    return true;
                }
                catch (LampArrayUpdateDeferredException)
                {
                    RetryPending = true;
                    return true;
                }
                catch (SmbusBusyException)
                {
                    RetryPending = true;
                    return false;
                }
                catch (Exception ex)
                {
                    if (attempt == 2)
                    {
                        // Drop it; the next detection (within 15 s) reconnects it.
                        errors[d.Name] = "error (" + ex.Message + ")";
                        Log.Problem(d.Name, ex.ToString());
                        devices.Remove(d);
                        try { d.Dispose(); } catch { }
                        return false;
                    }
                    Thread.Sleep(300);
                }
            }
            return false;
        }

        public void Dispose()
        {
            openRgb.Dispose();
            // A confirmed session end must not wait again for a stalled driver.
            // The shutdown workers own the connections until process exit.
            if (PoweringDown) return;
            lock (sync)
            {
                if (disposed) return;
                disposed = true;
                if (!StopWorkers())
                {
                    // On process exit Windows reclaims outstanding native handles.
                    // If the host remains alive, clean up only after a successful join.
                    ThreadPool.QueueUserWorkItem(delegate
                    {
                        while (!engine.Stop()) Thread.Sleep(100);
                        lock (sync) CloseDevices();
                    });
                    return;
                }
                CloseDevices();
            }
        }

        void CloseDevices()
        {
            foreach (var d in devices) { try { d.Dispose(); } catch { } }
            devices.Clear();
        }
    }
}
