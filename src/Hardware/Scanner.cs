using System;
using System.Collections.Generic;
using System.Management;
using System.Text.RegularExpressions;

namespace Prism
{
    public sealed class ScanItem
    {
        public string Category;
        public string Name;
        public string Note;
        public string Ids;   // hardware IDs, for the exported report and new database entries
        internal string UsbId;
    }

    // Read-only inventory of the PC's hardware that Prism is NOT driving, with the IDs needed
    // to add it to the device database. It reads WMI and HID collection metadata.
    public static class Scanner
    {
        // USB vendors that commonly ship RGB devices.
        static readonly Dictionary<string, string> UsbVendors = new Dictionary<string, string>
        {
            { "1038", "SteelSeries" }, { "046D", "Logitech" }, { "1B1C", "Corsair" }, { "1532", "Razer" },
            { "1E71", "NZXT" }, { "0CF2", "Lian Li" }, { "0416", "Lian Li / Winbond" }, { "0B05", "ASUS" },
            { "1462", "MSI" }, { "2516", "Cooler Master" }, { "3633", "DeepCool" }, { "0951", "Kingston / HyperX" },
            { "03F0", "HP / HyperX" }, { "1A2C", "Generic RGB keyboard" }, { "3434", "Keychron" }, { "320F", "Glorious / Evision" },
            { "342D", "Thermalright" }, { "264A", "Thermaltake" }, { "1044", "Gigabyte peripheral" }, { "048D", "ITE (motherboard RGB)" },
        };

        public static List<ScanItem> Run(List<IDevice> active)
        {
            bool hasBoard = false, hasRam = false;
            var gpuIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var hidIds = ControlledUsbIds(active);
            foreach (var d in active)
            {
                if (d.Entry.Category == "motherboard") hasBoard = true;
                if (d.Entry.Category == "ram") hasRam = true;
                var pci = d.Entry.MatchSection("pci");
                if (pci != null) gpuIds.Add(Key(pci, "device") + ":" + Key(pci, "subVendor") + Key(pci, "subDevice"));
            }

            var items = new List<ScanItem>();
            Safe(items, "Motherboard", delegate { if (!hasBoard) ScanBoard(items); });
            Safe(items, "Graphics card", delegate { ScanGpus(items, gpuIds); });
            Safe(items, "Memory", delegate { if (!hasRam) ScanMemory(items); });
            // Every USB device is reported once, under the most specific kind found first.
            var reported = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var collections = new List<HidDeviceInfo>();
            Safe(items, "HID device", delegate { collections = HidDevice.EnumerateAll(); });
            Safe(items, "Keyboard / mouse", delegate { ScanPeripherals(items, collections, hidIds, reported); });
            Safe(items, "Headset / audio", delegate { ScanAudio(items, hidIds, reported); });
            ScanLampArrays(items, collections, hidIds, reported);
            Safe(items, "USB device", delegate { ScanUsb(items, hidIds, reported); });
            return items;
        }

        internal static HashSet<string> ControlledUsbIds(IEnumerable<IDevice> active)
        {
            var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var device in active)
            {
                var lampArray = device as LampArrayDriver.Device;
                if (lampArray != null) ids.Add(lampArray.UsbId);
                AddUsbMatch(ids, device.Entry.MatchSection("hid"));
                AddUsbMatch(ids, device.Entry.MatchSection("usb"));
            }
            return ids;
        }

        private static void AddUsbMatch(HashSet<string> ids, Dictionary<string, object> match)
        {
            if (match == null) return;
            int vid = DeviceEntry.ParseHex(Key(match, "vid"), -1);
            int pid = DeviceEntry.ParseHex(Key(match, "pid"), -1);
            if (vid >= 0 && vid <= ushort.MaxValue && pid >= 0 && pid <= ushort.MaxValue)
                ids.Add(string.Format("{0:X4}:{1:X4}", vid, pid));
        }

        internal static IEnumerable<ScanItem> UncontrolledItems(IEnumerable<ScanItem> items, IEnumerable<IDevice> active)
        {
            var controlled = ControlledUsbIds(active);
            foreach (var item in items)
                if (item.UsbId == null || !controlled.Contains(item.UsbId)) yield return item;
        }

        static string Key(Dictionary<string, object> d, string k)
        {
            object v;
            return d.TryGetValue(k, out v) && v != null ? v.ToString().Trim().ToUpperInvariant() : "";
        }

        static void Safe(List<ScanItem> items, string category, Action scan)
        {
            try { scan(); }
            catch (Exception ex)
            {
                items.Add(new ScanItem { Category = category, Name = "Scan failed", Note = ex.Message });
            }
        }

        static void ScanBoard(List<ScanItem> items)
        {
            foreach (ManagementObject o in Query("SELECT Manufacturer, Product FROM Win32_BaseBoard"))
                items.Add(new ScanItem
                {
                    Category = "Motherboard", Name = (Str(o, "Manufacturer") + " " + Str(o, "Product")).Trim(),
                    Note = "No lighting controller from the device database was found on this board",
                });
        }

        static void ScanGpus(List<ScanItem> items, HashSet<string> controlled)
        {
            foreach (ManagementObject o in Query("SELECT Name, PNPDeviceID FROM Win32_VideoController"))
            {
                string name = Str(o, "Name");
                var m = Regex.Match(Str(o, "PNPDeviceID"), @"VEN_([0-9A-F]{4})&DEV_([0-9A-F]{4})&SUBSYS_([0-9A-F]{4})([0-9A-F]{4})", RegexOptions.IgnoreCase);
                if (!m.Success) continue;
                string ven = m.Groups[1].Value.ToUpperInvariant(), dev = m.Groups[2].Value.ToUpperInvariant();
                string subDev = m.Groups[3].Value.ToUpperInvariant(), subVen = m.Groups[4].Value.ToUpperInvariant();
                if (controlled.Contains(dev + ":" + subVen + subDev)) continue;
                bool integrated = ven == "1002" && name.IndexOf("Radeon(TM) Graphics", StringComparison.OrdinalIgnoreCase) >= 0;
                items.Add(new ScanItem
                {
                    Category = "Graphics card", Name = name,
                    Note = integrated ? "Integrated graphics, no lighting" : "Card model is not in the device database yet",
                    Ids = string.Format("pci {0}:{1} subsys {2}:{3}", ven, dev, subVen, subDev),
                });
            }
        }

        static void ScanMemory(List<ScanItem> items)
        {
            foreach (ManagementObject o in Query("SELECT BankLabel, DeviceLocator, Manufacturer, PartNumber, Capacity, ConfiguredClockSpeed FROM Win32_PhysicalMemory"))
            {
                ulong cap = 0;
                object c = o["Capacity"];
                if (c != null) ulong.TryParse(c.ToString(), out cap);
                items.Add(new ScanItem
                {
                    Category = "Memory",
                    Name = string.Format("{0} {1} {2} GB @ {3} MT/s ({4})", Str(o, "Manufacturer"), Str(o, "PartNumber"),
                        cap / (1024 * 1024 * 1024), Str(o, "ConfiguredClockSpeed"),
                        (Str(o, "BankLabel") + " " + Str(o, "DeviceLocator")).Trim()).Trim(),
                    Note = LightingService.IsAdmin() ? "No supported RGB memory controller found" : "Memory lighting needs Lumos to run as administrator",
                });
            }
        }

        static string VendorName(string vid)
        {
            string vendor;
            return UsbVendors.TryGetValue(vid, out vendor) ? vendor : null;
        }

        // Keyboards and mice, whatever their maker: a 2.4 GHz dongle shows up here as well.
        // Reading only; the device is opened with access 0.
        static void ScanPeripherals(List<ScanItem> items, IEnumerable<HidDeviceInfo> collections,
            HashSet<string> controlled, HashSet<string> reported)
        {
            var kinds = new Dictionary<string, List<string>>();
            var names = new Dictionary<string, string>();
            var order = new List<string>();
            foreach (var info in collections)
            {
                if (info.UsagePage != 1) continue;
                string kind = info.Usage == 6 ? "Keyboard" : info.Usage == 2 ? "Mouse" : null;
                if (kind == null) continue;
                string id = info.VendorId.ToString("X4") + ":" + info.ProductId.ToString("X4");
                if (controlled.Contains(id)) continue;
                List<string> list;
                if (!kinds.TryGetValue(id, out list)) { list = new List<string>(); kinds[id] = list; order.Add(id); }
                if (!list.Contains(kind)) list.Add(kind);
                if (!string.IsNullOrEmpty(info.Product) && !names.ContainsKey(id)) names[id] = info.Product;
            }
            foreach (string id in order)
            {
                if (!reported.Add(id)) continue;
                string vendor = VendorName(id.Substring(0, 4));
                string kind = string.Join(" + ", kinds[id].ToArray());
                string name;
                if (!names.TryGetValue(id, out name)) name = (vendor ?? "USB") + " " + kind.ToLowerInvariant();
                else if (vendor != null) name += " (" + vendor + ")";
                items.Add(new ScanItem
                {
                    Category = kind, Name = name,
                    Note = "Lumos has no lighting driver for this device yet. A 2.4 GHz dongle or Bluetooth link usually cannot be lit from the PC.",
                    Ids = "usb " + id,
                    UsbId = id,
                });
            }
        }

        // USB headsets and other sound devices (Windows lists them as sound devices).
        static void ScanAudio(List<ScanItem> items, HashSet<string> controlled, HashSet<string> reported)
        {
            foreach (ManagementObject o in Query("SELECT Name, PNPDeviceID FROM Win32_SoundDevice WHERE PNPDeviceID LIKE 'USB\\\\VID_%'"))
            {
                var m = Regex.Match(Str(o, "PNPDeviceID"), @"^USB\\VID_([0-9A-F]{4})&PID_([0-9A-F]{4})", RegexOptions.IgnoreCase);
                if (!m.Success) continue;
                string vid = m.Groups[1].Value.ToUpperInvariant(), pid = m.Groups[2].Value.ToUpperInvariant();
                if (controlled.Contains(vid + ":" + pid) || !reported.Add(vid + ":" + pid)) continue;
                string vendor = VendorName(vid);
                items.Add(new ScanItem
                {
                    Category = "Headset / audio",
                    Name = Str(o, "Name") + (vendor != null ? " (" + vendor + ")" : ""),
                    Note = "Lumos has no lighting driver for this device yet",
                    Ids = "usb " + vid + ":" + pid,
                    UsbId = vid + ":" + pid,
                });
            }
        }

        static void ScanUsb(List<ScanItem> items, HashSet<string> controlled, HashSet<string> seen)
        {
            foreach (ManagementObject o in Query("SELECT Name, PNPDeviceID FROM Win32_PnPEntity WHERE PNPDeviceID LIKE 'USB\\\\VID_%'"))
            {
                var m = Regex.Match(Str(o, "PNPDeviceID"), @"^USB\\VID_([0-9A-F]{4})&PID_([0-9A-F]{4})(\\|$)", RegexOptions.IgnoreCase);
                if (!m.Success) continue; // skip per-interface children (MI_xx)
                string vid = m.Groups[1].Value.ToUpperInvariant(), pid = m.Groups[2].Value.ToUpperInvariant();
                if (!seen.Add(vid + ":" + pid) || controlled.Contains(vid + ":" + pid)) continue;
                string vendor;
                if (!UsbVendors.TryGetValue(vid, out vendor)) continue;
                items.Add(new ScanItem
                {
                    Category = "USB device", Name = Str(o, "Name") + " (" + vendor + ")",
                    Note = "Not in the device database; its own app controls the lighting",
                    Ids = "usb " + vid + ":" + pid,
                    UsbId = vid + ":" + pid,
                });
            }
        }

        internal static void ScanLampArrays(List<ScanItem> items, IEnumerable<HidDeviceInfo> collections,
            HashSet<string> controlled, HashSet<string> reported)
        {
            const string note = "Exposes the standard HID LampArray interface (experimental)";
            foreach (var info in collections)
            {
                if (info.UsagePage != LampArray.Page || info.Usage != LampArray.Usage) continue;
                string id = string.Format("{0:X4}:{1:X4}", info.VendorId, info.ProductId);
                if (controlled.Contains(id)) continue;
                string ids = "usb " + id + " usagePage 0059 usage 0001";
                if (reported.Add(id))
                {
                    items.Add(new ScanItem
                    {
                        Category = "Lighting device",
                        Name = string.IsNullOrWhiteSpace(info.Product) ? "HID LampArray" : info.Product.Trim(),
                        Note = note,
                        Ids = ids,
                        UsbId = id,
                    });
                }
                else
                {
                    // Keep a keyboard or headset in its existing category and enrich that row.
                    var existing = items.Find(item => string.Equals(item.UsbId, id, StringComparison.OrdinalIgnoreCase));
                    if (existing == null) continue;
                    existing.Note = note;
                    existing.Ids = ids;
                }
            }
        }

        static ManagementObjectCollection Query(string wql)
        {
            using (var s = new ManagementObjectSearcher(wql))
                return s.Get();
        }

        static string Str(ManagementObject o, string prop)
        {
            object v = o[prop];
            return v == null ? "" : v.ToString().Trim();
        }
    }
}
