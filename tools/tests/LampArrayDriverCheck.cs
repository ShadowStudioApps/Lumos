using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;

namespace Prism
{
    static class LampArrayDriverCheck
    {
        // Intentionally use unrelated IDs, ranges and data indices. No device is opened.
        private sealed class FakeHid : IHidFeatureDevice, IHidFeatureDescriptor
        {
            internal const byte Attributes = 0x31, Request = 0xA2, Response = 0x29, Control = 0x64,
                Multi = 0xC3, Range = 0x19;
            private readonly List<HidDevice.FeatureValue> values = new List<HidDevice.FeatureValue>();
            private readonly List<HidDevice.FeatureButton> buttons = new List<HidDevice.FeatureButton>();
            private readonly Dictionary<byte[], Packet> packets = new Dictionary<byte[], Packet>();
            private int nextLamp;
            internal int LampCount = 5, ReturnedLampOffset, Interval = 20000;
            internal byte FailNext;
            internal readonly List<Packet> Sent = new List<Packet>();
            internal bool Closed;
            public HidDevice.FeatureValue[] Values { get { return values.ToArray(); } }
            public HidDevice.FeatureButton[] Buttons { get { return buttons.ToArray(); } }

            internal FakeHid(bool multi = true, bool range = true, bool splitChannels = true, bool control = true, bool flags = true)
            {
                Add(Attributes, 0x02, 0x03, 9, 100);
                Add(Attributes, 0x02, 0x08, 2, 1000000);
                Add(Request, 0x20, 0x21, 14, 100);
                Add(Response, 0x22, 0x21, 25, 100);
                for (ushort i = 0; i < 4; i++) Add(Response, 0x22, (ushort)(0x28 + i), (ushort)(26 + i), 255);
                Button(Response, 0x22, 0x2C, 30);
                if (control) Button(Control, 0x70, 0x71, 7);
                if (multi)
                {
                    Add(Multi, 0x50, 0x03, 20, 2);
                    if (flags) Button(Multi, 0x50, 0x55, 45);
                    Add(Multi, 0x50, 0x21, 30, 100, 2);
                    if (splitChannels)
                    {
                        // Like the USB-IF example, RGBI usages repeat in one link collection.
                        // Return the second slot first, with a lower data index than slot zero.
                        Add(Multi, 0x50, 0x51, 55, 5);
                        Add(Multi, 0x50, 0x51, 61, 6);
                    }
                    else Add(Multi, 0x50, 0x51, 55, 6, 2);
                    Add(Multi, 0x50, 0x52, 71, 255, 2);
                    Add(Multi, 0x50, 0x53, 76, 255, 2);
                    Add(Multi, 0x50, 0x54, 86, 255, 2);
                }
                if (range)
                {
                    Add(Range, 0x60, 0x61, 9, 100);
                    Add(Range, 0x60, 0x62, 37, 100);
                    if (flags) Add(Range, 0x60, 0x55, 40, 1);
                    for (ushort i = 0; i < 4; i++) Add(Range, 0x60, (ushort)(0x51 + i), (ushort)(51 + i), 255);
                }
            }

            private void Add(byte report, ushort collection, ushort usage, ushort index, int max, ushort count = 1)
            {
                values.Add(new HidDevice.FeatureValue
                {
                    ReportId = report, LinkCollection = collection, UsagePage = LampArray.Page,
                    UsageMin = usage, DataIndex = index, LogicalMax = max, BitSize = 32, ReportCount = count
                });
            }

            private void Button(byte report, ushort collection, ushort usage, ushort index)
            {
                buttons.Add(new HidDevice.FeatureButton
                {
                    ReportId = report, LinkCollection = collection, UsagePage = LampArray.Page,
                    UsageMin = usage, DataIndex = index, ReportCount = 1
                });
            }

            public bool IsInCollection(ushort index, ushort page, ushort usage) { return page == LampArray.Page && index == usage; }

            public byte[] NewReport(byte id)
            {
                var buffer = new[] { id };
                packets.Add(buffer, new Packet(id));
                return buffer;
            }

            public byte[] GetFeature(byte id)
            {
                byte[] report = NewReport(id);
                var packet = packets[report];
                if (id == Attributes)
                {
                    packet[9] = LampCount;
                    packet[2] = Interval;
                }
                else if (id == Response)
                {
                    packet[25] = nextLamp + ReturnedLampOffset;
                    packet[26] = nextLamp == 1 ? 4 : 12;
                    packet[27] = 255;
                    packet[28] = 255;
                    packet[29] = 8;
                    packet[30] = nextLamp == 3 ? 0 : 1;
                    nextLamp++;
                }
                else throw new InvalidOperationException("Unexpected fake feature read.");
                return report;
            }

            public void SetFeature(byte[] report)
            {
                var packet = packets[report];
                if (packet.Id == FailNext)
                {
                    FailNext = 0;
                    throw new Win32Exception(1167);
                }
                if (packet.Id == Request) nextLamp = (int)packet[14];
                packet.SentAt = Stopwatch.GetTimestamp();
                Sent.Add(packet);
            }

            public long ReadValue(byte[] report, HidDevice.FeatureValue field, ushort usage)
            {
                long value = packets[report][field.DataIndexFor(usage)];
                HidDevice.FeatureDescriptor.ValidateValue(field, value, usage);
                return value;
            }

            public bool ReadButton(byte[] report, HidDevice.FeatureButton field, ushort usage)
            {
                return packets[report][field.DataIndexFor(usage)] != 0;
            }

            public void WriteValue(byte[] report, HidDevice.FeatureValue field, ushort usage, long value, bool byIndex)
            {
                bool repeated = values.Count(v => v.ReportId == field.ReportId &&
                    v.LinkCollection == field.LinkCollection && v.HasUsage(usage)) > 1;
                if (repeated != byIndex) throw new InvalidOperationException("Ambiguous fake HID scalar usage.");
                HidDevice.FeatureDescriptor.ValidateValue(field, value, usage);
                packets[report][field.DataIndexFor(usage)] = value;
            }

            public void WriteButton(byte[] report, HidDevice.FeatureButton field, ushort usage, bool value, bool byIndex)
            {
                packets[report][field.DataIndexFor(usage)] = value ? 1 : 0;
            }

            public void WriteValueArray(byte[] report, HidDevice.FeatureValue field, ushort usage, long[] slots)
            {
                if (slots.Length != field.ReportCount) throw new InvalidOperationException("Wrong fake usage array length.");
                for (int i = 0; i < slots.Length; i++)
                {
                    HidDevice.FeatureDescriptor.ValidateValue(field, slots[i], usage);
                    packets[report][field.DataIndexFor(usage) + i] = slots[i];
                }
            }

            public int DataPosition(byte id, ushort index, bool button)
            {
                if (id == Multi && index == 61) return 55 * 8;
                if (id == Multi && index == 55) return 61 * 8;
                return index * 8;
            }

            public void Dispose() { Closed = true; }
        }

        private sealed class Packet
        {
            internal readonly byte Id;
            internal long SentAt;
            private readonly Dictionary<int, long> fields = new Dictionary<int, long>();
            internal Packet(byte id) { Id = id; }
            internal long this[int index]
            {
                get { long value; return fields.TryGetValue(index, out value) ? value : 0; }
                set { fields[index] = value; }
            }
        }

        internal static void Run(Action<bool, string> check)
        {
            var hid = new FakeHid();
            using (var array = new LampArray(hid, hid))
            {
                check(hid.Sent.Count == 1 && hid.Sent[0].Id == FakeHid.Request && hid.Sent[0][14] == 0,
                    "LampArray detection only selects attributes");
                array.SetColors(255, 0, 0, new byte[] { 255, 0, 0, 255, 128, 0, 0, 0, 255, 128, 0, 0, 255, 255, 255 });
                var batches = hid.Sent.Skip(2).ToArray();
                check(hid.Sent[1].Id == FakeHid.Control && hid.Sent[1][7] == 0 &&
                    batches.All(p => p.Id == FakeHid.Multi), "LampArray takes control before descriptor-selected updates");
                check((batches[0].SentAt - hid.Sent[1].SentAt) * 1000000.0 / Stopwatch.Frequency >= 20000,
                    "LampArray waits for MinUpdateInterval after disabling autonomous mode");
                check(batches.Length == 3 && batches[0][20] == 2 && batches[1][20] == 2 && batches[2][20] == 1 &&
                    batches[0][30] == 0 && batches[0][31] == 1 && batches[1][30] == 2 && batches[1][31] == 3 &&
                    batches[2][30] == 4 && batches[2][31] == 0 && batches[2][55] == 0,
                    "LampArray chunks multi-lamp frames by descriptor slots and zeroes unused slots");
                check(batches[0][45] == 0 && batches[1][45] == 0 && batches[2][45] == 1,
                    "LampArray sets update complete on the final chunk only");
                check(batches[0][61] == 6 && batches[0][55] == 4 && batches[0][72] == 128 &&
                    batches[1][55] == 0 && batches[1][87] == 4,
                    "LampArray follows wire slot order, clamps levels, and dims fixed-color lamps by intensity");
                array.SetColors(0, 0, 0, null);
                var off = hid.Sent.Last();
                double gapUs = (off.SentAt - batches[2].SentAt) * 1000000.0 / Stopwatch.Frequency;
                check(off.Id == FakeHid.Range && off[9] == 0 && off[37] == 4 && off[40] == 1 && off[54] == 0,
                    "LampArray off uses an inclusive black range and completes the update");
                check(gapUs >= 20000, "LampArray respects MinUpdateInterval between frames");
            }
            check(hid.Sent.Last().Id == FakeHid.Control && hid.Sent.Last()[7] == 1 && hid.Closed,
                "LampArray restores autonomous mode on release");

            var range = new FakeHid(multi: false);
            using (var array = new LampArray(range, range))
            {
                array.SetColors(255, 0, 0, null);
                var runs = range.Sent.Where(p => p.Id == FakeHid.Range).ToArray();
                check(runs.Length == 5 && runs.Select((p, i) => p[9] == i && p[37] == i &&
                    p[40] == (i == 4 ? 1 : 0)).All(matches => matches),
                    "LampArray range-only devices split differing lamp colors into inclusive runs");
            }

            var multi = new FakeHid(range: false, splitChannels: false);
            using (var array = new LampArray(multi, multi))
            {
                array.SetColors(255, 0, 0, null);
                var batch = multi.Sent.First(p => p.Id == FakeHid.Multi);
                check(batch[55] == 6 && batch[56] == 4, "LampArray builds repeated channel value arrays");
                multi.FailNext = FakeHid.Multi;
                bool unplugged = false;
                try { array.SetColors(0, 0, 0, null); }
                catch (Win32Exception ex) { unplugged = ex.NativeErrorCode == 1167; }
                check(unplugged, "LampArray surfaces unplug errors for the lighting service to recover");
            }
            check(multi.Closed && multi.Sent.Last()[7] == 1, "LampArray attempts restore after an interrupted update");

            var basic = new FakeHid(multi: false, control: false, flags: false);
            using (var array = new LampArray(basic, basic)) array.SetColors(0, 0, 0, null);
            check(basic.Sent.Count == 2 && basic.Sent[1].Id == FakeHid.Range && basic.Sent[1][37] == 4,
                "LampArray supports devices that omit autonomous mode and update flags");

            var badCount = new FakeHid { LampCount = 101 };
            check(Rejects(badCount) && badCount.Sent.Count == 0, "LampArray rejects an out-of-range lamp count before a request");
            var badId = new FakeHid { ReturnedLampOffset = 1 };
            check(Rejects(badId) && badId.Sent.Count == 1, "LampArray rejects out-of-sequence lamp responses before control");

            var slow = new FakeHid { Interval = 1000000 };
            using (var array = new LampArray(slow, slow))
            {
                bool deferred = false;
                try { array.SetColors(0, 0, 0, null, 0); }
                catch (LampArrayUpdateDeferredException) { deferred = true; }
                check(deferred && slow.Sent.All(p => p.Id == FakeHid.Request || p.Id == FakeHid.Control),
                    "LampArray defers a frame that cannot be sent within the caller's wait budget");
            }

            var sleeping = new FakeHid();
            var lampEntry = new DeviceEntry { Id = LampArraySelection.DriverId };
            var device = new LampArrayDriver.Device(lampEntry, lampEntry.Id, "Fake LampArray", "048D:5711",
                new LampArray(sleeping, sleeping), false);
            device.SetColor(10, 50, 100);
            var jobs = PowerOff.Start(new EffectEngine(), new List<IDevice> { device });
            string powerResult = PowerOff.Wait(jobs, 1800);
            var lastReport = sleeping.Sent.Last();
            check(powerResult.Contains(": off") && sleeping.Closed &&
                lastReport.Id == FakeHid.Range && lastReport[40] == 1 && lastReport[51] == 0 &&
                lastReport[52] == 0 && lastReport[53] == 0 && lastReport[54] == 0 &&
                sleeping.Sent.All(packet => packet.Id != FakeHid.Control || packet[7] == 0),
                "LampArray power-down sends black and closes with autonomous mode disabled");

            var failedOff = new FakeHid();
            var failedDevice = new LampArrayDriver.Device(lampEntry, lampEntry.Id, "Fake LampArray", "048D:5711",
                new LampArray(failedOff, failedOff), false);
            failedDevice.SetColor(10, 50, 100);
            failedOff.FailNext = FakeHid.Range;
            var failedJobs = PowerOff.Start(new EffectEngine(), new List<IDevice> { failedDevice });
            check(PowerOff.Wait(failedJobs, 1800).Contains(": failed:") && failedOff.Closed &&
                failedOff.Sent.All(packet => packet.Id != FakeHid.Control || packet[7] == 0),
                "LampArray power-down still closes without restoring after a failed black update");

            var ordinary = new FakeHid();
            using (var ordinaryDevice = new LampArrayDriver.Device(lampEntry, lampEntry.Id, "Fake LampArray", "048D:5711",
                new LampArray(ordinary, ordinary), false))
            {
                ordinaryDevice.SetColor(10, 50, 100);
                ordinaryDevice.Off();
            }
            check(ordinary.Closed && ordinary.Sent.Last().Id == FakeHid.Control && ordinary.Sent.Last()[7] == 1,
                "LampArray ordinary disposal still restores autonomous mode after manual Off");

            CheckSelection(check);
            CheckInventory(check, device);
        }

        private static void CheckInventory(Action<bool, string> check, IDevice activeLampArray)
        {
            var items = new List<ScanItem>
            {
                new ScanItem { Category = "Keyboard", Name = "Keyboard", Ids = "usb 1234:5678", UsbId = "1234:5678" }
            };
            var controlled = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "3000:4200" };
            var reported = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "1234:5678" };
            var board = new HidDeviceInfo { VendorId = 0x048D, ProductId = 0x5711, UsagePage = 0x59, Usage = 1 };
            var keyboard = new HidDeviceInfo { VendorId = 0x1234, ProductId = 0x5678, UsagePage = 0x59, Usage = 1 };
            var otherUsage = new HidDeviceInfo { VendorId = 0x1234, ProductId = 0x9999, UsagePage = 0x59, Usage = 2 };
            var dedicated = new HidDeviceInfo { VendorId = 0x3000, ProductId = 0x4200, UsagePage = 0x59, Usage = 1 };
            Scanner.ScanLampArrays(items, new[] { board, board, keyboard, otherUsage, dedicated }, controlled, reported);
            check(items.Count == 2 && items.Any(item => item.Category == "Lighting device" &&
                item.Ids == "usb 048D:5711 usagePage 0059 usage 0001") && reported.Contains("048D:5711"),
                "LampArray inventory exposes a disabled collection's VID/PID once and skips controlled and non-LampArray collections");
            check(items.Count(item => item.UsbId == "1234:5678") == 1 && items[0].Category == "Keyboard" &&
                items[0].Ids == "usb 1234:5678 usagePage 0059 usage 0001" && items[0].Note.Contains("LampArray"),
                "LampArray inventory adds the usage to the existing keyboard row");
            check(Scanner.UncontrolledItems(items, new[] { activeLampArray }).All(item => item.UsbId != "048D:5711"),
                "A cached LampArray inventory row disappears from the other-hardware list and report once controlled");
        }

        private static bool Rejects(FakeHid hid)
        {
            try { using (var array = new LampArray(hid, hid)) { } }
            catch (InvalidOperationException) { return true; }
            return false;
        }

        private static void CheckSelection(Action<bool, string> check)
        {
            var fusion = new DeviceEntry { Driver = "gigabyte-fusion2-usb" };
            fusion.Match["hid"] = new Dictionary<string, object> { { "vid", "048D" }, { "pid", "5711" } };
            var other = new DeviceEntry { Driver = "dedicated-usb-driver" };
            other.Match["usb"] = new Dictionary<string, object> { { "vid", "1234" }, { "pid", "5678" } };
            var entry = new DeviceEntry { Driver = LampArraySelection.DriverId };
            var board = new HidDeviceInfo { VendorId = 0x048D, ProductId = 0x5711, UsagePage = 0x59, Usage = 1 };
            var generic = new HidDeviceInfo { VendorId = 0x1234, ProductId = 0x5678, UsagePage = 0x59, Usage = 1 };
            var vendor = new HidDeviceInfo { VendorId = 0x048D, ProductId = 0x5711, UsagePage = 0xFF89, Usage = 0xCC };
            var items = new[] { fusion, other, entry };
            var normal = new LampArraySelection(items, new[] { fusion.Driver, entry.Driver }, null);
            check(!normal.AllowsCollection(board) && normal.AllowsEntry(fusion) &&
                normal.AllowsCollection(generic) && !normal.AllowsCollection(vendor),
                "LampArray matches by usage and hides the board when Fusion 2 claims its VID/PID");
            var usb = new LampArraySelection(items, new[] { fusion.Driver, other.Driver, entry.Driver }, null);
            check(!usb.AllowsCollection(generic), "LampArray also suppresses duplicate USB driver claims");
            var test = new LampArraySelection(items, new[] { fusion.Driver, entry.Driver }, "048d:5711");
            check(test.AllowsCollection(board) && !test.AllowsCollection(vendor) && !test.AllowsCollection(generic) &&
                test.AllowsEntry(entry) && !test.AllowsEntry(fusion) && !test.AllowsEntry(other),
                "LampArray test selection disables Fusion 2 and targets only the requested LampArray");
        }
    }
}
