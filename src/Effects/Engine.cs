using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Threading;

namespace Prism
{
    // Runs a software effect: one frame thread computes colors at 30 fps, and every device
    // has its own writer thread, so a slow bus (RAM) never holds back a fast one (USB).
    // Each writer respects the device's MaxFps and skips frames it already sent.
    sealed class EffectEngine : IDisposable
    {
        const int FrameMs = 33;

        sealed class Slot
        {
            public IDevice Device;
            public ILedDevice Leds;      // null for single-color devices
            public string Order = "RGB";
            public int[] Counts = new int[0];
            public int Index;
            public int[] Pending;        // ARGB: [main, strip 0 LEDs..., strip 1 LEDs...]
            public int[] PendingCounts;
            public int[] LastSent;
            public bool UseHardware;     // slow device running the effect's built-in equivalent
            public long HardwareState = -1;
            public int Phase;            // degrees: where in the wave the built-in effect starts
            public readonly Stopwatch SinceSync = new Stopwatch();
            public volatile bool HardFailed;
            public string Label;
            public Thread Thread;
        }

        readonly object sync = new object();
        readonly List<Slot> slots = new List<Slot>();
        Timer watchdog;
        Thread frameThread;
        Stopwatch clock; // shared by the frame thread and the writers
        volatile bool stopping;
        IEffect effect;
        volatile int brightness = 100, speed = 5;
        int baseColor = Color.White.ToArgb();

        public IEffect Current { get { return effect; } }
        public bool Running { get { return effect != null; } }

        public bool HasFailures
        {
            get { lock (sync) return slots.Exists(s => s.HardFailed); }
        }

        // Start, watchdog and Stop share the same gate. A stopping generation
        // cannot be revived, even if a timer callback was already queued.
        void CheckWorkers(object state)
        {
            try
            {
                lock (sync)
                {
                    if (stopping || effect == null) return;
                    if (frameThread == null || !frameThread.IsAlive)
                        frameThread = Launch("Lumos effect", FrameLoop, frameThread != null);
                    foreach (var s in slots)
                        if (s.Thread == null || !s.Thread.IsAlive)
                            s.Thread = Launch(s.Label, delegate { Writer(s); }, s.Thread != null);
                }
            }
            catch (Exception ex) { Log.Problem("Effect watchdog", ex.Message); }
        }

        static Thread Launch(string name, ThreadStart run, bool restart)
        {
            if (restart) Log.Problem("Watchdog " + name, "Restarting stopped worker");
            var thread = new Thread(delegate ()
            {
                try { run(); }
                catch (Exception ex) { Log.Problem(name, ex.ToString()); }
            }) { IsBackground = true, Name = name };
            thread.Start();
            return thread;
        }

        public void Start(IEffect fx, List<IDevice> devices, Func<IDevice, string> order, Func<IDevice, int[]> counts, Func<IDevice, int> phase)
        {
            lock (sync)
            {
                if (effect != null) throw new InvalidOperationException("Previous effect is still running");
                clock = Stopwatch.StartNew();
                stopping = false;
                int i = 0;
                foreach (var d in devices)
                {
                    var s = new Slot { Device = d, Leds = d as ILedDevice, Order = order(d), Index = i++ };
                    s.UseHardware = fx is IHardwareEquivalent && s.Leds == null && d.MaxFps <= 10;
                    if (s.Leds != null) s.Counts = counts(d);
                    s.Phase = phase(d);
                    s.Label = "Lumos writer " + d.Key;
                    slots.Add(s);
                }
                effect = fx;
                watchdog = new Timer(CheckWorkers, null, 2000, 2000);
                CheckWorkers(null);
            }
        }

        // Live changes from the sliders and settings, without restarting the effect.
        public void Update(int brightnessPercent, int speedValue, Color color, Func<IDevice, string> order, Func<IDevice, int[]> counts, Func<IDevice, int> phase)
        {
            brightness = Math.Max(0, Math.Min(100, brightnessPercent));
            speed = Math.Max(0, Math.Min(9, speedValue));
            lock (sync)
            {
                baseColor = color.ToArgb();
                foreach (var s in slots)
                {
                    string o = order(s.Device);
                    if (o != s.Order) { s.Order = o; s.LastSent = null; } // resend with the new mapping
                    if (s.Leds != null) s.Counts = counts(s.Device);
                    s.Phase = phase(s.Device);
                }
            }
        }

        // The caller owns the devices until every worker has exited. A timeout
        // leaves the entire generation intact for another join, never for reuse.
        public bool Stop()
        {
            Slot[] all;
            lock (sync)
            {
                if (effect == null) return true;
                stopping = true;
                watchdog.Dispose();
                all = slots.ToArray();
            }
            foreach (var s in all) lock (s) Monitor.PulseAll(s);
            var elapsed = Stopwatch.StartNew();
            if (frameThread != null && !frameThread.Join(1000)) return false;
            foreach (var s in all)
                if (s.Thread != null && !s.Thread.Join(Math.Max(0, 1000 - (int)elapsed.ElapsedMilliseconds))) return false;
            lock (sync)
            {
                slots.Clear();
                frameThread = null;
                effect = null;
            }
            return true;
        }

        // After Stop requests termination the watchdog cannot launch new writers.
        // A timed-out driver must finish its last write before that device goes dark.
        internal Thread WriterFor(IDevice device)
        {
            lock (sync)
            {
                foreach (var slot in slots)
                    if (ReferenceEquals(slot.Device, device)) return slot.Thread;
                return null;
            }
        }

        void FrameLoop()
        {
            IEffect fx = effect;
            var ledFx = fx as ILedEffect;
            using (var inputs = new EffectInputSampler(fx.Inputs))
            while (!stopping)
            {
                try
                {
                    long started = clock.ElapsedMilliseconds;
                    var frame = new EffectFrame { Seconds = clock.Elapsed.TotalSeconds, Speed = speed };
                    Slot[] all;
                    var countsOf = new List<int[]>();
                    lock (sync)
                    {
                        frame.BaseColor = Color.FromArgb(baseColor);
                        all = slots.ToArray();
                        foreach (var s in all) countsOf.Add(s.Counts);
                    }
                    inputs.Fill(frame);
                    int longest = 1;
                    foreach (var cs in countsOf) foreach (int n in cs) longest = Math.Max(longest, n);
                    double level = brightness / 100.0;
                    for (int i = 0; i < all.Length; i++)
                    {
                        try
                        {
                            int[] counts = countsOf[i];
                            int total = 1;
                            foreach (int c in counts) total += c;
                            var colors = new int[total];
                            Color main = fx.ColorFor(frame, i, all.Length);
                            colors[0] = ColorMath.Scale(main, level).ToArgb();
                            int k = 1;
                            foreach (int n in counts)
                                for (int j = 0; j < n; j++)
                                {
                                    Color c = ledFx != null ? ledFx.ColorAt(frame, i, all.Length, j / (double)longest) : main;
                                    colors[k++] = ColorMath.Scale(c, level).ToArgb();
                                }
                            var slot = all[i];
                            lock (slot)
                            {
                                if (stopping) return;
                                slot.Pending = colors;
                                slot.PendingCounts = counts;
                                Monitor.Pulse(slot);
                            }
                        }
                        catch (Exception ex) { Log.Problem("Frame " + all[i].Label, ex.Message); }
                    }
                    int wait = FrameMs - (int)(clock.ElapsedMilliseconds - started);
                    if (wait > 0) Thread.Sleep(wait);
                }
                catch (Exception ex)
                {
                    Log.Problem("Effect frame", ex.ToString());
                    Thread.Sleep(100);
                }
            }
        }

        static bool Same(int[] a, int[] b)
        {
            if (a == null || b == null || a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
            return true;
        }

        void Writer(Slot s)
        {
            var since = Stopwatch.StartNew();
            int errorsInRow = 0;
            while (!stopping)
            {
                try
                {
                    int minMs = 1000 / Math.Max(1, Math.Min(60, s.Device.MaxFps));
                    lock (s)
                    {
                        if (s.Pending == null && !stopping) Monitor.Wait(s, 500);
                        if (stopping || s.Pending == null) continue;
                    }
                    int wait = minMs - (int)since.ElapsedMilliseconds;
                    if (wait > 0) Thread.Sleep(wait);
                    if (stopping) return;
                    int[] colors, counts;
                    lock (s)
                    {
                        colors = s.Pending;
                        counts = s.PendingCounts;
                        s.Pending = null;
                    }
                    WriteFrame(s, since, colors, counts);
                    if (errorsInRow != 0) Log.Resolved(s.Label);
                    errorsInRow = 0;
                    s.HardFailed = false;
                }
                catch (LampArrayUpdateDeferredException)
                {
                    s.LastSent = null;
                    Thread.Sleep(100);
                }
                catch (SmbusBusyException)
                {
                    // Retry the latest frame without counting contention as a device fault.
                    s.LastSent = null;
                    Thread.Sleep(100);
                }
                catch (Exception ex)
                {
                    s.LastSent = null;
                    if (++errorsInRow == 1) Log.Problem(s.Label, ex.ToString());
                    if (errorsInRow >= 3) s.HardFailed = true;
                    Thread.Sleep(300);
                }
            }
        }

        void WriteFrame(Slot s, Stopwatch since, int[] colors, int[] counts)
        {
            if (s.UseHardware)
            {
                // Built-in effect: sent when brightness, speed or sync offset change. A timed
                // device is started exactly when the wave reaches its offset, and restarted
                // once a minute the same way so small timing errors never add up.
                var timed = s.Device as ITimedHardwareEffect;
                int b = brightness, sp = speed, ph;
                lock (sync) ph = s.Phase;
                long state = ((long)b * 16 + sp) * 1000 + ph;
                bool resync = timed != null && s.SinceSync.IsRunning && s.SinceSync.Elapsed.TotalSeconds >= 60;
                if (state == s.HardwareState && !resync) return;
                double cycle = new EffectFrame { Speed = sp }.CycleSeconds;
                if (timed != null)
                {
                    double phaseNow = (clock.Elapsed.TotalSeconds / cycle + ph / 360.0) % 1.0;
                    var target = clock.Elapsed.TotalSeconds + (1.0 - phaseNow) * cycle;
                    while (!stopping && clock.Elapsed.TotalSeconds < target)
                        Thread.Sleep((int)Math.Max(1, Math.Min(50, (target - clock.Elapsed.TotalSeconds) * 1000)));
                    if (stopping) return;
                    if (brightness != b || speed != sp) return; // changed while waiting: start over
                }
                since.Restart();
                Effect hw = ((IHardwareEquivalent)effect).HardwareEffect;
                if (timed != null) timed.SetTimed(hw, (byte)Math.Round(b * 2.55), cycle);
                else s.Device.Set(hw, 255, 255, 255, (byte)Math.Round(b * 2.55), sp);
                s.HardwareState = state;
                s.SinceSync.Restart();
                return;
            }
            string order;
            lock (sync) order = s.Order;
            if (Same(colors, s.LastSent)) return; // unchanged: no bus traffic

            Color main = Color.FromArgb(colors[0]);
            byte c0, c1, c2;
            LightingService.Map(order, main.R, main.G, main.B, out c0, out c1, out c2);
            since.Restart();
            if (s.Leds != null)
            {
                // Strip LEDs use the board's own byte order (read from the controller).
                var strips = new byte[counts.Length][];
                int k = 1;
                for (int h = 0; h < counts.Length; h++)
                {
                    strips[h] = new byte[counts[h] * 3];
                    for (int j = 0; j < counts[h]; j++, k++)
                    {
                        Color c = Color.FromArgb(colors[k]);
                        strips[h][j * 3] = c.R; strips[h][j * 3 + 1] = c.G; strips[h][j * 3 + 2] = c.B;
                    }
                }
                s.Leds.SetLeds(c0, c1, c2, strips);
            }
            else
            {
                s.Device.SetColor(c0, c1, c2);
            }
            s.LastSent = colors;
        }

        public void Dispose()
        {
            Stop();
        }
    }
}
