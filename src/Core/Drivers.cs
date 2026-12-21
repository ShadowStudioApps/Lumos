using System;
using System.Collections.Generic;
using System.Security.Principal;

namespace Prism
{
    // A complete Windows interface path identifies one collection for duplicate suppression.
    internal interface ILightingDevicePath
    {
        string InterfacePath { get; }
    }

    // A connected lighting device, produced by a driver for one database entry.
    public interface IDevice : IDisposable
    {
        DeviceEntry Entry { get; }
        string Key { get; }          // stable per device: entry id, plus #n for extra instances
        string Name { get; }         // shown in the UI
        string Detail { get; }       // address, firmware, stick count...
        void Set(Effect effect, byte r, byte g, byte b, byte brightness, int speed);
        void Off();
        // Software effects: one static color at full device brightness, sent as fast as
        // MaxFps allows. Must be cheap to call repeatedly.
        void SetColor(byte r, byte g, byte b);
        int MaxFps { get; }
    }

    // A device with addressable LED strips (ARGB headers). The engine sends every LED its
    // own color; the device's other zones get one color. LED counts come from settings.
    public interface ILedDevice : IDevice
    {
        string[] StripNames { get; }
        int DefaultStripLeds { get; }
        // True when the strip lengths are fixed by the hardware (no LED counts setting).
        bool FixedLedCounts { get; }
        // main: color for the non-addressable zones (channel order already applied);
        // strips: one array per strip, 3 bytes (R, G, B) per LED, may be empty.
        void SetLeds(byte r, byte g, byte b, byte[][] strips);
    }

    // Optional: a device whose built-in effect can be timed in seconds per cycle, so it
    // keeps pace with a software effect (see IHardwareEquivalent).
    public interface ITimedHardwareEffect
    {
        void SetTimed(Effect effect, byte brightness, double cycleSeconds);
    }

    // Speaks one protocol. Detect is called once per database entry that names this driver
    // and returns the devices of that model found on this PC (usually zero or one).
    public interface IDriver
    {
        string Id { get; }
        string Description { get; }
        bool NeedsAdministrator { get; }
        IEnumerable<IDevice> Detect(DeviceEntry entry, DetectContext context);
    }

    // Shared, lazily filled hardware lists, so each bus is enumerated once per detection pass.
    public sealed class DetectContext
    {
        public readonly bool IsAdmin;
        public readonly string BaseDir;
        readonly Dictionary<string, object> cache = new Dictionary<string, object>();
        internal LampArraySelection LampArrays { get; set; }
        internal Action<DeviceEntry, string, string> LampArrayProblem { get; set; }

        public DetectContext()
        {
            using (var id = WindowsIdentity.GetCurrent())
                IsAdmin = new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
            BaseDir = AppDomain.CurrentDomain.BaseDirectory;
        }

        public T Get<T>(string key, Func<T> create) where T : class
        {
            object v;
            if (!cache.TryGetValue(key, out v)) { v = create(); cache[key] = v; }
            return (T)v;
        }

        public List<NvGpu> NvidiaGpus()
        {
            return Get<List<NvGpu>>("nvgpus", delegate
            {
                try { return NvI2c.EnumerateGpus(); }
                catch (DllNotFoundException) { return new List<NvGpu>(); }
            });
        }
    }

    // Diagnostics and the app start with built-ins only. CodePlugins handles opt-in DLLs.
    public static class DriverRegistry
    {
        public static Dictionary<string, IDriver> Load(List<string> problems)
        {
            var all = new Dictionary<string, IDriver>(StringComparer.OrdinalIgnoreCase);
            foreach (IDriver d in new IDriver[] { new GigabyteFusion2UsbDriver(), new GigabyteGpuRtx50Driver(),
                new KingstonFuryDdr5Driver(), new LianLiScreenLedDriver(), new LampArrayDriver() })
                all[d.Id] = d;

            return all;
        }
    }
}
