using System;

namespace Prism
{
    // Gigabyte RGB Fusion 2 controller on RTX 50 (Blackwell) cards, reached over NVIDIA I2C.
    // Every command is one raw 64-byte write. Nothing is saved to the card's flash
    // (the save command is never sent), so a reboot restores the card's stored lighting.
    public sealed class GpuFusion
    {
        // The only I2C address this protocol is known to use on RTX 50 cards.
        public static readonly byte[] AllowedAddresses = { 0x75 };
        public const int MaxZones = 6;

        const byte ModeOff = 0x00;     // "direct" with the mode register means off
        const byte ModeStatic = 0x01;
        const byte ModeBreathing = 0x02;
        const byte ModeFlash = 0x03;
        const byte ModeColorCycle = 0x05;

        readonly NvGpu gpu;
        readonly byte address;
        readonly int zones;

        GpuFusion(NvGpu gpu, byte address, int zones)
        {
            this.gpu = gpu;
            this.address = address;
            this.zones = zones;
        }

        public NvGpu Gpu { get { return gpu; } }
        public byte Address { get { return address; } }

        // For allowed GPUs, sends the identification query and checks the reply.
        public static GpuFusion Probe(NvGpu g, byte address, int zones)
        {
            return Probe(g, address, zones, NvI2c.Write, NvI2c.Read);
        }

        internal static GpuFusion Probe(NvGpu g, byte address, int zones,
            Action<NvGpu, byte, byte[]> write, Func<NvGpu, byte, int, byte[]> read)
        {
            if (SkipBlockedGpu(g)) return null;
            if (Array.IndexOf(AllowedAddresses, address) < 0)
                throw new InvalidOperationException(string.Format("I2C address 0x{0:X2} is not allowed for this driver", address));
            if (zones < 1 || zones > MaxZones) zones = 1;
            var q = new byte[64];
            q[0] = 0x10; q[1] = 0x01;
            write(g, address, q);
            byte[] r = read(g, address, 4);
            if (r[0] == 0x01 && (r[1] == 0x01 || r[1] == 0x02) && r[2] == 0x01)
                return new GpuFusion(g, address, zones);
            return null;
        }

        internal static bool SkipBlockedGpu(NvGpu gpu)
        {
            string reason = NvI2c.LightingBlockReason(gpu);
            if (reason == null) return false;
            Log.Changed("Skipped GPU lighting " + gpu, reason);
            return true;
        }

        // brightness 0-255 maps to the card's 1-10; speed 0 (fast) .. 9 (slow) maps to 6..1.
        // Wave is not available on these cards, so it falls back to color cycle.
        public void Set(Effect effect, byte r, byte g, byte b, byte brightness, int speed)
        {
            if (brightness == 0) { Off(); return; }
            byte mode;
            switch (effect)
            {
                case Effect.Pulse: mode = ModeBreathing; break;
                case Effect.Flash: mode = ModeFlash; break;
                case Effect.ColorCycle:
                case Effect.Wave: mode = ModeColorCycle; break;
                default: mode = ModeStatic; break;
            }
            int level = Math.Max(1, Math.Min(10, (brightness * 10 + 254) / 255));
            if (mode == ModeBreathing) level = 10; // the card breathes at full brightness only
            int s = Math.Max(0, Math.Min(9, speed));
            byte cardSpeed = (byte)(6 - (s * 5 + 4) / 9); // 0 -> 6 (fastest), 9 -> 1 (slowest)
            for (int z = 0; z < zones; z++) Send(mode, cardSpeed, (byte)level, r, g, b, (byte)z);
        }

        public void Off()
        {
            for (int z = 0; z < zones; z++) Send(ModeOff, 0x03, 0x01, 0, 0, 0, (byte)z);
        }

        void Send(byte mode, byte speed, byte level, byte r, byte g, byte b, byte zone)
        {
            var p = new byte[64];
            p[0] = 0x12;   // mode register
            p[1] = 0x01;
            p[2] = mode;
            p[3] = speed;
            p[4] = level;
            p[5] = r; p[6] = g; p[7] = b;
            p[8] = 0x00;
            p[9] = zone;
            p[10] = 0x00;  // no extra color list
            NvI2c.Write(gpu, address, p);
        }
    }
}
