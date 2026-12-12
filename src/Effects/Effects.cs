using System;
using System.Collections.Generic;
using System.Drawing;

namespace Prism
{
    [Flags]
    public enum EffectInputs { None = 0, GpuTemperature = 2 }

    // What an effect sees on each frame.
    public sealed class EffectFrame
    {
        public double Seconds;        // time since the effect started
        public int Speed;             // 0 fast .. 9 slow (the Speed slider)
        public Color BaseColor;       // the color picked in Prism
        public float GpuTemperature;  // degrees C, NaN if unknown (if requested)

        // Seconds per full cycle for the current speed: 0 -> 2 s .. 9 -> 20 s.
        public double CycleSeconds { get { return 2 + Speed * 2; } }
    }

    // A software effect: Prism calls ColorFor for every device on every frame and sends the
    // result (rate-limited per device). Plugins implement this in a DLL under <Prism>\effects.
    public interface IEffect
    {
        string Id { get; }
        string Name { get; }
        EffectInputs Inputs { get; }
        Color ColorFor(EffectFrame frame, int deviceIndex, int deviceCount);
    }

    // Optional: an effect that draws each LED of an addressable strip separately.
    // x is the LED's index divided by the length of the longest strip in the PC, so a wave
    // moves at the same LEDs per second on every strip (fans, memory) and stays in sync.
    // Effects without it give every LED of a device the color from ColorFor.
    public interface ILedEffect
    {
        Color ColorAt(EffectFrame frame, int deviceIndex, int deviceCount, double x);
    }

    // Optional: the device's own built-in effect that looks like this one. Slow devices
    // (MaxFps <= 10, such as memory over SMBus) run it instead of streamed colors, so they
    // move smoothly; they follow brightness and speed but not the exact timing.
    public interface IHardwareEquivalent
    {
        Effect HardwareEffect { get; }
    }

    public static class EffectRegistry
    {
        // CodePlugins appends opt-in effects after these built-ins.
        public static List<IEffect> Load(List<string> problems)
        {
            var list = new List<IEffect> { new BreathingEffect(), new FlashEffect(), new ColorCycleEffect(), new RainbowSyncEffect(), new GpuTemperatureEffect() };
            LibraryEffects.AddTo(list);
            return list;
        }
    }

    public static class ColorMath
    {
        // h in degrees, s and v 0..1.
        public static Color FromHsv(double h, double s, double v)
        {
            h = ((h % 360) + 360) % 360;
            double c = v * s, x = c * (1 - Math.Abs((h / 60) % 2 - 1)), m = v - c;
            double r, g, b;
            if (h < 60) { r = c; g = x; b = 0; }
            else if (h < 120) { r = x; g = c; b = 0; }
            else if (h < 180) { r = 0; g = c; b = x; }
            else if (h < 240) { r = 0; g = x; b = c; }
            else if (h < 300) { r = x; g = 0; b = c; }
            else { r = c; g = 0; b = x; }
            return Color.FromArgb(To255(r + m), To255(g + m), To255(b + m));
        }

        public static Color Scale(Color c, double k)
        {
            k = Math.Max(0, Math.Min(1, k));
            return Color.FromArgb(To255(c.R / 255.0 * k), To255(c.G / 255.0 * k), To255(c.B / 255.0 * k));
        }

        public static Color Lerp(Color a, Color b, double t)
        {
            t = Math.Max(0, Math.Min(1, t));
            return Color.FromArgb((int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));
        }

        static int To255(double v)
        {
            return Math.Max(0, Math.Min(255, (int)Math.Round(v * 255)));
        }
    }
}
