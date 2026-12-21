using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using System.Text.RegularExpressions;

namespace Prism
{
    internal sealed class OpenRgbBridge : IDisposable
    {
        internal sealed class State
        {
            internal readonly OpenRgbController[] Controllers;
            internal readonly string Status;
            private readonly Dictionary<string, OpenRgbController> unique = new Dictionary<string, OpenRgbController>();

            internal State(OpenRgbController[] controllers, string status)
            {
                Controllers = controllers;
                Status = status;
                foreach (var controller in controllers)
                    unique[controller.Identity] = unique.ContainsKey(controller.Identity) ? null : controller;
            }

            internal bool IsUnique(OpenRgbController controller)
            {
                OpenRgbController match;
                return unique.TryGetValue(controller.Identity, out match) && match == controller;
            }
        }

        private sealed class Frame
        {
            internal byte[] Colors;
            internal TaskCompletionSource<bool> Completion;
        }

        private static readonly OpenRgbController[] Empty = new OpenRgbController[0];
        private readonly object gate = new object();
        private readonly Dictionary<OpenRgbController, Frame> pending = new Dictionary<OpenRgbController, Frame>();
        private HashSet<OpenRgbController> allowed = new HashSet<OpenRgbController>();
        private volatile State state = new State(Empty, "Off");
        private bool enabled, suspended, disposed;
        private int port, generation;
        private Thread worker;
        private TcpClient socket;

        internal State Snapshot { get { return state; } }

        internal static bool DuplicatesNative(OpenRgbController controller, IEnumerable<IDevice> devices)
        {
            string location = InterfaceIdentity(controller.Location);
            if (location == null) return false;
            return devices.OfType<ILightingDevicePath>().Any(item =>
                string.Equals(location, InterfaceIdentity(item.InterfacePath), StringComparison.OrdinalIgnoreCase));
        }

        internal static string InterfaceIdentity(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return null;
            path = path.Trim();
            if (path.StartsWith("HID: ", StringComparison.OrdinalIgnoreCase)) path = path.Substring(5).TrimStart();
            if (path.StartsWith(@"\\?\", StringComparison.Ordinal) || path.StartsWith(@"\\.\", StringComparison.Ordinal))
                path = path.Substring(4);
            // Compare the complete interface, including its instance and class GUID.
            return Regex.IsMatch(path, @"^(HID|USB)#VID_[0-9A-F]{4}&PID_[0-9A-F]{4}[^#\s]*#[^#\s]+#\{[0-9A-F-]{36}\}$",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant) ? path : null;
        }

        internal void Configure(bool on, int targetPort)
        {
            lock (gate)
            {
                if (disposed || (enabled == on && (!on || port == targetPort))) return;
                enabled = on;
                port = targetPort;
                generation++;
                DropFrames();
                allowed.Clear();
                Publish(Empty, on ? "Connecting to the local SDK server…" : "Off");
                if (socket != null) socket.Close();
                if (on && worker == null)
                {
                    worker = new Thread(Run) { IsBackground = true, Name = "Lumos OpenRGB SDK" };
                    worker.Start();
                }
                Monitor.PulseAll(gate);
            }
        }

        internal void Suspend(bool value)
        {
            lock (gate)
            {
                suspended = value;
                if (value) DropFrames();
                Monitor.PulseAll(gate);
            }
        }

        internal void Allow(IEnumerable<OpenRgbController> controllers)
        {
            lock (gate)
            {
                allowed = new HashSet<OpenRgbController>(controllers.Where(state.IsUnique));
                foreach (var controller in pending.Keys.Where(item => !allowed.Contains(item)).ToArray())
                {
                    Complete(pending[controller], false);
                    pending.Remove(controller);
                }
            }
        }

        internal bool Queue(OpenRgbController controller, byte[] colors, TaskCompletionSource<bool> completion = null)
        {
            lock (gate)
            {
                if (!IsAllowed(controller)) return false;
                Frame prior;
                if (pending.TryGetValue(controller, out prior))
                {
                    // A queued power-down frame takes priority over an ordinary color update.
                    if (prior.Completion != null && completion == null) return false;
                    Complete(prior, false);
                }
                pending[controller] = new Frame { Colors = colors, Completion = completion };
                Monitor.PulseAll(gate);
                return true;
            }
        }

        private bool IsAllowed(OpenRgbController controller)
        {
            return enabled && !suspended && !disposed && allowed.Contains(controller);
        }

        private void Run()
        {
            while (true)
            {
                int target, attempt;
                TcpClient connection = null;
                lock (gate)
                {
                    while (!disposed && (!enabled || suspended)) Monitor.Wait(gate);
                    if (disposed) return;
                    target = port;
                    attempt = generation;
                }
                try
                {
                    using (connection = new TcpClient(AddressFamily.InterNetwork))
                    {
                        lock (gate)
                        {
                            if (disposed || attempt != generation) continue;
                            socket = connection;
                        }
                        var sdk = new OpenRgbSdk(connection);
                        sdk.Connect(target);
                        Drive(sdk, attempt);
                    }
                }
                catch (Exception ex)
                {
                    // A malformed or unavailable server affects only this optional bridge.
                    lock (gate)
                    {
                        if (attempt == generation && !disposed)
                        {
                            string failure = "OpenRGB SDK unavailable: " + ex.Message;
                            DropFrames();
                            allowed.Clear();
                            Publish(Empty, failure);
                            Log.Changed("OpenRGB SDK", failure);
                        }
                    }
                }
                finally
                {
                    lock (gate)
                    {
                        if (ReferenceEquals(socket, connection)) socket = null;
                        if (!disposed && enabled && attempt == generation) Monitor.Wait(gate, 2000);
                    }
                }
            }
        }

        private void Drive(OpenRgbSdk sdk, int attempt)
        {
            var controllers = new List<OpenRgbController>();
            var direct = new HashSet<OpenRgbController>();
            bool refresh = true;
            while (true)
            {
                lock (gate) if (attempt != generation || disposed) return;
                refresh |= sdk.Poll();
                if (refresh && !sdk.Detecting)
                {
                    controllers = sdk.Controllers(controllers);
                    direct.IntersectWith(controllers);
                    lock (gate)
                    {
                        if (attempt != generation || disposed) return;
                        var current = controllers.ToArray();
                        Publish(current, string.Format("Connected · {0} controller(s)", current.Length));
                        Allow(allowed);
                    }
                    refresh = false;
                }
                KeyValuePair<OpenRgbController, Frame>[] ready;
                lock (gate)
                {
                    if (attempt != generation || disposed) return;
                    if (suspended || sdk.Detecting || pending.Count == 0)
                    {
                        Monitor.Wait(gate, 100);
                        continue;
                    }
                    ready = pending.OrderByDescending(pair => pair.Value.Completion != null).ToArray();
                    pending.Clear();
                }
                try
                {
                    foreach (var pair in ready)
                    {
                        lock (gate) if (attempt != generation || !IsAllowed(pair.Key)) continue;
                        if (direct.Add(pair.Key)) sdk.SetDirect(pair.Key);
                        sdk.SetColors(pair.Key, pair.Value.Colors, pair.Value.Completion != null);
                        Complete(pair.Value, true);
                    }
                }
                finally
                {
                    foreach (var pair in ready) Complete(pair.Value, false);
                }
            }
        }

        private static void Complete(Frame frame, bool success)
        {
            if (frame.Completion != null) frame.Completion.TrySetResult(success);
        }

        private void DropFrames()
        {
            foreach (var frame in pending.Values) Complete(frame, false);
            pending.Clear();
        }

        private void Publish(OpenRgbController[] controllers, string status)
        {
            if (state.Status != status || !state.Controllers.SequenceEqual(controllers))
                state = new State(controllers, status);
        }

        public void Dispose()
        {
            lock (gate)
            {
                if (disposed) return;
                Configure(false, port);
                disposed = true;
                Monitor.PulseAll(gate);
            }
        }

        internal sealed class Device : ILedDevice
        {
            private readonly OpenRgbBridge bridge;
            internal readonly OpenRgbController Controller;
            public DeviceEntry Entry { get; private set; }
            public string Name { get { return Controller.Name; } }
            public string Key { get; private set; }
            public string Detail { get { return Describe(Controller); } }
            public string[] StripNames { get { return new[] { "LEDs" }; } }
            public bool FixedLedCounts { get { return true; } }
            public int DefaultStripLeds { get { return Controller.Leds; } }
            public int MaxFps { get { return 30; } }

            internal Device(OpenRgbBridge bridge, OpenRgbController controller)
            {
                this.bridge = bridge;
                Controller = controller;
                Key = "openrgb-" + Guid.NewGuid().ToString("N");
                Entry = new DeviceEntry { Id = Key, Name = controller.Name, Driver = "openrgb-sdk",
                    Category = "other", Status = DeviceStatus.Experimental };
            }

            internal static string Describe(OpenRgbController controller)
            {
                return string.Format("OpenRGB SDK controller {0} · {1} LEDs", controller.Id, controller.Leds);
            }

            public void Set(Effect effect, byte r, byte g, byte b, byte brightness, int speed)
            {
                SetColor((byte)(r * brightness / 255), (byte)(g * brightness / 255), (byte)(b * brightness / 255));
            }

            public void SetColor(byte r, byte g, byte b) { SetLeds(r, g, b, null); }

            public void SetLeds(byte r, byte g, byte b, byte[][] strips)
            {
                var frame = new byte[Controller.Leds * 3];
                byte[] strip = strips == null || strips.Length == 0 ? null : strips[0];
                for (int i = 0; i < frame.Length; i += 3)
                {
                    frame[i] = r; frame[i + 1] = g; frame[i + 2] = b;
                }
                if (strip != null) Array.Copy(strip, frame, Math.Min(frame.Length, strip.Length / 3 * 3));
                bridge.Queue(Controller, frame);
            }

            public void Off() { bridge.Queue(Controller, new byte[Controller.Leds * 3]); }

            internal void Blackout()
            {
                var done = new TaskCompletionSource<bool>();
                if (!bridge.Queue(Controller, new byte[Controller.Leds * 3], done) || !done.Task.Wait(1000) || !done.Task.Result)
                    throw new IOException("The OpenRGB black frame could not be sent.");
            }

            public void Dispose() { } // The bridge owns the shared socket and queued frames.
        }
    }
}
