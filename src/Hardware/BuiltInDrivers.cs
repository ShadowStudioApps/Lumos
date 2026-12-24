using System;
using System.Collections.Generic;
using System.IO;

namespace Prism
{
    // Gigabyte RGB Fusion 2 USB controllers (ITE IT5702 / IT5711 / IT8297 / IT8950).
    // Database match: "hid": { "vid", "pid", "usagePage", "usage" }.
    sealed class GigabyteFusion2UsbDriver : IDriver
    {
        public string Id { get { return "gigabyte-fusion2-usb"; } }
        public string Description { get { return "Gigabyte RGB Fusion 2 motherboard controller (USB HID)"; } }
        public bool NeedsAdministrator { get { return false; } }

        // This protocol only exists on ITE controllers with the vendor lighting collection.
        static readonly int[] KnownPids = { 0x5702, 0x5711, 0x8297, 0x8950 };

        public IEnumerable<IDevice> Detect(DeviceEntry entry, DetectContext context)
        {
            var hid = entry.MatchSection("hid");
            if (hid == null) yield break;
            int vid = DeviceEntry.ParseHex(Get(hid, "vid"), -1);
            int pid = DeviceEntry.ParseHex(Get(hid, "pid"), -1);
            int page = DeviceEntry.ParseHex(Get(hid, "usagePage"), 0xFF89);
            int usage = DeviceEntry.ParseHex(Get(hid, "usage"), 0xCC);
            if (vid != 0x048D || Array.IndexOf(KnownPids, pid) < 0 || page != 0xFF89 || usage != 0xCC) yield break;

            int n = 0;
            foreach (var info in HidDevice.Enumerate((ushort)vid, (ushort)pid))
            {
                if (info.UsagePage != page || info.Usage != usage || info.FeatureReportLength < 64) continue;
                Fusion2 ctl = Fusion2.Open(info);
                yield return new Device(entry, n == 0 ? entry.Id : entry.Id + "#" + n, ctl, info.Path);
                n++;
            }
        }

        static object Get(Dictionary<string, object> d, string k)
        {
            object v;
            return d.TryGetValue(k, out v) ? v : null;
        }

        sealed class Device : ILedDevice, ILightingDevicePath
        {
            readonly Fusion2 ctl;
            int lastMain = -1;
            int[] lastCounts = new int[0];

            public string[] StripNames { get { return new[] { "ARGB header 1 (D_LED1)", "ARGB header 2 (D_LED2)", "ARGB header 3 (D_LED3)", "ARGB header 4 (D_LED4)" }; } }
            public int DefaultStripLeds { get { return 32; } }
            public bool FixedLedCounts { get { return false; } }

            public void SetLeds(byte r, byte g, byte b, byte[][] strips)
            {
                var counts = new int[strips.Length];
                bool changed = !ctl.Direct || counts.Length != lastCounts.Length;
                for (int i = 0; i < strips.Length; i++)
                {
                    counts[i] = strips[i].Length / 3;
                    if (!changed && counts[i] != lastCounts[i]) changed = true;
                }
                if (changed)
                {
                    ctl.EnterDirect(counts);
                    lastCounts = counts;
                    lastMain = -1;
                }
                int main = (r << 16) | (g << 8) | b;
                if (main != lastMain) { ctl.SetZonesStatic(r, g, b); lastMain = main; }
                for (int h = 0; h < Fusion2.Headers && h < strips.Length; h++)
                    if (strips[h].Length > 0) ctl.SetStrip(h, strips[h]);
            }
            public DeviceEntry Entry { get; private set; }
            public string Key { get; private set; }
            public string Name { get { return Entry.Name; } }
            public string Detail { get { return ctl.Name + " fw " + ctl.Firmware; } }
            public string InterfacePath { get; private set; }

            public Device(DeviceEntry entry, string key, Fusion2 ctl, string path)
            {
                Entry = entry; Key = key; this.ctl = ctl;
                InterfacePath = path;
            }

            public void Set(Effect effect, byte r, byte g, byte b, byte brightness, int speed) { ctl.SetAll(effect, r, g, b, brightness, speed); }
            public void SetColor(byte r, byte g, byte b) { ctl.SetAll(Effect.Static, r, g, b, 255, 0); }
            public int MaxFps { get { return 30; } }
            public void Off() { ctl.Off(); }
            public void Dispose() { ctl.Dispose(); }
        }
    }

    // Gigabyte RTX 50 (Blackwell) graphics cards over NVIDIA I2C.
    // Database match: "pci": { "vendor", "device", "subVendor", "subDevice" };
    // params: "address" (only 0x75 allowed), "zones" (1-6).
    sealed class GigabyteGpuRtx50Driver : IDriver
    {
        public string Id { get { return "gigabyte-gpu-rtx50"; } }
        public string Description { get { return "Gigabyte RGB Fusion 2 on RTX 50 graphics cards (NVIDIA I2C)"; } }
        public bool NeedsAdministrator { get { return false; } }

        public IEnumerable<IDevice> Detect(DeviceEntry entry, DetectContext context)
        {
            var pci = entry.MatchSection("pci");
            if (pci == null) yield break;
            int ven = DeviceEntry.ParseHex(Val(pci, "vendor"), -1), dev = DeviceEntry.ParseHex(Val(pci, "device"), -1);
            int sven = DeviceEntry.ParseHex(Val(pci, "subVendor"), -1), sdev = DeviceEntry.ParseHex(Val(pci, "subDevice"), -1);
            if (ven != 0x10DE || sven != 0x1458) yield break; // NVIDIA chip, Gigabyte board only
            int address = entry.ParamInt("address", 0x75);
            if (address < 0 || address > 0x7F) yield break;
            int zones = entry.ParamInt("zones", 1);

            int n = 0;
            foreach (var g in context.NvidiaGpus())
            {
                if (GpuFusion.SkipBlockedGpu(g)) continue;
                if (g.Vendor != ven || g.Device != dev || g.SubVendor != sven || g.SubDevice != sdev) continue;
                GpuFusion ctl = GpuFusion.Probe(g, (byte)address, zones);
                if (ctl == null) continue;
                yield return new Device(entry, n == 0 ? entry.Id : entry.Id + "#" + n, ctl);
                n++;
            }
        }

        static object Val(Dictionary<string, object> d, string k)
        {
            object v;
            return d.TryGetValue(k, out v) ? v : null;
        }

        sealed class Device : IDevice
        {
            readonly GpuFusion ctl;
            public DeviceEntry Entry { get; private set; }
            public string Key { get; private set; }
            public string Name { get { return Entry.Name; } }
            public string Detail { get { return string.Format("I2C 0x{0:X2}, {1}", ctl.Address, ctl.Gpu); } }

            public Device(DeviceEntry entry, string key, GpuFusion ctl)
            {
                Entry = entry; Key = key; this.ctl = ctl;
            }

            public void Set(Effect effect, byte r, byte g, byte b, byte brightness, int speed) { ctl.Set(effect, r, g, b, brightness, speed); }
            public void SetColor(byte r, byte g, byte b) { ctl.Set(Effect.Static, r, g, b, 255, 0); }
            public int MaxFps { get { return 20; } }
            public void Off() { ctl.Off(); }
            public void Dispose() { }
        }
    }

    // Lian Li 8.8" Universal Screen: the 60 LEDs around the frame (USB 0416:8050, WinUSB).
    // Database match: "usb": { "vid", "pid" }. The screen itself is not controlled.
    // Protocol: 64-byte bulk writes to endpoint 1: 0x11, first LED index, 0, 0, then up to
    // 20 LEDs of R,G,B. Three packets (indexes 0, 20, 40) make one frame.
    sealed class LianLiScreenLedDriver : IDriver
    {
        public string Id { get { return "lianli-screen-led"; } }
        public string Description { get { return "Lian Li 8.8\" Universal Screen frame LEDs (USB WinUSB)"; } }
        public bool NeedsAdministrator { get { return false; } }

        const int Vid = 0x0416, Pid = 0x8050, Leds = 60, PerPacket = 20;

        public IEnumerable<IDevice> Detect(DeviceEntry entry, DetectContext context)
        {
            var usb = entry.MatchSection("usb");
            if (usb == null) yield break;
            if (DeviceEntry.ParseHex(Get(usb, "vid"), -1) != Vid || DeviceEntry.ParseHex(Get(usb, "pid"), -1) != Pid) yield break;
            string path = WinUsbDevice.FindPath(Vid, Pid);
            if (path == null) yield break;
            yield return new Device(entry, WinUsbDevice.Open(path, 0x01), path);
        }

        static object Get(Dictionary<string, object> d, string k)
        {
            object v;
            return d.TryGetValue(k, out v) ? v : null;
        }

        sealed class Device : ILedDevice, ILightingDevicePath
        {
            readonly WinUsbDevice usb;
            readonly byte[] last = new byte[Leds * 3];
            DateTime lastSent = DateTime.MinValue;

            public DeviceEntry Entry { get; private set; }
            public string Key { get { return Entry.Id; } }
            public string Name { get { return Entry.Name; } }
            public string Detail { get { return "USB 0416:8050, " + Leds + " LEDs"; } }
            public string[] StripNames { get { return new[] { "Screen frame" }; } }
            public int DefaultStripLeds { get { return Leds; } }
            public bool FixedLedCounts { get { return true; } }
            public int MaxFps { get { return 20; } }
            public string InterfacePath { get; private set; }

            public Device(DeviceEntry entry, WinUsbDevice usb, string path) { Entry = entry; this.usb = usb; InterfacePath = path; }

            public void SetLeds(byte r, byte g, byte b, byte[][] strips)
            {
                var frame = new byte[Leds * 3];
                if (strips.Length > 0) Array.Copy(strips[0], frame, Math.Min(frame.Length, strips[0].Length));
                Send(frame);
            }

            public void Set(Effect effect, byte r, byte g, byte b, byte brightness, int speed)
            {
                // The frame has no built-in effects: only a static color is meaningful here.
                if (effect == Effect.Static) SetColor((byte)(r * brightness / 255), (byte)(g * brightness / 255), (byte)(b * brightness / 255));
            }

            public void SetColor(byte r, byte g, byte b)
            {
                var frame = new byte[Leds * 3];
                for (int i = 0; i < Leds; i++) { frame[i * 3] = r; frame[i * 3 + 1] = g; frame[i * 3 + 2] = b; }
                Send(frame);
            }

            public void Off() { Send(new byte[Leds * 3], true); }

            // An identical frame is not sent again, except as an occasional refresh.
            void Send(byte[] frame, bool force = false)
            {
                bool same = true;
                for (int i = 0; i < frame.Length; i++) if (frame[i] != last[i]) { same = false; break; }
                if (!force && same && DateTime.UtcNow - lastSent < TimeSpan.FromSeconds(2)) return;
                for (int offset = 0; offset < Leds; offset += PerPacket)
                {
                    var packet = new byte[64];
                    packet[0] = 0x11;
                    packet[1] = (byte)offset;
                    int n = Math.Min(PerPacket, Leds - offset);
                    Array.Copy(frame, offset * 3, packet, 4, n * 3);
                    usb.Write(packet);
                }
                Array.Copy(frame, last, frame.Length);
                lastSent = DateTime.UtcNow;
            }

            public void Dispose() { usb.Dispose(); }
        }
    }

    // Kingston FURY DDR5 RGB memory over the AMD chipset SMBus (PawnIO + SmbusPIIX4).
    // Database match: "smbus": { "bus": "piix4" }. Addresses are fixed by the driver to
    // 0x60-0x67 (the FURY lighting controllers); the database cannot change them.
    sealed class KingstonFuryDdr5Driver : IDriver
    {
        public string Id { get { return "kingston-fury-ddr5"; } }
        public string Description { get { return "Kingston FURY DDR5 RGB memory (SMBus via PawnIO)"; } }
        public bool NeedsAdministrator { get { return true; } }

        public IEnumerable<IDevice> Detect(DeviceEntry entry, DetectContext context)
        {
            var smbus = entry.MatchSection("smbus");
            if (smbus == null || !context.IsAdmin || !PawnSmbus.IsInstalled()) yield break;
            byte[] moduleBytes = null;
            string beside = Path.Combine(context.BaseDir, "SmbusPIIX4.bin");
            string devModule = Path.Combine(context.BaseDir, @"..\modules\SmbusPIIX4.bin");
            try
            {
                moduleBytes = UserFiles.Run(delegate
                {
                    if (File.Exists(beside)) return File.ReadAllBytes(beside);
                    if (File.Exists(devModule)) return File.ReadAllBytes(devModule);
                    return null;
                });
            }
            catch { moduleBytes = null; }
            if (moduleBytes == null) moduleBytes = Embedded.Read("SmbusPIIX4.bin");
            if (moduleBytes == null || moduleBytes.Length == 0) yield break;
            RamFury ram = RamFury.Open(moduleBytes);
            if (ram != null) yield return new Device(entry, entry.Id, ram);
        }

        sealed class Device : ILedDevice
        {
            readonly RamFury ram;
            public DeviceEntry Entry { get; private set; }
            public string Key { get; private set; }
            public string Name { get { return Entry.Name + " x" + ram.Addresses.Count; } }
            public int Sticks { get { return ram.Addresses.Count; } }
            public string Detail
            {
                get
                {
                    var parts = new List<string>();
                    foreach (byte a in ram.Addresses) parts.Add("0x" + a.ToString("X2"));
                    return "SMBus " + string.Join(", ", parts);
                }
            }

            public Device(DeviceEntry entry, string key, RamFury ram)
            {
                Entry = entry; Key = key; this.ram = ram;
            }

            public void Set(Effect effect, byte r, byte g, byte b, byte brightness, int speed) { ram.Set(effect, r, g, b, brightness, speed); }
            public void SetColor(byte r, byte g, byte b) { ram.SetColor(r, g, b); }

            public int MaxFps { get { return 20; } } // the bus itself limits the real rate

            // One strip per stick, 12 LEDs each, so effects draw every LED in sync with the fans.
            public string[] StripNames
            {
                get
                {
                    var names = new string[ram.Addresses.Count];
                    for (int i = 0; i < names.Length; i++) names[i] = string.Format("Stick {0} (0x{1:X2})", i + 1, ram.Addresses[i]);
                    return names;
                }
            }

            public int DefaultStripLeds { get { return RamFury.LedsPerStick; } }
            public bool FixedLedCounts { get { return true; } }

            // The sticks have no other zones, so the main color is not used. Each stick always
            // receives exactly 12 LEDs: missing ones are dark, extra ones ignored.
            public void SetLeds(byte r, byte g, byte b, byte[][] strips)
            {
                var sticks = new byte[ram.Addresses.Count][];
                for (int k = 0; k < sticks.Length; k++)
                {
                    sticks[k] = new byte[RamFury.LedsPerStick * 3];
                    if (k >= strips.Length) continue;
                    // LED 0 is at the bottom of the stick: effects draw top to bottom, so the
                    // order is reversed (the owner saw the RAM run opposite to the fans).
                    for (int i = 0; i < RamFury.LedsPerStick && i * 3 + 2 < strips[k].Length; i++)
                        Array.Copy(strips[k], i * 3, sticks[k], (RamFury.LedsPerStick - 1 - i) * 3, 3);
                }
                ram.SetDirect(sticks);
            }
            public void Off() { ram.Off(); }
            public void Dispose() { ram.Dispose(); }
        }
    }
}
