using System;
using System.Drawing;

namespace Prism
{
    // Immutable snapshots can be shared by the editor preview and the frame thread.
    sealed class CustomEffect : IEffect, ILedEffect
    {
        public static readonly string[] Types = { "gradient", "comet", "pulse", "sparkle", "fade", "scanner",
            "meteor", "wipe", "collide", "twinkle", "ripple", "heartbeat", "aurora", "fireflies" };
        public string Id { get; private set; }
        public string Name { get; private set; }
        public EffectInputs Inputs { get { return EffectInputs.None; } }
        public readonly string Type, FilePath;
        public readonly bool Backward, UsesPickedColor, IsLibrary, IsEdited;
        public readonly double Size, SpeedFactor;
        readonly Color[] colors;
        public Color[] Stops { get { return (Color[])colors.Clone(); } }

        public CustomEffect(string id, string name, string type, Color[] stops, bool backward,
            double size, double speedFactor, bool picked, string path, bool library = false, bool edited = false)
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
            IsEdited = library && edited;
        }

        public CustomEffect WithColors(Color[] stops, bool picked, bool edited)
        {
            return new CustomEffect(Id, Name, Type, stops, Backward, Size, SpeedFactor, picked, FilePath, IsLibrary, edited);
        }

        public bool SameDefinition(CustomEffect other)
        {
            if (other == null || Name != other.Name || FilePath != other.FilePath || Type != other.Type ||
                Size != other.Size || SpeedFactor != other.SpeedFactor || Backward != other.Backward ||
                UsesPickedColor != other.UsesPickedColor || IsLibrary != other.IsLibrary ||
                IsEdited != other.IsEdited || colors.Length != other.colors.Length) return false;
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
            double time = frame.Seconds * SpeedFactor / frame.CycleSeconds;
            switch (Type)
            {
                case "meteor": // Follow the lead meteor, even in the gaps between tails.
                    return ColorMath.Scale(Blend(frame, Wrap((Backward ? -time : time) / colors.Length) * colors.Length),
                        0.72 + 0.28 * Math.Cos(time * Math.PI * 2));
                case "wipe": return Wipe(frame, time, 0, true);
                case "collide": return Collide(frame, 0.5, true);
                case "ripple": return Ripple(frame, time, 0.5, true);
                case "heartbeat": return Heartbeat(frame, 0.5, true);
                case "aurora": return Aurora(frame, time, 0.5);
                case "fireflies": return Fireflies(frame, time, 0.5, true);
                // Twinkle uses one representative star at the midpoint.
                default: return ColorAt(frame, deviceIndex, deviceCount, 0.5);
            }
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

        static double Smooth(double t)
        {
            t = Math.Max(0, Math.Min(1, t));
            return t * t * (3 - 2 * t);
        }

        Color Meteor(EffectFrame frame, double time, double x)
        {
            // Blend overlapping trails without a color jump when two heads cross.
            double r = 0, g = 0, b = 0, total = 0, peak = 0;
            for (int i = 0; i < 3; i++)
            {
                double head = time * (i == 0 ? 1 : i == 1 ? 0.89 : 1.13) + i * 0.347;
                double age = Wrap(head - x);
                double tail = Math.Min(age / Size, (1 - age) / 0.035);
                if (tail >= 1) continue;
                double light = 1 - Smooth(tail);
                light *= light;
                double hue = (Backward ? -time : time) + i;
                Color c = Blend(frame, Wrap(hue / colors.Length) * colors.Length);
                r += c.R * light;
                g += c.G * light;
                b += c.B * light;
                total += light;
                peak = Math.Max(peak, light);
            }
            if (total == 0) return Color.Black;
            double scale = peak / total;
            return Color.FromArgb((int)(r * scale), (int)(g * scale), (int)(b * scale));
        }

        Color Wipe(EffectFrame frame, double time, double x, bool zone)
        {
            // Extend travel beyond both edges so even the end LEDs finish blending
            // before the next stop becomes the starting color.
            int i = (int)(Math.Floor(time) % colors.Length);
            double edge = 0.32 * Size;
            double mix = zone ? Wrap(time) : (Wrap(time) * (1 + edge) - x) / edge;
            return ColorMath.Lerp(Stop(frame, i), Stop(frame, (i + 1) % colors.Length), Smooth(mix));
        }

        Color Collide(EffectFrame frame, double x, bool zone)
        {
            // Limit to one round in any rolling second. A pixel can see both
            // the inward head and the outward wave, even at maximum speed.
            double time = frame.Seconds * Math.Min(1, SpeedFactor / frame.CycleSeconds);
            int i = (int)(Math.Floor(time) % colors.Length);
            Color color = Stop(frame, Backward ? colors.Length - 1 - i : i);
            double phase = Wrap(time);
            double radius = Math.Abs(2 * x - 1);
            double approach = Math.Min(1, phase / 0.66);
            double distance = radius - (1 - approach);
            double head = 1 - Smooth(Math.Abs(distance) / (distance < 0 ? 0.14 : 0.12 + Size * 0.65));
            double burst = Math.Max(0, (phase - 0.66) / 0.34);
            double wave = 1 - Smooth(Math.Abs(radius - burst) / (0.2 + 0.6 * Size));
            double level = zone ? 0.3 + 0.65 * Smooth(approach) : Math.Max(head, wave * Smooth(burst * 5));
            return ColorMath.Scale(color, level * Smooth(phase / 0.09) * (1 - Smooth(burst)));
        }

        Color Twinkle(EffectFrame frame, double time, double x)
        {
            double seed = Math.Round(x * 1048576);
            double tick = time * (2.5 + Noise(seed + 1) * 3) + Noise(seed);
            double width = 0.22 + Size * 0.72;
            double light = 1 - Smooth(Math.Abs(Wrap(tick) * 2 - 1) / width);
            Color first = Stop(frame, 0);
            int star = colors.Length == 1 ? 0 : 1 + (int)(Noise(seed + 137 * Math.Floor(tick)) * (colors.Length - 1));
            return ColorMath.Lerp(ColorMath.Scale(first, 0.12), Stop(frame, star), light);
        }

        static double Bell(double p, double center, double halfWidth)
        {
            double d = Math.Abs(p - center);
            if (d >= halfWidth) return 0;
            return Smooth(1 - d / halfWidth);
        }

        static int PositiveMod(int value, int modulus)
        {
            int r = value % modulus;
            return r < 0 ? r + modulus : r;
        }

        Color Ripple(EffectFrame frame, double time, double x, bool zone)
        {
            double travel = time * 1.8;
            if (zone)
            {
                double phase = Wrap((Backward ? -travel : travel) / colors.Length) * colors.Length;
                double pulse = 0.45 + 0.55 * (0.5 - 0.5 * Math.Cos(travel * Math.PI * 2));
                return ColorMath.Scale(Blend(frame, phase), pulse);
            }
            double radius = Backward ? 1 - Math.Abs(2 * x - 1) : Math.Abs(2 * x - 1);
            double width = 0.08 + 0.36 * Size;
            int newest = (int)Math.Floor(travel);
            double r = 0, g = 0, b = 0, total = 0, peak = 0;
            for (int k = 0; k < 3; k++)
            {
                int ring = newest - k;
                double age = (travel - ring) / 2.2;
                if (age < 0 || age > 1.15) continue;
                double pos = age * 1.15;
                double shape = 1 - Smooth(Math.Abs(radius - pos) / width);
                if (shape <= 0) continue;
                double fade = Smooth(age / 0.08) * (1 - Smooth((age - 0.12) / 1.05));
                double light = shape * fade;
                if (light <= 0) continue;
                Color c = Stop(frame, PositiveMod(ring, colors.Length));
                r += c.R * light;
                g += c.G * light;
                b += c.B * light;
                total += light;
                peak = Math.Max(peak, light);
            }
            if (total == 0) return Color.Black;
            double scale = peak / total;
            return Color.FromArgb((int)(r * scale), (int)(g * scale), (int)(b * scale));
        }

        Color Heartbeat(EffectFrame frame, double x, bool zone)
        {
            // Cap below 1 beat per second so the double pulse never exceeds 2 peaks
            // in any rolling second, at any speed or palette size.
            double rate = Math.Min(0.95, 2.5 * SpeedFactor / frame.CycleSeconds);
            double radius = zone ? 0 : (Backward ? 1 - Math.Abs(2 * x - 1) : Math.Abs(2 * x - 1));
            double beatTime = frame.Seconds * rate - radius * 0.07;
            int beat = (int)Math.Floor(beatTime);
            double p = Wrap(beatTime);
            int idx = PositiveMod(beat, colors.Length);
            int next = (idx + 1) % colors.Length;
            if (Backward)
            {
                idx = colors.Length - 1 - idx;
                next = PositiveMod(idx - 1, colors.Length);
            }
            Color color = ColorMath.Lerp(Stop(frame, idx), Stop(frame, next), Smooth((p - 0.65) / 0.3));
            double lub = Bell(p, 0.18, 0.13);
            double dub = 0.62 * Bell(p, 0.42, 0.11);
            double pulse = Math.Max(lub, dub);
            double spread = zone ? 1 : 0.35 + 0.65 * (1 - Smooth(Math.Max(0, radius - Size) / 0.45));
            double level = 0.14 + 0.86 * pulse * spread;
            return ColorMath.Scale(color, level);
        }

        Color Aurora(EffectFrame frame, double time, double x)
        {
            double t = (Backward ? -time : time) * 0.45;
            double scale = 1.0 / (0.35 + Size * 1.4);
            double w1 = 0.5 + 0.5 * Math.Sin((x * scale - t) * Math.PI * 2);
            double w2 = 0.5 + 0.5 * Math.Sin((x * scale * 0.63 + t * 0.71 + 0.37) * Math.PI * 2);
            double w3 = 0.5 + 0.5 * Math.Sin((x * scale * 1.47 - t * 0.43 + 0.73) * Math.PI * 2);
            double pos = Wrap(w1 * 0.45 + w2 * 0.35 + w3 * 0.2 + t * 0.35) * colors.Length;
            double shimmer = 0.38 + 0.62 * (0.5 * w1 + 0.3 * w2 + 0.2 * w3);
            return ColorMath.Scale(Blend(frame, pos), shimmer);
        }

        Color Fireflies(EffectFrame frame, double time, double x, bool zone)
        {
            Color first = Stop(frame, 0);
            Color bg = ColorMath.Scale(first, 0.14);
            Color singleGlow = ColorMath.Lerp(first, Color.White, 0.35);
            double dir = Backward ? -1 : 1;
            double width = 0.05 + Size * 0.22;
            double r = 0, g = 0, b = 0, total = 0, peak = 0;
            int count = zone ? 2 : 5;
            for (int i = 0; i < count; i++)
            {
                double fadePhase = time * (0.55 + 0.35 * Noise(i * 31.1 + 3.7)) + Noise(i * 41.9 + 5.3);
                double glow = Math.Pow(0.5 - 0.5 * Math.Cos(Wrap(fadePhase) * Math.PI * 2), 2);
                double shape = 1;
                if (!zone)
                {
                    double pos = Wrap(Noise(i * 17.3 + 1.1) + dir * time * (0.12 + 0.06 * Noise(i * 23.7 + 2.3)) +
                        0.12 * Math.Sin(time * (0.9 + i * 0.27) + i * 1.9));
                    double d = Math.Abs(x - pos);
                    if (d > 0.5) d = 1 - d;
                    shape = 1 - Smooth(d / width);
                }
                double light = glow * shape;
                if (light <= 0) continue;
                Color c = colors.Length == 1
                    ? singleGlow
                    : Stop(frame, 1 + PositiveMod(i + (int)Math.Floor(fadePhase), colors.Length - 1));
                r += c.R * light;
                g += c.G * light;
                b += c.B * light;
                total += light;
                peak = Math.Max(peak, light);
            }
            if (total == 0) return bg;
            double scale = peak / total;
            Color fly = Color.FromArgb((int)(r * scale), (int)(g * scale), (int)(b * scale));
            return ColorMath.Lerp(bg, fly, Math.Min(1, peak));
        }

        public Color ColorAt(EffectFrame frame, int deviceIndex, int deviceCount, double x)
        {
            double time = frame.Seconds * SpeedFactor / frame.CycleSeconds;
            double phase = Backward ? -time : time;
            switch (Type)
            {
                case "meteor": return Meteor(frame, time, Backward ? 1 - x : x);
                case "wipe": return Wipe(frame, time, Backward ? 1 - x : x, false);
                case "collide": return Collide(frame, x, false);
                case "twinkle": return Twinkle(frame, time, Backward ? 1 - x : x);
                case "ripple": return Ripple(frame, time, x, false);
                case "heartbeat": return Heartbeat(frame, x, false);
                case "aurora": return Aurora(frame, time, x);
                case "fireflies": return Fireflies(frame, time, x, false);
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
