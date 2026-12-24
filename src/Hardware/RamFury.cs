using System;
using System.Collections.Generic;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;
using System.Security;
using System.Text;
using System.Threading;

namespace Prism
{
    // Kingston FURY DDR5 RGB lighting controllers (one per stick, SMBus 0x60 + slot).
    // Only the lighting controller addresses are ever written; the SPD hub (0x50-0x57) and
    // PMIC (0x48-0x4F) are never touched. Nothing is saved on the modules.
    public sealed class RamFury : IDisposable
    {
        const int Port = 0;
        const byte RegTransaction = 0x08, Begin = 0x53, End = 0x44;
        const byte RegMode = 0x09, RegIndex = 0x0B, RegDirection = 0x0C, RegDelay = 0x0D, RegSpeed = 0x0E, RegBrightness = 0x20, RegSlotCount = 0x27;
        const byte RegColorCount = 0x30, RegColor0 = 0x31;
        const byte ModeStatic = 0x00, ModeRainbow = 0x01, ModeBreath = 0x03;
        const int DelayMs = 10;

        readonly PawnSmbus bus;
        public readonly List<byte> Addresses = new List<byte>();

        RamFury(PawnSmbus bus)
        {
            this.bus = bus;
        }

        // Finds FURY controllers: an address must answer a plain read, then return the "FURY"
        // signature inside a begin/end transaction. Returns null when none is found.
        public static RamFury Open(string modulePath)
        {
            return Open(ReadMemoryManufacturers, () => ProbeControllers(System.IO.File.ReadAllBytes(modulePath)));
        }

        public static RamFury Open(byte[] moduleBytes)
        {
            return Open(ReadMemoryManufacturers, () => ProbeControllers(moduleBytes));
        }

        internal static RamFury Open(Func<IEnumerable<string>> readManufacturers, Func<RamFury> probe)
        {
            return CanProbe(readManufacturers) ? probe() : null;
        }

        internal static bool CanProbe(Func<IEnumerable<string>> readManufacturers)
        {
            const string key = "Kingston FURY DDR5 SMBus probe";
            try
            {
                if (readManufacturers().Any(IsKingstonManufacturer)) return true;
                Log.Changed(key, "Skipped because Win32_PhysicalMemory reported no Kingston manufacturer.");
            }
            catch (Exception ex)
            {
                if (!(ex is ManagementException || ex is COMException ||
                    ex is UnauthorizedAccessException || ex is SecurityException)) throw;
                Log.Changed(key, "Skipped because Win32_PhysicalMemory could not be read: " + ex.Message);
            }
            return false;
        }

        private static bool IsKingstonManufacturer(string value)
        {
            switch ((value ?? "").Trim().ToUpperInvariant())
            {
                case "KINGSTON":
                case "KINGSTON TECHNOLOGY":
                case "KINGSTON TECHNOLOGY COMPANY, INC.":
                case "KINGSTON TECHNOLOGY CORPORATION":
                case "0198":
                case "0X0198":
                    return true;
                default:
                    return false;
            }
        }

        internal static IEnumerable<string> ReadMemoryManufacturers()
        {
            using (var search = new ManagementObjectSearcher("SELECT Manufacturer FROM Win32_PhysicalMemory"))
            using (var modules = search.Get())
                foreach (ManagementObject module in modules)
                    using (module) yield return module["Manufacturer"] as string;
        }

        private static RamFury ProbeControllers(byte[] moduleBytes)
        {
            var bus = PawnSmbus.Open(moduleBytes);
            var ram = new RamFury(bus);
            try
            {
                for (byte a = 0x60; a <= 0x67; a++)
                {
                    try { bus.Transfer(Port, a, true, 0, PawnSmbus.ProtoByte); }
                    catch (SmbusBusyException) { throw; }
                    catch { continue; } // nothing at this address
                    if (ram.IsFury(a)) ram.Addresses.Add(a);
                }
            }
            catch
            {
                ram.Dispose();
                throw;
            }
            if (ram.Addresses.Count == 0) { ram.Dispose(); return null; }
            return ram;
        }

        // Full "FURY" signature, or "?URY" (some sticks return a different first register)
        // backed by a known FURY DDR5 model code in register 0x06.
        bool IsFury(byte a)
        {
            string sig = Signature(a);
            if (sig == "FURY") return true;
            if (sig == null || sig.Length != 4 || sig.Substring(1) != "URY") return false;
            Write(a, RegTransaction, Begin);
            try
            {
                int word = ReadWord(a, 0x06);
                if (word < 0) return false;
                int model = (word >> 8) & 0xFF;
                return model == 0x10 || model == 0x11 || model == 0x12 || model == 0x15;
            }
            finally
            {
                Write(a, RegTransaction, End);
            }
        }

        public string Signature(byte a)
        {
            Write(a, RegTransaction, Begin);
            try
            {
                var sb = new StringBuilder();
                for (byte reg = 1; reg <= 4; reg++)
                {
                    int word = ReadWord(a, reg);
                    if (word < 0) return null;
                    sb.Append((char)((word >> 8) & 0xFF));
                }
                return sb.ToString();
            }
            finally
            {
                Write(a, RegTransaction, End);
            }
        }

        public int ReadWord(byte a, byte reg)
        {
            for (int attempt = 0; attempt < 3; attempt++)
            {
                try
                {
                    ulong[] r = bus.Transfer(Port, a, true, reg, PawnSmbus.ProtoWordData);
                    Thread.Sleep(DelayMs);
                    int w = (int)(r[0] & 0xFFFF);
                    if (w != 0xFFFF) return w;
                }
                catch (SmbusBusyException) { throw; }
                catch
                {
                    Thread.Sleep(DelayMs);
                }
            }
            return -1;
        }

        // brightness 0-255 maps to the module's 0-100; speed 0 (fast) .. 9 (slow).
        // True after a full static Set at 100% brightness, so color-only updates are valid.
        bool colorOnlyReady;

        // ---- Per-LED (direct) mode: mode 0x10, LED i color at 0x50+3i (R), 0x51+3i (G),
        // 0x52+3i (B), 12 LEDs per DDR5 stick (register map as in OpenRGB). ----
        public const int LedsPerStick = 12;
        const byte ModeDirect = 0x10, RegLedBase = 0x50;
        bool directReady;
        int[,] cache; // last value per stick and register, -1 = unknown

        // sticks[k] = 36 bytes (R, G, B per LED) for the k-th stick in slot order. Only
        // registers whose value changed are written, without the 10 ms settle between them.
        public void SetDirect(byte[][] sticks)
        {
            colorOnlyReady = false;
            if (!directReady)
            {
                cache = new int[Addresses.Count, 256];
                for (int k = 0; k < Addresses.Count; k++) for (int r = 0; r < 256; r++) cache[k, r] = -1;
                All(RegTransaction, Begin);
                All(RegIndex, 0);
                All(RegTransaction, End);
            }
            All(RegTransaction, Begin);
            try
            {
                Cached(RegMode, k => ModeDirect);
                Cached(RegBrightness, k => 100);
                Cached(RegSlotCount, k => (byte)Math.Min(Addresses.Count, 4));
                for (int i = 0; i < LedsPerStick; i++)
                    for (int c = 0; c < 3; c++)
                    {
                        int idx = i * 3 + c;
                        Cached((byte)(RegLedBase + idx), k => k < sticks.Length && idx < sticks[k].Length ? sticks[k][idx] : (byte)0);
                    }
            }
            finally
            {
                All(RegTransaction, End);
            }
            directReady = true;
            bus.WriteCompleted();
        }

        void Cached(byte reg, Func<int, byte> value)
        {
            for (int k = 0; k < Addresses.Count; k++)
            {
                byte v = value(k);
                if (cache[k, reg] == v) continue;
                Write(Addresses[k], reg, v, false);
                cache[k, reg] = v;
            }
        }

        // Software effects: the first call sets static mode at full brightness; later calls
        // write only the three color registers (5 register writes instead of 13).
        public void SetColor(byte r, byte g, byte b)
        {
            directReady = false;
            if (!colorOnlyReady)
            {
                Set(Effect.Static, r, g, b, 255, 0);
                colorOnlyReady = true;
                return;
            }
            All(RegTransaction, Begin);
            try
            {
                All(RegColor0, r);
                All((byte)(RegColor0 + 1), g);
                All((byte)(RegColor0 + 2), b);
            }
            finally
            {
                All(RegTransaction, End);
            }
            bus.WriteCompleted();
        }

        public void Set(Effect effect, byte r, byte g, byte b, byte brightness, int speed)
        {
            // Direction 0x02 makes the rainbow travel top to bottom like the fans (seen on the
            // owner's PC); the modules' default 0x01 runs it the other way. Other modes keep 0x01.
            bool rainbow = effect == Effect.ColorCycle || effect == Effect.Wave;
            Set(effect, r, g, b, brightness, (byte)Math.Max(0, Math.Min(9, speed)), (byte)(rainbow ? 0x02 : 0x01));
        }

        // direction: value of the direction register (0x01 = the modules' default).
        // furySpeed: raw value of the speed register.
        public void Set(Effect effect, byte r, byte g, byte b, byte brightness, byte furySpeed, byte direction)
        {
            colorOnlyReady = false;
            directReady = false;
            byte mode;
            switch (effect)
            {
                case Effect.Pulse: mode = ModeBreath; break;
                case Effect.ColorCycle:
                case Effect.Wave: mode = ModeRainbow; break;
                default: mode = ModeStatic; break; // Flash has no FURY equivalent: shown static
            }
            byte level = (byte)Math.Max(0, Math.Min(100, (brightness * 100 + 127) / 255));
            // Preamble: reset the sync index on every stick.
            All(RegTransaction, Begin);
            All(RegIndex, 0);
            All(RegTransaction, End);

            All(RegTransaction, Begin);
            try
            {
                All(RegMode, mode);
                All(RegDirection, direction);
                All(RegDelay, 0x00);
                All(RegSpeed, mode == ModeStatic ? (byte)0 : furySpeed);
                if (mode != ModeRainbow)
                {
                    All(RegColorCount, 1);
                    All(RegColor0, r);
                    All((byte)(RegColor0 + 1), g);
                    All((byte)(RegColor0 + 2), b);
                }
                All(RegBrightness, level);
                All(RegSlotCount, (byte)Math.Min(Addresses.Count, 4));
            }
            finally
            {
                All(RegTransaction, End);
            }
            bus.WriteCompleted();
        }

        // Writes one register to every stick in slot order.
        void All(byte reg, byte value)
        {
            foreach (byte a in Addresses) Write(a, reg, value, false);
            Thread.Sleep(DelayMs);
        }

        public void Off()
        {
            Set(Effect.Static, 0, 0, 0, 0, 0);
        }

        void Write(byte address, byte reg, byte value)
        {
            Write(address, reg, value, true);
        }

        void Write(byte address, byte reg, byte value, bool delay)
        {
            if (address < 0x60 || address > 0x67) throw new InvalidOperationException("Refusing to write outside 0x60-0x67");
            Exception last = null;
            for (int attempt = 0; attempt < 3; attempt++)
            {
                try
                {
                    bus.Transfer(Port, address, false, reg, PawnSmbus.ProtoByteData, value);
                    if (delay) Thread.Sleep(DelayMs);
                    return;
                }
                catch (SmbusBusyException)
                {
                    directReady = colorOnlyReady = false;
                    if (attempt == 2) throw;
                    Thread.Sleep(25 << attempt);
                }
                catch (Exception ex)
                {
                    directReady = colorOnlyReady = false;
                    last = ex;
                    Thread.Sleep(30 * (attempt + 1));
                }
            }
            throw last;
        }

        public void Dispose()
        {
            bus.Dispose();
        }
    }
}
