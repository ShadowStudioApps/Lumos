using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;

namespace Prism
{
    internal sealed class LampArrayUpdateDeferredException : Exception
    {
        internal LampArrayUpdateDeferredException() : base("Waiting for the LampArray minimum update interval.") { }
    }

    // USB-IF HID Usage Tables, Lighting and Illumination. These are usage IDs.
    internal sealed class LampArray : IDisposable
    {
        internal const ushort Page = 0x59, Usage = 0x01;
        private const ushort ArrayAttributes = 0x02, CountUsage = 0x03, MinInterval = 0x08;
        private const ushort Request = 0x20, LampId = 0x21, Response = 0x22, Programmable = 0x2C;
        private const ushort Multi = 0x50, Flags = 0x55, Range = 0x60, StartId = 0x61, EndId = 0x62;
        private const ushort Control = 0x70, Autonomous = 0x71;
        private static readonly ushort[] LevelUsages = { 0x28, 0x29, 0x2A, 0x2B };
        private static readonly ushort[] ChannelUsages = { 0x51, 0x52, 0x53, 0x54 };

        private readonly IHidFeatureDevice device;
        private readonly IHidFeatureDescriptor descriptor;
        private readonly Lamp[] lamps;
        private readonly Update multi, range;
        private readonly byte[] takeControl, releaseControl;
        private readonly Stopwatch sinceUpdate = new Stopwatch();
        private readonly object sync = new object();
        private bool restoreNeeded, controlled, disposed;

        internal int LampCount { get { return lamps.Length; } }
        internal long MinUpdateMicroseconds { get; private set; }

        private sealed class Lamp
        {
            internal readonly long[] Levels = new long[4];
            internal bool Programmable;
        }

        internal LampArray(IHidFeatureDevice device, IHidFeatureDescriptor descriptor)
        {
            this.device = device;
            this.descriptor = descriptor;

            var countField = Find(ArrayAttributes, CountUsage);
            var interval = Find(ArrayAttributes, MinInterval);
            byte[] attributes = device.GetFeature(countField.Id);
            long count = countField.Read(attributes);
            MinUpdateMicroseconds = interval.Read(attributes);
            if (count < 1 || count > int.MaxValue / 3 || MinUpdateMicroseconds < 0)
                throw new InvalidOperationException("Invalid LampArray count or update interval.");

            var select = Find(Request, LampId);
            var returnedId = Find(Response, LampId);
            select.CheckLimits(0, count - 1);
            returnedId.CheckLimits(0, count - 1);
            CheckWriteReport(select.Id, Request);

            var mode = Find(Control, Autonomous, true);
            if (mode != null)
            {
                mode.CheckLimits(0, 1);
                CheckWriteReport(mode.Id, Control);
                takeControl = descriptor.NewReport(mode.Id);
                mode.Write(takeControl, 0);
                releaseControl = descriptor.NewReport(mode.Id);
                mode.Write(releaseControl, 1);
            }

            multi = TryUpdate(Multi, (int)count);
            range = TryUpdate(Range, (int)count);
            if (multi == null && range == null)
                throw new InvalidOperationException("The LampArray has no usable multi-update or range-update feature report.");

            var levels = LevelUsages.Select(usage => Find(Response, usage)).ToArray();
            var programmable = Find(Response, Programmable);
            var request = descriptor.NewReport(select.Id);
            select.Write(request, 0);
            device.SetFeature(request);
            var discovered = new List<Lamp>();
            for (int id = 0; id < count; id++)
            {
                byte[] response = device.GetFeature(returnedId.Id);
                if (returnedId.Read(response) != id)
                    throw new InvalidOperationException("Lamp attributes returned an unexpected LampId.");
                long program = programmable.Read(response);
                if (program != 0 && program != 1)
                    throw new InvalidOperationException("Lamp attributes returned an invalid IsProgrammable value.");
                var lamp = new Lamp { Programmable = program == 1 };
                for (int channel = 0; channel < levels.Length; channel++)
                {
                    lamp.Levels[channel] = levels[channel].Read(response);
                    if (lamp.Levels[channel] < 0)
                        throw new InvalidOperationException("Lamp attributes returned a negative level count.");
                }
                discovered.Add(lamp);
            }
            lamps = discovered.ToArray();
        }

        // An array can offer either update scheme. Prefer the other report if one
        // cannot represent every lamp or its declared fields are inconsistent.
        private Update TryUpdate(ushort collection, int lampCount)
        {
            try { return new Update(this, collection, lampCount); }
            catch (InvalidOperationException) { return null; }
        }

        private Field Find(ushort collection, ushort usage, bool optional = false)
        {
            var values = descriptor.Values.Where(field => field.UsagePage == Page && field.IsAlias == 0 &&
                field.HasUsage(usage) && descriptor.IsInCollection(field.LinkCollection, Page, collection)).ToArray();
            var buttons = descriptor.Buttons.Where(field => field.UsagePage == Page && field.IsAlias == 0 &&
                field.HasUsage(usage) && descriptor.IsInCollection(field.LinkCollection, Page, collection)).ToArray();
            if (optional && values.Length == 0 && buttons.Length == 0) return null;
            return new Field(descriptor, collection, usage, values, buttons);
        }

        private void CheckWriteReport(byte id, ushort collection)
        {
            if (descriptor.Values.Any(field => field.ReportId == id &&
                    !descriptor.IsInCollection(field.LinkCollection, Page, collection)) ||
                descriptor.Buttons.Any(field => field.ReportId == id &&
                    !descriptor.IsInCollection(field.LinkCollection, Page, collection)))
                throw new InvalidOperationException("A LampArray write report includes fields outside its logical collection.");
        }

        internal void SetColors(byte r, byte g, byte b, byte[] rgb, int waitLimitMs = 40)
        {
            lock (sync)
            {
                if (disposed) throw new ObjectDisposedException("LampArray");
                WaitForUpdate(waitLimitMs);
                if (takeControl != null && !controlled)
                {
                    restoreNeeded = true;
                    device.SetFeature(takeControl);
                    controlled = true;
                    sinceUpdate.Restart();
                    WaitForUpdate(waitLimitMs);
                }

                var colors = new LampColor[lamps.Length];
                for (int i = 0; i < colors.Length; i++)
                {
                    int offset = i * 3;
                    colors[i] = rgb != null && offset + 2 < rgb.Length
                        ? ColorFor(lamps[i], rgb[offset], rgb[offset + 1], rgb[offset + 2])
                        : ColorFor(lamps[i], r, g, b);
                }
                try
                {
                    // Range reports are ideal for uniform runs. Multi-update batches mixed colors.
                    if (range != null && (multi == null || colors.All(color => color.Equals(colors[0]))))
                        range.Send(device, descriptor, colors);
                    else
                        multi.Send(device, descriptor, colors);
                }
                catch
                {
                    // A failed transfer may have reached the device. Reassert control on retry.
                    controlled = false;
                    throw;
                }
                finally { sinceUpdate.Restart(); }
            }
        }

        private void WaitForUpdate(int waitLimitMs)
        {
            if (!sinceUpdate.IsRunning) return;
            double remaining = MinUpdateMicroseconds / 1000.0 - sinceUpdate.Elapsed.TotalMilliseconds;
            if (remaining > waitLimitMs) throw new LampArrayUpdateDeferredException();
            while (remaining > 0)
            {
                Thread.Sleep((int)Math.Ceiling(remaining));
                remaining = MinUpdateMicroseconds / 1000.0 - sinceUpdate.Elapsed.TotalMilliseconds;
            }
        }

        private struct LampColor : IEquatable<LampColor>
        {
            internal long Red, Green, Blue, Intensity;
            internal long Channel(int index)
            {
                switch (index)
                {
                    case 0: return Red;
                    case 1: return Green;
                    case 2: return Blue;
                    default: return Intensity;
                }
            }

            public bool Equals(LampColor other)
            {
                return Red == other.Red && Green == other.Green && Blue == other.Blue && Intensity == other.Intensity;
            }
        }

        private static LampColor ColorFor(Lamp lamp, byte r, byte g, byte b)
        {
            int brightness = Math.Max(r, Math.Max(g, b));
            if (!lamp.Programmable)
                return new LampColor { Intensity = Scale(brightness, lamp.Levels[3]) };
            return new LampColor
            {
                Red = Scale(r, lamp.Levels[0]), Green = Scale(g, lamp.Levels[1]), Blue = Scale(b, lamp.Levels[2]),
                Intensity = brightness == 0 ? 0 : lamp.Levels[3]
            };
        }

        private static long Scale(int channel, long levels) { return (channel * levels + 127) / 255; }

        public void Dispose()
        {
            Close(true);
        }

        internal void Close(bool restoreAutonomousMode)
        {
            lock (sync)
            {
                if (disposed) return;
                disposed = true;
                try { if (restoreAutonomousMode && restoreNeeded) device.SetFeature(releaseControl); }
                finally
                {
                    try { descriptor.Dispose(); }
                    finally { device.Dispose(); }
                }
            }
        }

        private sealed class Update
        {
            private readonly Field first, last, ids, count, flags;
            private readonly Field[] channels;
            private readonly int slots;
            private readonly byte reportId;

            internal Update(LampArray array, ushort collection, int lampCount)
            {
                flags = array.Find(collection, Flags, true);
                channels = ChannelUsages.Select(usage => array.Find(collection, usage)).ToArray();
                var fields = new List<Field>(channels);
                if (flags != null)
                {
                    flags.CheckLimits(0, 1);
                    fields.Add(flags);
                }
                if (collection == Range)
                {
                    first = array.Find(collection, StartId);
                    last = array.Find(collection, EndId);
                    first.CheckLimits(0, lampCount - 1);
                    last.CheckLimits(0, lampCount - 1);
                    fields.Add(first);
                    fields.Add(last);
                    slots = 1;
                }
                else
                {
                    ids = array.Find(collection, LampId);
                    count = array.Find(collection, CountUsage);
                    count.CheckLimits(1, 1);
                    ids.CheckSlots(0, lampCount - 1);
                    slots = (int)Math.Min(ids.Slots, count.Maximum(0));
                    fields.Add(ids);
                    fields.Add(count);
                }
                foreach (var channel in channels)
                {
                    channel.CheckSlots(0, 0);
                    if (channel.Slots < slots || (first != null && channel.Slots != 1))
                        throw new InvalidOperationException("Invalid LampArray update channel count.");
                }
                reportId = fields[0].Id;
                if (fields.Any(field => field.Id != reportId))
                    throw new InvalidOperationException("LampArray update fields use different report IDs.");
                array.CheckWriteReport(reportId, collection);
            }

            internal void Send(IHidFeatureDevice device, IHidFeatureDescriptor descriptor, LampColor[] colors)
            {
                for (int offset = 0; offset < colors.Length; )
                {
                    byte[] report = descriptor.NewReport(reportId);
                    int end;
                    if (first != null)
                    {
                        end = offset + 1;
                        while (end < colors.Length && colors[offset].Equals(colors[end])) end++;
                        first.Write(report, offset);
                        last.Write(report, end - 1);
                    }
                    else
                    {
                        end = offset + Math.Min(slots, colors.Length - offset);
                        count.Write(report, end - offset);
                        ids.WriteSlots(report, end - offset, slot => offset + slot);
                    }
                    int used = first != null ? 1 : end - offset;
                    for (int channel = 0; channel < channels.Length; channel++)
                    {
                        Field field = channels[channel];
                        field.WriteSlots(report, used, slot => Math.Min(field.Maximum(slot), colors[offset + slot].Channel(channel)));
                    }
                    if (flags != null) flags.Write(report, end == colors.Length ? 1 : 0);
                    device.SetFeature(report);
                    offset = end;
                }
            }
        }

        // A usage can be a value array, repeated scalar data indices, or a one-bit button.
        private sealed class Field
        {
            private readonly IHidFeatureDescriptor descriptor;
            private readonly ushort usage;
            private readonly HidDevice.FeatureValue[] values;
            private readonly HidDevice.FeatureButton[] buttons;
            internal readonly byte Id;
            internal readonly int Slots;

            internal Field(IHidFeatureDescriptor descriptor, ushort collection, ushort usage,
                HidDevice.FeatureValue[] values, HidDevice.FeatureButton[] buttons)
            {
                this.descriptor = descriptor;
                this.usage = usage;
                this.values = values;
                this.buttons = buttons;
                if (values.Length != 0 && buttons.Length == 0)
                {
                    Id = values[0].ReportId;
                    if (values.All(field => field.ReportId == Id && field.HasValidRange && ValueCount(field) > 0) &&
                        (values.Length == 1 || values.All(field => ValueCount(field) == 1)))
                    {
                        if (values.Length > 1)
                            this.values = values.OrderBy(field => descriptor.DataPosition(Id, field.DataIndexFor(usage), false)).ToArray();
                        Slots = values.Sum(field => ValueCount(field));
                        return;
                    }
                }
                if (buttons.Length != 0 && values.Length == 0)
                {
                    Id = buttons[0].ReportId;
                    if (buttons.All(field => field.ReportId == Id && field.ReportCount <= 1))
                    {
                        if (buttons.Length > 1)
                            this.buttons = buttons.OrderBy(field => descriptor.DataPosition(Id, field.DataIndexFor(usage), true)).ToArray();
                        Slots = buttons.Length;
                        return;
                    }
                }
                throw new InvalidOperationException(string.Format(
                    "Missing or unsupported LampArray feature usage 0x{0:X2} in collection 0x{1:X2}.", usage, collection));
            }

            private static int ValueCount(HidDevice.FeatureValue field) { return field.IsRange != 0 ? 1 : field.ReportCount; }

            internal void CheckLimits(long min, long max)
            {
                if (Slots != 1) throw new InvalidOperationException("Expected a scalar LampArray feature field.");
                CheckSlots(min, max);
            }

            internal void CheckSlots(long min, long max)
            {
                if (values.Any(field => field.LogicalMin > min || field.Maximum < max) ||
                    (buttons.Length != 0 && (min < 0 || max > 1)))
                    throw new InvalidOperationException("LampArray values exceed the descriptor limits.");
            }

            internal long Maximum(int slot)
            {
                foreach (var field in values)
                {
                    int size = ValueCount(field);
                    if (slot < size) return field.Maximum;
                    slot -= size;
                }
                return 1; // A one-bit HID button.
            }

            internal long Read(byte[] report)
            {
                if (Slots != 1 || report[0] != Id)
                    throw new InvalidOperationException("Unexpected LampArray feature report layout.");
                if (buttons.Length != 0) return descriptor.ReadButton(report, buttons[0], usage) ? 1 : 0;
                return descriptor.ReadValue(report, values[0], usage);
            }

            internal void Write(byte[] report, long value)
            {
                WriteSlots(report, 1, slot => value);
            }

            internal void WriteSlots(byte[] report, int used, Func<int, long> value)
            {
                int offset = 0;
                foreach (var field in values)
                {
                    if (offset >= used) break;
                    int size = ValueCount(field);
                    if (size == 1)
                        descriptor.WriteValue(report, field, usage, value(offset), values.Length > 1);
                    else
                    {
                        var array = new long[size];
                        for (int i = 0; i < size && offset + i < used; i++) array[i] = value(offset + i);
                        descriptor.WriteValueArray(report, field, usage, array);
                    }
                    offset += size;
                }
                for (int slot = 0; slot < buttons.Length && slot < used; slot++)
                    descriptor.WriteButton(report, buttons[slot], usage, value(slot) != 0, buttons.Length > 1);
            }
        }
    }
}
