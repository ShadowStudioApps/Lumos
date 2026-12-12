using System;
using System.Drawing;

namespace Prism
{
    // Immutable snapshots can be shared by the editor preview and the frame thread.
    sealed class CustomEffect : IEffect, ILedEffect
    {
        public static readonly string[] Types = { "gradient", "comet", "pulse", "sparkle", "fade", "scanner" };
        public string Id { get; private set; }
        public string Name { get; private set; }
        public EffectInputs Inputs { get { return EffectInputs.None; } }
        public readonly string Type, FilePath;
        public readonly bool Backward, UsesPickedColor, IsLibrary;
        public readonly double Size, SpeedFactor;
        readonly Color[] colors;
        public Color[] Stops { get { return (Color[])colors.Clone(); } }

        public CustomEffect(string id, string name, string type, Color[] stops, bool backward,
            double size, double speedFactor, bool picked, string path, bool library = false)
        {
            Id = id;
            Name = name;
            Type = type;
            colors = (Color[])stops.Clone();
            Backward = backward;
            Size = Math.Max(0.1, Math.Min(1, size));
            SpeedFactor = Math.Max(0.25, Math.Min(4, speedFactor));
            UsesPickedColor = picked;
            FilePath = path;
            IsLibrary = library;
        }

        public bool SameDefinition(CustomEffect other)
        {
            if (other == null || Name != other.Name || FilePath != other.FilePath || Type != other.Type ||
                Size != other.Size || SpeedFactor != other.SpeedFactor || Backward != other.Backward ||
                UsesPickedColor != other.UsesPickedColor || colors.Length != other.colors.Length) return false;
            for (int i = 0; i < colors.Length; i++)
                if (colors[i] != other.colors[i]) return false;
            return true;
        }

        public Color ColorFor(EffectFrame frame, int deviceIndex, int deviceCount)
        {
            // A single-zone device follows the moving Scanner head continuously.
            if (Type == "scanner")
            {
                double travel = ScannerTravel(frame);
                return Blend(frame, (1 - Math.Abs(1 - travel)) * (colors.Length - 1));
            }
            return ColorAt(frame, deviceIndex, deviceCount, 0.5);
        }

        static double Wrap(double phase) { return phase - Math.Floor(phase); }

        Color Stop(EffectFrame frame, int i)
        {
            return i == 0 && UsesPickedColor ? frame.BaseColor : colors[i];
        }

        Color Blend(EffectFrame frame, double position)
        {
            int i = Math.Min((int)position, colors.Length - 1);
            return ColorMath.Lerp(Stop(frame, i), Stop(frame, (i + 1) % colors.Length), position - i);
        }

        // Unfold one round trip onto [0, 2). Backward starts at the far end.
        double ScannerTravel(EffectFrame frame)
        {
            return 2 * Wrap(frame.Seconds * SpeedFactor / frame.CycleSeconds + (Backward ? 0.5 : 0));
        }

        Color Scanner(EffectFrame frame, double x)
        {
            double travel = ScannerTravel(frame);
            double head = 1 - Math.Abs(1 - travel);
            // Ahead of the head, the previous pass was on the other side of
            // the reflection. This lets the old trail fade through the turn.
            double behind = travel < 1 ? head - x : x - head;
            double age = behind >= 0 ? behind : (travel < 1 ? head + x : 2 - head - x);
            double tail = Math.Min(1, age / Size);
            // Feather the leading edge so a small movement never snaps a pixel on.
            if (behind < 0) tail = Math.Min(tail, -behind / Math.Min(0.085, Size * 0.5));
            if (tail >= 1) return Color.Black;
            double level = 1 - tail * tail * (3 - 2 * tail);
            return ColorMath.Scale(Blend(frame, head * (colors.Length - 1)), level);
        }

        public Color ColorAt(EffectFrame frame, int deviceIndex, int deviceCount, double x)
        {
            double time = frame.Seconds * SpeedFactor / frame.CycleSeconds;
            double phase = Backward ? -time : time;
            switch (Type)
            {
                case "gradient":
                    return Blend(frame, Wrap(x / Size - phase) * colors.Length);
                case "scanner": return Scanner(frame, x);
                case "comet":
                    double distance = Wrap(Backward ? x + time : time - x) / Size;
                    if (distance >= 1) return Color.Black;
                    return ColorMath.Scale(Blend(frame, distance * (colors.Length - 1)), 1 - distance);
                case "pulse":
                    // Ease out and back across the palette instead of looping the endpoints.
                    double pulse = 0.5 - 0.5 * Math.Cos(time * Math.PI * 2);
                    return Blend(frame, (Backward ? 1 - pulse : pulse) * (colors.Length - 1));
                case "sparkle":
                    // Equal LED indices have equal x on every strip. Stagger their flashes.
                    double seed = Math.Round(x * 1048576);
                    double tick = time * 12 + Noise(seed);
                    double random = Noise(seed + 137 * Math.Floor(tick));
                    if (random > 0.38) return Color.Black;
                    int i = Math.Min(colors.Length - 1, (int)(random / 0.38 * colors.Length));
                    return ColorMath.Scale(Stop(frame, Backward ? colors.Length - 1 - i : i), Math.Pow(1 - Wrap(tick), 2));
                default: // fade
                    return Blend(frame, Wrap(phase) * colors.Length);
            }
        }

        static double Noise(double seed)
        {
            return Wrap(Math.Sin(seed * 12.9898 + 78.233) * 43758.5453);
        }
    }
}
