using System;
using System.Text;
using System.Threading;

namespace Prism
{
    public enum Effect : byte
    {
        Static = 1,
        Pulse = 2,
        Flash = 3,
        ColorCycle = 4,
        Wave = 6,
    }

    // Driver for the Gigabyte RGB Fusion 2 USB controller (ITE IT5702 / IT5711 / IT8297),
    // reached through its vendor HID collection (usage page 0xFF89, usage 0xCC) with
    // 64-byte feature reports whose first byte is the report ID 0xCC.
    public sealed class Fusion2 : IDisposable
    {
        private const byte ReportId = 0xCC;
        private const int PacketSize = 64;
        private const int AllZonesMask5711 = 0x07FF;
        private const int AllZonesMaskOther = 0x00FF;

        private readonly HidDevice dev;
        private readonly object sync = new object();

        public string Name { get; private set; }
        public string Firmware { get; private set; }
        public ushort ProductId { get { return dev.Info.ProductId; } }

        private Fusion2(HidDevice dev)
        {
            this.dev = dev;
        }

        // Opens one specific HID collection (from the device database match).
        public static Fusion2 Open(HidDeviceInfo info)
        {
            var ctl = new Fusion2(HidDevice.Open(info));
            try
            {
                ctl.Initialize();
                return ctl;
            }
            catch
            {
                ctl.Dispose();
                throw;
            }
        }

        // Returns null when no supported controller is present.
        public static Fusion2 Open()
        {
            foreach (ushort pid in new ushort[] { 0x5711, 0x5702, 0x8297, 0x8950 })
            {
                foreach (var info in HidDevice.Enumerate(0x048D, pid))
                {
                    if (info.UsagePage != 0xFF89 || info.Usage != 0xCC || info.FeatureReportLength < PacketSize) continue;
                    var ctl = new Fusion2(HidDevice.Open(info));
                    try
                    {
                        ctl.Initialize();
                        return ctl;
                    }
                    catch
                    {
                        ctl.Dispose();
                        throw;
                    }
                }
            }
            return null;
        }

        private void Initialize()
        {
            lock (sync)
            {
                byte[] info = Query(0x60);
                Firmware = string.Format("{0}.{1}.{2}.{3}", info[4], info[5], info[6], info[7]);
                Name = Encoding.ASCII.GetString(info, 12, 28).TrimEnd('\0', ' ');
                byte supportFlags = info[11];
                // Byte order of the two addressable (ARGB) headers: positions of blue, green, red.
                stripOrder[0] = ParseOrder(info, 44);
                stripOrder[1] = ParseOrder(info, 48);

                // Hand control away from Windows Dynamic Lighting (lamp array) when the board has it.
                if ((supportFlags & 0x02) != 0) Send(0x48, 0x00);

                // Clear every effect register, then commit.
                for (byte reg = 0x20; reg <= 0x27; reg++) Send(reg);
                if (Is5711)
                {
                    Send(0x90); Send(0x91); Send(0x92);
                }
                Send(0x28, 0xFF, (byte)(Is5711 ? 0x07 : 0x00));

                // Audio-reactive (beat) mode off.
                Send(0x31, 0x00);
            }
        }

        private bool Is5711 { get { return dev.Info.ProductId == 0x5711; } }

        // ---- Per-LED (direct) mode for the addressable headers D_LED1 .. D_LED4 ----
        // Nothing here is saved on the board: a power cycle restores its own effects.
        public const int MaxStripLeds = 1024;
        public const int Headers = 4;
        private static readonly byte[] HeaderCommand = { 0x58, 0x59, 0x62, 0x63 };
        private static readonly byte[] HeaderDisableBit = { 0x01, 0x02, 0x08, 0x10 };
        // D_LED3/4 report no byte order; ARGB LEDs are almost always G-R-B.
        private readonly int[][] stripOrder = { new[] { 2, 0, 1 }, new[] { 2, 0, 1 }, new[] { 2, 0, 1 }, new[] { 2, 0, 1 } };
        private bool direct;

        private static int[] ParseOrder(byte[] info, int offset)
        {
            int b = info[offset], g = info[offset + 1], r = info[offset + 2];
            bool valid = b < 3 && g < 3 && r < 3 && b != g && g != r && b != r;
            return valid ? new[] { b, g, r } : new[] { 2, 0, 1 };
        }

        private static byte CountIndex(int leds)
        {
            if (leds <= 32) return 0;
            if (leds <= 64) return 1;
            if (leds <= 256) return 2;
            if (leds <= 512) return 3;
            return 4;
        }

        // Turns off the board's own effect on both ARGB headers so they show Prism's LED data.
        public void EnterDirect(int[] leds)
        {
            var n = new int[Headers];
            for (int i = 0; i < Headers && i < leds.Length; i++) n[i] = leds[i];
            byte mask = 0;
            for (int i = 0; i < Headers; i++) mask |= HeaderDisableBit[i];
            lock (sync)
            {
                Send(0x34, (byte)(CountIndex(n[0]) | (CountIndex(n[1]) << 4)), (byte)(CountIndex(n[2]) | (CountIndex(n[3]) << 4)));
                Send(0x32, mask);
                direct = true;
            }
        }

        // Gives the ARGB headers back to the board's own effects.
        public void ExitDirect()
        {
            lock (sync)
            {
                if (!direct) return;
                Send(0x32, 0x00);
                direct = false;
            }
        }

        public bool Direct { get { return direct; } }

        // header 0..3 = D_LED1..D_LED4; rgb = 3 bytes per LED in R, G, B order.
        public void SetStrip(int header, byte[] rgb)
        {
            if (header < 0 || header >= Headers) throw new ArgumentOutOfRangeException("header");
            int leds = Math.Min(rgb.Length / 3, MaxStripLeds);
            int[] o = stripOrder[header];
            lock (sync)
            {
                int sent = 0;
                while (sent < leds)
                {
                    int n = Math.Min(19, leds - sent); // 19 LEDs (57 bytes) per 64-byte report
                    var p = NewPacket(HeaderCommand[header]);
                    WriteUInt16(p, 2, sent * 3);       // byte offset
                    p[4] = (byte)(n * 3);              // byte count
                    for (int k = 0; k < n; k++)
                    {
                        int src = (sent + k) * 3, dst = 5 + k * 3;
                        p[dst + o[2]] = rgb[src];      // red
                        p[dst + o[1]] = rgb[src + 1];  // green
                        p[dst + o[0]] = rgb[src + 2];  // blue
                    }
                    dev.SetFeature(p);
                    sent += n;
                }
            }
        }

        // Static color for the board's own zones while the ARGB headers stay in direct mode.
        public void SetZonesStatic(byte r, byte g, byte b)
        {
            Apply(Effect.Static, r, g, b, 255, 0);
        }

        // Applies one effect to every zone of the board and its headers.
        // brightness 0-255; speed 0-9 (lower is faster), ignored by Static.
        public void SetAll(Effect effect, byte r, byte g, byte b, byte brightness, int speed)
        {
            ExitDirect();
            Apply(effect, r, g, b, brightness, speed);
        }

        private void Apply(Effect effect, byte r, byte g, byte b, byte brightness, int speed)
        {
            if (speed < 0) speed = 0;
            if (speed > 9) speed = 9;
            int mask = Is5711 ? AllZonesMask5711 : AllZonesMaskOther;

            var p = NewPacket(0x20);
            WriteUInt32(p, 2, (uint)mask);
            p[11] = (byte)effect;
            p[12] = brightness;
            p[13] = 0;
            // Color is stored blue, green, red (matches the board's B-G-R calibration).
            p[14] = b; p[15] = g; p[16] = r; p[17] = 0;

            switch (effect)
            {
                case Effect.Pulse:
                    {
                        int period = speed <= 6 ? 400 + 100 * speed : 1000 + 200 * (speed - 6);
                        WriteUInt16(p, 22, period);
                        WriteUInt16(p, 24, period);
                        WriteUInt16(p, 26, 200);
                        break;
                    }
                case Effect.Flash:
                    WriteUInt16(p, 22, 100);
                    WriteUInt16(p, 24, 100);
                    WriteUInt16(p, 26, 200 * speed + 700);
                    break;
                case Effect.ColorCycle:
                    {
                        int period = 100 * speed + 300 + (speed > 8 ? 1300 * (speed - 8) : 0);
                        WriteUInt16(p, 22, period);
                        WriteUInt16(p, 24, period - 200);
                        p[30] = 7;
                        break;
                    }
                case Effect.Wave:
                    {
                        int s = speed + 1;
                        WriteUInt16(p, 22, (s * s + s + 10) * 5 / 2);
                        p[30] = 7;
                        p[31] = 1;
                        break;
                    }
            }

            lock (sync)
            {
                dev.SetFeature(p);
                var apply = NewPacket(0x28);
                WriteUInt32(apply, 2, (uint)mask);
                dev.SetFeature(apply);
            }
        }

        public void Off()
        {
            SetAll(Effect.Static, 0, 0, 0, 0, 0);
        }

        private byte[] Query(byte command)
        {
            Send(command);
            return dev.GetFeature(ReportId);
        }

        private void Send(byte command, params byte[] args)
        {
            var p = NewPacket(command);
            Array.Copy(args, 0, p, 2, args.Length);
            dev.SetFeature(p);
        }

        private static byte[] NewPacket(byte command)
        {
            var p = new byte[PacketSize];
            p[0] = ReportId;
            p[1] = command;
            return p;
        }

        private static void WriteUInt16(byte[] p, int offset, int value)
        {
            p[offset] = (byte)value;
            p[offset + 1] = (byte)(value >> 8);
        }

        private static void WriteUInt32(byte[] p, int offset, uint value)
        {
            p[offset] = (byte)value;
            p[offset + 1] = (byte)(value >> 8);
            p[offset + 2] = (byte)(value >> 16);
            p[offset + 3] = (byte)(value >> 24);
        }

        public void Dispose()
        {
            dev.Dispose();
        }
    }
}
