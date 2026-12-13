using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;

namespace Prism
{
    static class CustomEffectCheck
    {
        static readonly double[] Positions = { 0, 0.01, 0.25, 0.5, 0.75, 0.99, 1 };

        public static void Run(Action<bool, string> check)
        {
            var library = new List<IEffect>();
            LibraryEffects.AddTo(library);
            var frame = new EffectFrame { Speed = 0, BaseColor = Color.Lime };
            foreach (string type in new[] { "meteor", "wipe", "collide", "twinkle" })
            {
                var preset = (CustomEffect)library.Find(e => ((CustomEffect)e).Type == type);
                string file = Path.Combine(LumosData.Folder, preset.Name + ".json");
                CustomFiles.Export(preset, file);
                var copy = CustomFiles.ReadImport(file, new IEffect[0]);
                check(copy.Id == preset.Id && copy.Name == preset.Name && copy.Type == type &&
                    copy.Size == preset.Size && copy.SpeedFactor == preset.SpeedFactor &&
                    copy.Backward == preset.Backward && copy.UsesPickedColor == preset.UsesPickedColor &&
                    Array.TrueForAll(Positions, x => copy.ColorAt(frame, 0, 1, x) == preset.ColorAt(frame, 0, 1, x)) &&
                    string.Join(",", Array.ConvertAll(copy.Stops, CustomFiles.Hex)) ==
                    string.Join(",", Array.ConvertAll(preset.Stops, CustomFiles.Hex)), type + " preset round-trip");

                bool deterministic = true, lit = true, continuous = true;
                for (int count = type == "twinkle" ? 1 : 2; count <= 5; count++)
                foreach (bool backward in new[] { false, true })
                {
                    var palette = new Color[] { Color.Black, Color.Red, Color.Blue, Color.Orange, Color.Cyan };
                    Array.Resize(ref palette, count);
                    var effect = new CustomEffect(preset.Id, type, type, palette, backward,
                        backward ? 1 : 0.1, 4, true, file);
                    CustomFiles.Export(effect, file);
                    var imported = CustomFiles.ReadImport(file, new IEffect[0]);
                    bool zoneLit = false, firstLit = false;
                    for (int tick = 0; tick <= 300; tick++)
                    {
                        frame.Seconds = tick / 60.0;
                        zoneLit |= (effect.ColorFor(frame, 0, 1).ToArgb() & 0xffffff) != 0;
                        firstLit |= (effect.ColorAt(frame, 0, 1, 0).ToArgb() & 0xffffff) != 0;
                        foreach (double x in Positions)
                        {
                            Color before = effect.ColorAt(frame, 0, 1, x);
                            Color after = imported.ColorAt(frame, 1, 2, x);
                            deterministic &= before.ToArgb() == after.ToArgb() &&
                                before.ToArgb() == effect.ColorAt(frame, 0, 1, x).ToArgb();
                        }
                    }
                    lit &= zoneLit && firstLit;
                    if (type == "wipe")
                    {
                        for (int i = 1; i <= count; i++)
                        foreach (double x in Positions)
                        {
                            frame.Seconds = i * frame.CycleSeconds / effect.SpeedFactor - 1e-8;
                            Color before = effect.ColorAt(frame, 0, 1, x);
                            frame.Seconds += 2e-8;
                            Color after = effect.ColorAt(frame, 0, 1, x);
                            continuous &= Close(before, after) && Close(after, i == count ? frame.BaseColor : palette[i]);
                        }
                    }
                }
                check(deterministic, type + " stable across devices, positions, palette sizes and directions");
                check(lit, type + " single zone and one-LED strip light up");
                if (type == "wipe") check(continuous, "wipe joins every color including the loop boundary");
            }

            var collision = new CustomEffect("", "", "collide", new[] { Color.Red, Color.Red }, false, 1, 4, false, null);
            foreach (double x in Positions)
            {
                var peaks = new Queue<int>();
                int maximum = 0;
                bool bright = false;
                for (int tick = 0; tick < 1200; tick++)
                {
                    frame.Seconds = tick / 120.0;
                    bool on = collision.ColorAt(frame, 0, 1, x).R > 80;
                    if (on && !bright)
                    {
                        while (peaks.Count > 0 && tick - peaks.Peek() >= 120) peaks.Dequeue();
                        peaks.Enqueue(tick);
                        maximum = Math.Max(maximum, peaks.Count);
                    }
                    bright = on;
                }
                check(maximum > 0 && maximum <= 3, "collide peak limit at maximum speed, x=" + x);
            }
        }

        static bool Close(Color a, Color b)
        {
            return Math.Abs(a.R - b.R) <= 1 && Math.Abs(a.G - b.G) <= 1 && Math.Abs(a.B - b.B) <= 1;
        }
    }
}
