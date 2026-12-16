using System;
using System.Drawing;

namespace Prism
{
    enum HarmonyMode
    {
        Analogous,
        Complementary,
        Triad,
        SplitComplementary
    }

    static class Harmony
    {
        public static Color[] Suggest(Color baseColor, HarmonyMode mode, int count)
        {
            if (count < 1 || count > 5) throw new ArgumentOutOfRangeException("count");
            var result = new Color[count];
            result[0] = baseColor;
            if (count == 1) return result;

            double h, s, l;
            ToHsl(baseColor, out h, out s, out l);

            if (s < 0.08)
            {
                FillAchromatic(result, mode, l);
                return result;
            }

            double sat = Clamp(s, 0.65, 0.96);
            double lit = Clamp(l, 0.42, 0.62);
            double tint = Clamp(lit + 0.11, 0.48, 0.68);
            double shade = Clamp(lit - 0.08, 0.36, 0.56);

            switch (mode)
            {
                case HarmonyMode.Analogous:
                {
                    double[] offsets = { 30, -30, 60, -60 };
                    double[] lights = { lit, lit, tint, shade };
                    for (int i = 1; i < count; i++)
                        result[i] = FromHsl(h + offsets[i - 1], sat, lights[i - 1]);
                    break;
                }
                case HarmonyMode.Complementary:
                {
                    double opp = h + 180;
                    if (count == 2)
                    {
                        result[1] = FromHsl(opp, sat, lit);
                    }
                    else if (count == 3)
                    {
                        result[1] = FromHsl(h, Clamp(sat * 0.85, 0.6, 0.92), tint);
                        result[2] = FromHsl(opp, sat, lit);
                    }
                    else if (count == 4)
                    {
                        result[1] = FromHsl(h, Clamp(sat * 0.85, 0.6, 0.92), tint);
                        result[2] = FromHsl(opp, Clamp(sat * 0.85, 0.6, 0.92), tint);
                        result[3] = FromHsl(opp, sat, lit);
                    }
                    else
                    {
                        result[1] = FromHsl(h, Clamp(sat * 0.85, 0.6, 0.92), tint);
                        result[2] = FromHsl(opp, Clamp(sat * 0.85, 0.6, 0.92), tint);
                        result[3] = FromHsl(opp, sat, lit);
                        result[4] = FromHsl(opp, sat, shade);
                    }
                    break;
                }
                case HarmonyMode.Triad:
                {
                    double[] offsets = { 120, 240, 120, 240 };
                    double[] lights = { lit, lit, tint, tint };
                    for (int i = 1; i < count; i++)
                        result[i] = FromHsl(h + offsets[i - 1], sat, lights[i - 1]);
                    break;
                }
                case HarmonyMode.SplitComplementary:
                {
                    double[] offsets = { 150, 210, 150, 210 };
                    double[] lights = { lit, lit, tint, tint };
                    for (int i = 1; i < count; i++)
                        result[i] = FromHsl(h + offsets[i - 1], sat, lights[i - 1]);
                    break;
                }
            }
            return result;
        }

        static void FillAchromatic(Color[] result, HarmonyMode mode, double baseL)
        {
            double accentHue = mode == HarmonyMode.Analogous ? 210
                : mode == HarmonyMode.Complementary ? 195
                : mode == HarmonyMode.Triad ? 260 : 175;
            double[] steps = baseL < 0.5
                ? new[] { 0.42, 0.58, 0.72, 0.34 }
                : new[] { 0.38, 0.56, 0.46, 0.68 };
            double[] sats = { 0.32, 0.42, 0.24, 0.36 };
            double[] hueStep = { 0, 25, -25, 45 };
            for (int i = 1; i < result.Length; i++)
            {
                double li = steps[i - 1];
                if (Math.Abs(li - baseL) < 0.08) li = baseL < 0.5 ? li + 0.16 : li - 0.16;
                result[i] = FromHsl(accentHue + hueStep[i - 1], sats[i - 1], Clamp(li, 0.32, 0.76));
            }
        }

        public static void ToHsl(Color color, out double h, out double s, out double l)
        {
            double r = color.R / 255.0;
            double g = color.G / 255.0;
            double b = color.B / 255.0;
            double max = Math.Max(r, Math.Max(g, b));
            double min = Math.Min(r, Math.Min(g, b));
            double d = max - min;
            l = (max + min) / 2.0;
            if (d < 1e-6)
            {
                h = 0;
                s = 0;
                return;
            }
            s = d / (1 - Math.Abs(2 * l - 1));
            if (max == r) h = 60 * (((g - b) / d) % 6);
            else if (max == g) h = 60 * ((b - r) / d + 2);
            else h = 60 * ((r - g) / d + 4);
            if (h < 0) h += 360;
        }

        public static Color FromHsl(double h, double s, double l)
        {
            h = ((h % 360) + 360) % 360;
            s = Clamp(s, 0, 1);
            l = Clamp(l, 0, 1);
            double c = (1 - Math.Abs(2 * l - 1)) * s;
            double x = c * (1 - Math.Abs((h / 60) % 2 - 1));
            double m = l - c / 2.0;
            double r, g, b;
            if (h < 60) { r = c; g = x; b = 0; }
            else if (h < 120) { r = x; g = c; b = 0; }
            else if (h < 180) { r = 0; g = c; b = x; }
            else if (h < 240) { r = 0; g = x; b = c; }
            else if (h < 300) { r = x; g = 0; b = c; }
            else { r = c; g = 0; b = x; }
            return Color.FromArgb(To255(r + m), To255(g + m), To255(b + m));
        }

        static double Clamp(double value, double min, double max)
        {
            return Math.Max(min, Math.Min(max, value));
        }

        static int To255(double value)
        {
            return Math.Max(0, Math.Min(255, (int)Math.Round(value * 255)));
        }
    }
}
