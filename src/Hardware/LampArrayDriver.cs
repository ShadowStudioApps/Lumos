using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace Prism
{
    internal sealed class LampArraySelection
    {
        internal const string DriverId = "hid-lamparray";
        internal const string TestSwitch = "--test-lamparray=";
        private readonly HashSet<uint> dedicated = new HashSet<uint>();
        private readonly uint? testTarget;

        internal LampArraySelection(IEnumerable<DeviceEntry> entries, IEnumerable<string> drivers, string target)
        {
            testTarget = target == null ? (uint?)null : ParseTarget(target);
            var installedDrivers = new HashSet<string>(drivers, StringComparer.OrdinalIgnoreCase);
            foreach (var entry in entries)
            {
                if (IsLampArray(entry) || !installedDrivers.Contains(entry.Driver)) continue;
                foreach (string section in new[] { "hid", "usb" })
                {
                    var match = entry.MatchSection(section);
                    object vendor, product;
                    if (match == null || !match.TryGetValue("vid", out vendor) || !match.TryGetValue("pid", out product))
                        continue;
                    int vid = DeviceEntry.ParseHex(vendor, -1);
                    int pid = DeviceEntry.ParseHex(product, -1);
                    if (vid >= 0 && vid <= ushort.MaxValue && pid >= 0 && pid <= ushort.MaxValue)
                        dedicated.Add(Pair((ushort)vid, (ushort)pid));
                }
            }
        }

        internal bool IsTest { get { return testTarget.HasValue; } }

        internal static bool IsLampArray(DeviceEntry entry)
        {
            return string.Equals(entry.Driver, DriverId, StringComparison.OrdinalIgnoreCase);
        }

        internal bool AllowsEntry(DeviceEntry entry) { return !IsTest || IsLampArray(entry); }

        internal bool AllowsCollection(HidDeviceInfo info)
        {
            if (info.UsagePage != LampArray.Page || info.Usage != LampArray.Usage) return false;
            uint pair = Pair(info.VendorId, info.ProductId);
            return IsTest ? pair == testTarget.Value : !dedicated.Contains(pair);
        }

        internal static uint ParseTarget(string target)
        {
            ushort vid, pid;
            if (target.Length != 9 || target[4] != ':' ||
                !ushort.TryParse(target.Substring(0, 4), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out vid) ||
                !ushort.TryParse(target.Substring(5, 4), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out pid))
                throw new FormatException("Use --test-lamparray=VID:PID with four hex digits per ID.");
            return Pair(vid, pid);
        }

        private static uint Pair(ushort vid, ushort pid) { return ((uint)vid << 16) | pid; }
    }

    internal sealed class LampArrayDriver : IDriver
    {
        public string Id { get { return LampArraySelection.DriverId; } }
        public string Description { get { return "Standard HID LampArray lighting (experimental)"; } }
        public bool NeedsAdministrator { get { return false; } }

        internal static List<HidDeviceInfo> Collections(DetectContext context)
        {
            return context.Get("lamparray", () =>
                HidDevice.EnumerateAll().Where(context.LampArrays.AllowsCollection)
                    .OrderBy(info => info.Path, StringComparer.OrdinalIgnoreCase).ToList());
        }

        public IEnumerable<IDevice> Detect(DeviceEntry entry, DetectContext context)
        {
            if (context.LampArrays == null) yield break;
            var collections = Collections(context);
            for (int i = 0; i < collections.Count; i++)
            {
                var info = collections[i];
                string model = string.Format("{0:X4}:{1:X4}", info.VendorId, info.ProductId);
                string name = string.Format("{0} [{1}]", string.IsNullOrWhiteSpace(info.Product) ? entry.Name : info.Product.Trim(), model);
                string suffix = i == 0 ? "" : "#" + i;
                if (i != 0) name += " " + suffix;
                LampArray array;
                bool shared;
                try { array = Connect(info, out shared); }
                catch (Win32Exception ex)
                {
                    if (context.LampArrayProblem == null) throw AccessError(ex);
                    context.LampArrayProblem(entry, name, AccessError(ex).Message);
                    continue;
                }
                catch (InvalidOperationException ex)
                {
                    if (context.LampArrayProblem == null) throw;
                    context.LampArrayProblem(entry, name, ex.Message);
                    continue;
                }
                yield return new Device(entry, KeyFor(entry, info), name, model, array, shared, info.Path);
            }
        }

        private static string KeyFor(DeviceEntry entry, HidDeviceInfo info)
        {
            // Keep calibration attached to a collection when a different device is unplugged.
            using (var hash = SHA256.Create())
            {
                byte[] pathHash = hash.ComputeHash(Encoding.UTF8.GetBytes(info.Path.ToUpperInvariant()));
                return entry.Id + "#" + BitConverter.ToString(pathHash, 0, 16).Replace("-", "");
            }
        }

        private static LampArray Connect(HidDeviceInfo info, out bool shared)
        {
            HidDevice hid = null;
            HidDevice.FeatureDescriptor descriptor = null;
            try
            {
                hid = HidDevice.OpenLampArray(info, out shared);
                descriptor = hid.GetFeatureDescriptor();
                return new LampArray(hid, descriptor);
            }
            catch
            {
                if (descriptor != null) descriptor.Dispose();
                if (hid != null) hid.Dispose();
                throw;
            }
        }

        private static IOException AccessError(Win32Exception ex)
        {
            string message = new Win32Exception(ex.NativeErrorCode).Message;
            switch (ex.NativeErrorCode)
            {
                case 5: case 32: case 33: case 170:
                    message = "Windows denied LampArray access. Dynamic Lighting or another lighting app may be using this collection. Close the other app if one is running, then choose Auto Detect.";
                    break;
            }
            return new IOException(string.Format("{0} (Win32 {1})", message, ex.NativeErrorCode), ex);
        }

        internal sealed class Device : ILedDevice, ILightingDevicePath
        {
            private readonly LampArray array;
            public DeviceEntry Entry { get; private set; }
            public string Name { get; private set; }
            public string Key { get; private set; }
            internal readonly string UsbId;
            public string Detail { get; private set; }
            public string InterfacePath { get; private set; }
            public int DefaultStripLeds { get { return array.LampCount; } }
            public bool FixedLedCounts { get { return true; } }
            public string[] StripNames { get { return new[] { "Lamps" }; } }
            public int MaxFps { get { return array.MinUpdateMicroseconds == 0 ? 60 :
                (int)Math.Max(1, Math.Min(60, 1000000 / array.MinUpdateMicroseconds)); } }

            internal Device(DeviceEntry entry, string key, string name, string usbId, LampArray array, bool shared, string path = null)
            {
                this.array = array;
                Entry = entry;
                Key = key;
                Name = name;
                UsbId = usbId;
                InterfacePath = path;
                Detail = string.Format("HID LampArray, {0} lamps, {1} us minimum update interval (experimental)",
                    array.LampCount, array.MinUpdateMicroseconds);
                if (shared) Detail += ". Using shared access. Dynamic Lighting or another app may also be using this collection.";
            }

            public void SetLeds(byte r, byte g, byte b, byte[][] strips)
            {
                Send(r, g, b, strips.Length == 0 ? null : strips[0]);
            }

            public void Set(Effect effect, byte r, byte g, byte b, byte brightness, int speed)
            {
                SetColor((byte)(r * brightness / 255), (byte)(g * brightness / 255), (byte)(b * brightness / 255));
            }

            public void SetColor(byte r, byte g, byte b) { Send(r, g, b, null); }
            public void Off()
            {
                // Shutdown workers have a bounded wait. Let a normally paced frame finish.
                try { array.SetColors(0, 0, 0, null, 1000); }
                catch (Win32Exception ex) { throw AccessError(ex); }
            }

            private void Send(byte r, byte g, byte b, byte[] colors)
            {
                try { array.SetColors(r, g, b, colors); }
                catch (Win32Exception ex) { throw AccessError(ex); }
            }

            internal void CloseForPowerDown()
            {
                // Keep firmware lighting disabled after the power-down worker sends black.
                array.Close(false);
            }

            public void Dispose()
            {
                try { array.Dispose(); }
                catch (Win32Exception ex)
                {
                    var error = AccessError(ex);
                    Log.Problem(Name, "Could not restore LampArray autonomous mode. " + error.Message);
                    throw error;
                }
            }
        }
    }
}
