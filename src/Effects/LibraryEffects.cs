using System;
using System.Collections.Generic;
using System.Web.Script.Serialization;

namespace Prism
{
    // These definitions live in the assembly. Reference JSON is produced with
    // CustomFiles.Export, never read from the samples directory at runtime.
    static class LibraryEffects
    {
        public const string RetiredGalaxyId = "fd505e98-d017-4b37-a442-0ef5f07b403c";

        public static List<CustomEffect> Defaults()
        {
            var list = new List<IEffect>();
            AddTo(list);
            var result = new List<CustomEffect>(list.Count);
            foreach (var item in list) result.Add((CustomEffect)item);
            return result;
        }

        public static void AddTo(List<IEffect> effects)
        {
            var reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "static" };
            foreach (var effect in effects) reserved.Add(effect.Id);

            Add(effects, reserved, "1bf90f0c-4fbd-466c-a352-49e7129e1c81", "Ocean wave", "gradient",
                "#0A2A6B #0077B6 #00B4D8 #90E0EF", "forward", 0.8, 0.7);
            Add(effects, reserved, "64af3256-1d33-4cec-9baa-ed7d8e1f8ff6", "Ocean comet", "comet",
                "#D6FFFF #00DCE6 #155AFF", "forward", 0.7, 2);
            Add(effects, reserved, "5b669a10-f1d2-483a-b9bc-2a40239ee111", "Sunset fade", "fade",
                "#FF9B38 #FF4063 #902DCC", "forward", 1, 1);
            Add(effects, reserved, "288e9e08-00a2-411a-bedb-30278125b9de", "Fire", "gradient",
                "#7A0000 #FF3B00 #FF9F00 #FFD166", "backward", 0.5, 1.5);
            Add(effects, reserved, "e472cdf8-21cb-409e-b8a7-2cd34aaf11c2", "Aurora", "gradient",
                "#00FFA3 #00B3FF #8A2BE2 #36E7BB", "forward", 1, 0.4);
            Add(effects, reserved, "abd4f5a6-ddcf-4c97-a342-5dc4eaaed184", "Neon city", "gradient",
                "#FF00E5 #00F0FF #7A00FF", "forward", 0.6, 1.3);
            Add(effects, reserved, "e1872deb-ae78-44ab-bb11-50e5197d7b46", "Candle", "pulse",
                "#FF8A00 #FFB347", "forward", 1, 0.45);
            Add(effects, reserved, "103f3d4c-3c42-4e4b-8a37-034b5d472e40", "Matrix", "comet",
                "#CCFFCC #00FF41 #003B00", "backward", 0.55, 3.1);
            Add(effects, reserved, "201b7a90-00a1-489f-951e-64883b1dab79", "Lava", "fade",
                "#FF2400 #FF6A00 #7A0A00", "forward", 1, 0.65);
            Add(effects, reserved, "451fc9cd-21fb-4d3f-a460-d0eaa58b3595", "Ice", "gradient",
                "#E0FFFF #7FDBFF #0074D9", "backward", 1, 0.6);
            Add(effects, reserved, "bad194e6-1ab8-4c57-b496-c12d2c5755c1", "Forest", "gradient",
                "#0B6623 #2ECC71 #A3E635", "forward", 0.75, 0.8);
            Add(effects, reserved, "c65cb544-5073-44ef-8cdc-9c49afccb9fb", "Cotton candy", "fade",
                "#FF9ECF #A0E7FF #FFFFFF", "forward", 1, 0.55);
            Add(effects, reserved, "1bad4c95-d6ff-4ae3-a2a5-49afb139af88", "Gold shine", "comet",
                "#FFF7CC #FFC400 #7A5C00", "forward", 0.9, 1.35);
            Add(effects, reserved, "33231944-ade0-4894-a365-6af67c7b8ded", "Rose gold", "gradient",
                "#B76E79 #E8B4B8 #FFD1C1", "forward", 0.9, 0.55);
            Add(effects, reserved, "4ab58013-8ec8-400d-ae25-75fcf6cfff66", "Cyberpunk", "comet",
                "#FF2A6D #D1F7FF #05D9E8", "backward", 0.82, 1.9);
            Add(effects, reserved, "11a26a54-7300-497c-925f-861bf51c442e", "Tropical", "gradient",
                "#FF6B6B #FFD93D #6BCB77 #4D96FF", "forward", 1, 1.2);
            Add(effects, reserved, "252c2ccf-80c6-4799-b5ab-820c829b40e4", "Emerald", "gradient",
                "#013220 #00A86B #7CFFCB", "backward", 0.85, 0.65);
            Add(effects, reserved, "121453da-76b6-4439-9993-d32538b37e59", "Royal", "fade",
                "#1D0B4B #4B2DB5 #D4AF37", "forward", 1, 0.8);
            Add(effects, reserved, "6203add2-b3ee-4997-9205-c94f4d79e440", "Cherry blossom", "fade",
                "#FFC1D6 #FF7AA8 #FFFFFF", "forward", 1, 0.6);
            Add(effects, reserved, "dd96107e-4324-4945-865d-6cecf3aa80fa", "Blue lightning", "comet",
                "#FFFFFF #66CCFF #0033FF", "forward", 0.46, 3.2);
            Add(effects, reserved, "e63dca52-2961-4d44-8b46-76b126ba488c", "Red scanner", "scanner",
                "#FF0000 #7A0000", "forward", 0.54, 1.5);
            Add(effects, reserved, "4b51fd04-e531-4245-9b96-c25c8ecc1922", "Blue scanner", "scanner",
                "#00A2FF #003A66", "backward", 0.68, 1.2);
            Add(effects, reserved, "fece32af-f92b-41eb-8de8-06cc57df253b", "Ember", "pulse",
                "#FF3D00 #FFAB00", "forward", 1, 0.75);
            Add(effects, reserved, "04a40632-1b94-4db5-aa3c-0ede1594e89a", "Synthwave", "gradient",
                "#FF00A8 #7A00FF #00E5FF", "backward", 0.95, 1.15);
            Add(effects, reserved, "5492424e-7f0a-48ef-a10a-d5c4615b20cf", "Sandstorm", "gradient",
                "#C2A25A #E6C98A #8A6B33", "forward", 0.6, 0.7);
            Add(effects, reserved, "7ac1911a-0492-4b9d-9639-8194edc0c024", "Deep space", "fade",
                "#081752 #0865A8 #35155C", "forward", 1, 0.45);
            Add(effects, reserved, "9b70d474-505e-4faa-8107-4e845cd87d6e", "Perseid rain", "meteor",
                "#DCF9FF #4BB6FF #8866FF", "forward", 0.28, 2.4);
            Add(effects, reserved, "28965cf7-9cb4-47ac-99e7-660cdab377c3", "Sunrise wipe", "wipe",
                "#4C208F #FF4964 #FFB52E", "forward", 0.45, 2.5);
            Add(effects, reserved, "0c6a7a3a-dc7a-422a-848c-f08cdf69a3df", "Plasma impact", "collide",
                "#00E1FF #FB4199 #AF61FF", "forward", 0.6, 3);
            Add(effects, reserved, "ec3dc6b2-1929-47b1-a02c-e10aa3775db3", "Starry night", "twinkle",
                "#324AC4 #FFE5A8 #9EDAFF #FFEFFF", "forward", 0.6, 1.4);
            Add(effects, reserved, "dd543137-dd3f-4e20-8820-374b102adfa3", "Pond ripples", "ripple",
                "#00B4D8 #00E5B8 #2B6CFF", "forward", 0.45, 1.4);
            Add(effects, reserved, "6f48b5d9-3480-45b6-83c5-c652ed2bc828", "Prism rings", "ripple",
                "#FF3B9A #1EE3CF #FFB830", "backward", 0.55, 1.2);
            Add(effects, reserved, "924a1056-9c1a-4479-b1f4-8709883a79cd", "Crimson pulse", "heartbeat",
                "#FF1E42 #FF5E3A #D9147A", "forward", 0.75, 1.8);
            Add(effects, reserved, "00e20d4c-eb19-4c94-ba76-2d109106d6c5", "Violet heartbeat", "heartbeat",
                "#9B4DFF #2CE6C8 #FFBE3B", "forward", 0.65, 1.5);
            Add(effects, reserved, "059453a6-8258-4fbb-b46a-8d929cf1c319", "Northern lights", "aurora",
                "#19E69B #19B8E6 #5C4DFF #2EE6C5", "forward", 0.7, 0.9);
            Add(effects, reserved, "6f2eb271-5bef-4c09-a7f6-1dc61f79da97", "Polar curtain", "aurora",
                "#14D9B8 #7A3DFF #FF4D94", "backward", 0.85, 0.75);
            Add(effects, reserved, "303d172d-da3f-4707-8660-511e682d0b92", "Summer meadow", "fireflies",
                "#144D29 #FFE14D #B8FF4D #FFAE33", "forward", 0.45, 1.2);
            Add(effects, reserved, "fdafd8b6-b54c-449d-bcbe-b8d66a1eaeb0", "Lantern dusk", "fireflies",
                "#1E2466 #FFB347 #FF6B57 #FFE082", "forward", 0.5, 1.0);
        }

        static void Add(List<IEffect> effects, HashSet<string> reserved, string id, string name,
            string type, string palette, string direction, double size, double speedFactor)
        {
            string json = new JavaScriptSerializer().Serialize(new {
                id, name, type, colors = palette.Split(' '), direction, size, speedFactor, usesPickedColor = false
            });
            var effect = CustomFiles.Parse(json, reserved, null, true);
            reserved.Add(effect.Id);
            effects.Add(effect);
        }
    }
}
