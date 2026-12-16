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
            foreach (string type in new[] { "meteor", "wipe", "collide", "twinkle", "ripple", "heartbeat", "aurora", "fireflies" })
            {
                var presets = library.FindAll(e => ((CustomEffect)e).Type == type);
                var preset = (CustomEffect)presets[0];
                if (type == "ripple" || type == "heartbeat" || type == "aurora" || type == "fireflies")
                    check(presets.Count == 2, type + " has two library presets");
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
                for (int count = type == "twinkle" || type == "fireflies" ? 1 : 2; count <= 5; count++)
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

            foreach (int count in new[] { 2, 3, 5 })
            {
                var palette = new Color[] { Color.Red, Color.OrangeRed, Color.DeepPink, Color.Coral, Color.Crimson };
                Array.Resize(ref palette, count);
                var heart = new CustomEffect("", "", "heartbeat", palette, false, 1, 4, false, null);
                foreach (double x in Positions)
                {
                    var peaks = new Queue<int>();
                    int maximum = 0;
                    bool bright = false;
                    for (int tick = 0; tick < 1200; tick++)
                    {
                        frame.Seconds = tick / 120.0;
                        bool on = heart.ColorAt(frame, 0, 1, x).R > 110;
                        if (on && !bright)
                        {
                            while (peaks.Count > 0 && tick - peaks.Peek() >= 120) peaks.Dequeue();
                            peaks.Enqueue(tick);
                            maximum = Math.Max(maximum, peaks.Count);
                        }
                        bright = on;
                    }
                    check(maximum > 0 && maximum <= 3, "heartbeat peak limit at maximum speed, count=" + count + ", x=" + x);
                }
            }

            var aurora = new CustomEffect("", "", "aurora", new[] { Color.Cyan, Color.MediumPurple, Color.LimeGreen }, false, 0.7, 1, false, null);
            bool auroraNeverBlack = true;
            for (int tick = 0; tick < 300; tick++)
            {
                frame.Seconds = tick / 30.0;
                auroraNeverBlack &= (aurora.ColorFor(frame, 0, 1).ToArgb() & 0xffffff) != 0;
                foreach (double x in Positions)
                    auroraNeverBlack &= (aurora.ColorAt(frame, 0, 1, x).ToArgb() & 0xffffff) != 0;
            }
            check(auroraNeverBlack, "aurora is never fully black");
            CheckHarmony(check);
            CheckLibraryOverridesAndEditor(check);
        }

        static void CheckLibraryOverridesAndEditor(Action<bool, string> check)
        {
            var effects = new List<IEffect>();
            LibraryEffects.AddTo(effects);
            var original = (CustomEffect)effects.Find(e => e.Name == "Aurora");
            var newStops = new[] { Color.FromArgb(0x11, 0x22, 0x33), Color.FromArgb(0x44, 0x55, 0x66) };

            // Override round-trip and export of edited colors
            var edited = original.WithColors(newStops, true, true);
            CustomFiles.Save(edited);
            CustomFiles.Reload(effects);
            var reloaded = (CustomEffect)effects.Find(e => e.Id == original.Id);
            check(reloaded.IsLibrary && reloaded.IsEdited && reloaded.UsesPickedColor &&
                reloaded.Stops.Length == 2 && reloaded.Stops[0].ToArgb() == newStops[0].ToArgb() &&
                reloaded.Stops[1].ToArgb() == newStops[1].ToArgb(),
                "library override round-trip preserves colors and picked flag");

            string exportedFile = Path.Combine(LumosData.Folder, "aurora-edited.json");
            CustomFiles.Export(reloaded, exportedFile);
            string exportedJson = File.ReadAllText(exportedFile);
            check(exportedJson.Contains("#112233") && exportedJson.Contains("#445566"),
                "exporting an edited Library effect writes its edited colors");

            // Library IDs remain reserved for imports
            bool importRejected = false;
            try { CustomFiles.ReadImport(exportedFile, effects); }
            catch (InvalidDataException) { importRejected = true; }
            check(importRejected, "Library IDs remain reserved for imports");

            // Override cannot change type, size, speedFactor, direction or name
            string tamperedPath = CustomFiles.OverridePath(original.Id);
            File.WriteAllText(tamperedPath,
                "{\"id\":\"00000000-0000-0000-0000-000000000001\",\"name\":\"Hacked\",\"type\":\"comet\"," +
                "\"direction\":\"backward\",\"size\":0.1,\"speedFactor\":4," +
                "\"colors\":[\"#AA1122\",\"#334455\"],\"usesPickedColor\":false}");
            CustomFiles.Reload(effects);
            reloaded = (CustomEffect)effects.Find(e => e.Id == original.Id);
            check(reloaded.Name == original.Name && reloaded.Type == original.Type &&
                reloaded.Backward == original.Backward && reloaded.Size == original.Size &&
                reloaded.SpeedFactor == original.SpeedFactor &&
                reloaded.Stops[0].ToArgb() == Color.FromArgb(0xAA, 0x11, 0x22).ToArgb(),
                "library override cannot change type, size, speed, direction or name");

            // Reset restores the original Library definition
            CustomFiles.ResetLibraryOverride(original.Id);
            CustomFiles.Reload(effects);
            reloaded = (CustomEffect)effects.Find(e => e.Id == original.Id);
            check(!reloaded.IsEdited && !reloaded.UsesPickedColor &&
                string.Join(",", Array.ConvertAll(reloaded.Stops, CustomFiles.Hex)) ==
                string.Join(",", Array.ConvertAll(original.Stops, CustomFiles.Hex)),
                "reset restores original Library colors and clears edited flag");

            // Invalid and oversized overrides are ignored without crashing
            Directory.CreateDirectory(CustomFiles.OverridesFolder);
            string unknownId = Path.Combine(CustomFiles.OverridesFolder, Guid.NewGuid().ToString() + ".json");
            File.WriteAllText(unknownId, "{\"colors\":[\"#112233\",\"#445566\"],\"usesPickedColor\":false}");
            File.WriteAllText(tamperedPath, "{\"colors\":[\"#ZZZZZZ\",\"#445566\"],\"usesPickedColor\":false}");
            var ripple = (CustomEffect)effects.Find(e => ((CustomEffect)e).Type == "ripple");
            string badCountPath = CustomFiles.OverridePath(ripple.Id);
            File.WriteAllText(badCountPath, "{\"colors\":[\"#112233\"],\"usesPickedColor\":false}");
            var fire = (CustomEffect)effects.Find(e => e.Name == "Fire");
            string badJsonPath = CustomFiles.OverridePath(fire.Id);
            File.WriteAllText(badJsonPath, "{not valid json");
            var ice = (CustomEffect)effects.Find(e => e.Name == "Ice");
            string oversizedPath = CustomFiles.OverridePath(ice.Id);
            File.WriteAllText(oversizedPath, "{\"colors\":[\"#112233\",\"#445566\"],\"usesPickedColor\":false,\"pad\":\"" + new string('a', 70000) + "\"}");

            CustomFiles.Reload(effects);
            var afterInvalid = (CustomEffect)effects.Find(e => e.Id == original.Id);
            var rippleAfter = (CustomEffect)effects.Find(e => e.Id == ripple.Id);
            var fireAfter = (CustomEffect)effects.Find(e => e.Id == fire.Id);
            var iceAfter = (CustomEffect)effects.Find(e => e.Id == ice.Id);
            check(!afterInvalid.IsEdited && !rippleAfter.IsEdited && !fireAfter.IsEdited && !iceAfter.IsEdited,
                "invalid, wrong-ID, bad-count, malformed and oversized overrides are ignored");
            File.Delete(unknownId);
            File.Delete(tamperedPath);
            File.Delete(badCountPath);
            File.Delete(badJsonPath);
            File.Delete(oversizedPath);

            // Unique default names never collide with existing Library or user names
            var names = new List<string>();
            foreach (var e in effects) names.Add(e.Name);
            string firstCopy = EffectEditor.UniqueName("Aurora", names);
            names.Add(firstCopy);
            string secondCopy = EffectEditor.UniqueName("Aurora", names);
            string freshName = EffectEditor.UniqueName("Unique Wave", names);
            check(firstCopy == "Aurora 2" && secondCopy == "Aurora 3" && freshName == "Unique Wave",
                "unique default names avoid existing Library and user effect names");

            // Colors-only editor enforces per-type color-count rules
            var settings = new Settings();
            var devices = new List<IDevice>();
            var twoStopGradient = original.WithColors(new[] { Color.Red, Color.Blue }, false, false);
            var fiveStopGradient = original.WithColors(new[] { Color.Red, Color.Orange, Color.Yellow, Color.Green, Color.Blue }, false, false);
            var firefliesLib = (CustomEffect)effects.Find(e => ((CustomEffect)e).Type == "fireflies");
            var oneStopFireflies = firefliesLib.WithColors(new[] { Color.Gold }, false, false);
            var twoStopFireflies = firefliesLib.WithColors(new[] { Color.Gold, Color.Lime }, false, false);
            using (var edMin = new EffectEditor(settings, twoStopGradient, false, effects, devices, settings, true))
            using (var edMax = new EffectEditor(settings, fiveStopGradient, false, effects, devices, settings, true))
            using (var edOne = new EffectEditor(settings, oneStopFireflies, false, effects, devices, settings, true))
            using (var edTwo = new EffectEditor(settings, twoStopFireflies, false, effects, devices, settings, true))
            {
                check(!edMin.CanRemoveColor && edMin.CanAddColor &&
                    !edMax.CanAddColor && edMax.CanRemoveColor &&
                    !edOne.CanRemoveColor && edOne.CanAddColor &&
                    edTwo.CanRemoveColor && edTwo.CanAddColor,
                    "colors-only editor keeps per-type color-count rules");
            }
        }

        static void CheckHarmony(Action<bool, string> check)
        {
            var modes = new[] { HarmonyMode.Analogous, HarmonyMode.Complementary, HarmonyMode.Triad, HarmonyMode.SplitComplementary };
            Color cyan = Color.FromArgb(0, 180, 255);
            double baseH, baseS, baseL;
            Harmony.ToHsl(cyan, out baseH, out baseS, out baseL);

            bool countsAndBase = true;
            foreach (var mode in modes)
            for (int count = 1; count <= 5; count++)
            {
                Color[] colors = Harmony.Suggest(cyan, mode, count);
                countsAndBase &= colors.Length == count && colors[0].ToArgb() == cyan.ToArgb();
            }
            check(countsAndBase, "Harmony returns requested count with base color first");

            Color[] analogous = Harmony.Suggest(cyan, HarmonyMode.Analogous, 5);
            check(HueNear(analogous[1], baseH + 30) && HueNear(analogous[2], baseH - 30) &&
                HueNear(analogous[3], baseH + 60) && HueNear(analogous[4], baseH - 60),
                "Harmony Analogous hues are ~30 degrees apart");

            Color[] comp = Harmony.Suggest(cyan, HarmonyMode.Complementary, 4);
            check(HueNear(comp[1], baseH) && HueNear(comp[2], baseH + 180) && HueNear(comp[3], baseH + 180),
                "Harmony Complementary includes opposite and tints");

            Color[] triad = Harmony.Suggest(cyan, HarmonyMode.Triad, 3);
            check(HueNear(triad[1], baseH + 120) && HueNear(triad[2], baseH + 240),
                "Harmony Triad uses 120 degree steps");

            Color[] split = Harmony.Suggest(cyan, HarmonyMode.SplitComplementary, 3);
            check(HueNear(split[1], baseH + 150) && HueNear(split[2], baseH + 210),
                "Harmony Split-complementary uses 150 and 210 degree offsets");

            bool achromaticOk = true;
            foreach (Color neutral in new[] { Color.Black, Color.FromArgb(128, 128, 128), Color.White })
            foreach (var mode in modes)
            for (int count = 2; count <= 5; count++)
            {
                Color[] colors = Harmony.Suggest(neutral, mode, count);
                bool allEqual = true;
                for (int i = 1; i < colors.Length; i++)
                    if (colors[i].ToArgb() != colors[0].ToArgb()) allEqual = false;
                achromaticOk &= colors.Length == count && colors[0].ToArgb() == neutral.ToArgb() && !allEqual;
            }
            check(achromaticOk, "Harmony handles black, gray and white bases with distinct colors");
        }

        static bool HueNear(Color color, double expected)
        {
            double h, s, l;
            Harmony.ToHsl(color, out h, out s, out l);
            double target = ((expected % 360) + 360) % 360;
            double diff = Math.Abs(h - target);
            if (diff > 180) diff = 360 - diff;
            return s > 0.5 && diff <= 3.0;
        }

        static bool Close(Color a, Color b)
        {
            return Math.Abs(a.R - b.R) <= 1 && Math.Abs(a.G - b.G) <= 1 && Math.Abs(a.B - b.B) <= 1;
        }
    }
}
