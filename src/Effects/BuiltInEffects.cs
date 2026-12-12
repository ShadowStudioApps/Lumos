using System;
using System.Drawing;

namespace Prism
{
    // A full rainbow along every LED strip that flows with time; single-zone devices
    // (graphics card, memory, board LEDs) take the hue at their place in the order.
    sealed class RainbowSyncEffect : IEffect, ILedEffect, IHardwareEquivalent
    {
        public Effect HardwareEffect { get { return Effect.Wave; } }

        public string Id { get { return "rainbow-sync"; } }
        public string Name { get { return "Rainbow wave"; } }
        public EffectInputs Inputs { get { return EffectInputs.None; } }

        public Color ColorFor(EffectFrame f, int index, int count)
        {
            return ColorAt(f, index, count, index / (double)Math.Max(1, count));
        }

        public Color ColorAt(EffectFrame f, int index, int count, double x)
        {
            return ColorMath.FromHsv((x - f.Seconds / f.CycleSeconds) * 360, 1, 1);
        }
    }

    // Every LED of every device shows the same color, moving through all hues together.
    sealed class ColorCycleEffect : IEffect
    {
        public string Id { get { return "color-cycle"; } }
        public string Name { get { return "Color cycle"; } }
        public EffectInputs Inputs { get { return EffectInputs.None; } }

        public Color ColorFor(EffectFrame f, int index, int count)
        {
            return ColorMath.FromHsv(f.Seconds / f.CycleSeconds * 360, 1, 1);
        }
    }

    // The picked color fades in and out on every device at once.
    sealed class BreathingEffect : IEffect
    {
        public string Id { get { return "breathing"; } }
        public string Name { get { return "Breathing"; } }
        public EffectInputs Inputs { get { return EffectInputs.None; } }

        public Color ColorFor(EffectFrame f, int index, int count)
        {
            double cycle = 1.0 + 0.4 * f.Speed; // 1 s (fast) .. 4.6 s (slow)
            double level = (1 - Math.Cos(2 * Math.PI * (f.Seconds % cycle) / cycle)) / 2;
            return ColorMath.Scale(f.BaseColor, level * level); // squared: looks even to the eye
        }
    }

    // Short flashes of the picked color on every device at once.
    sealed class FlashEffect : IEffect
    {
        public string Id { get { return "flash"; } }
        public string Name { get { return "Flash"; } }
        public EffectInputs Inputs { get { return EffectInputs.None; } }

        public Color ColorFor(EffectFrame f, int index, int count)
        {
            double period = 0.8 + 0.2 * f.Speed; // 0.8 s (fast) .. 2.6 s (slow)
            return f.Seconds % period < 0.15 ? f.BaseColor : Color.Black;
        }
    }

    // Graphics card temperature as a color: blue (cool, 35 C) -> green -> yellow -> red (hot, 85 C).
    sealed class GpuTemperatureEffect : IEffect
    {
        public string Id { get { return "gpu-temperature"; } }
        public string Name { get { return "GPU temperature"; } }
        public EffectInputs Inputs { get { return EffectInputs.GpuTemperature; } }

        public Color ColorFor(EffectFrame f, int index, int count)
        {
            if (float.IsNaN(f.GpuTemperature)) return Color.FromArgb(40, 40, 40);
            double t = (f.GpuTemperature - 35) / 50.0;
            t = Math.Max(0, Math.Min(1, t));
            return ColorMath.FromHsv(240 - 240 * t, 1, 1);
        }
    }
}
