using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

namespace Prism
{
    static class CustomFiles
    {
        const int Limit = 64 * 1024;
        static string Folder { get { return Path.Combine(LumosData.Folder, "effects"); } }
        internal static string OverridesFolder { get { return Path.Combine(Folder, "overrides"); } }

        public static int MinColors(string type)
        {
            return type == "twinkle" || type == "fireflies" ? 1 : 2;
        }

        public static void Reload(List<IEffect> effects)
        {
            // Restore pristine Library definitions before applying overrides so a reset takes effect.
            var defaults = new Dictionary<string, CustomEffect>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in LibraryEffects.Defaults()) defaults[item.Id] = item;
            for (int i = 0; i < effects.Count; i++)
            {
                var lib = effects[i] as CustomEffect;
                CustomEffect pristine;
                if (lib != null && lib.IsLibrary && defaults.TryGetValue(lib.Id, out pristine))
                    effects[i] = pristine;
            }
            ApplyLibraryOverrides(effects);

            effects.RemoveAll(e => e is CustomEffect && !((CustomEffect)e).IsLibrary);
            var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "static", LibraryEffects.RetiredGalaxyId };
            foreach (var e in effects) ids.Add(e.Id);
            foreach (string dir in new[] { Folder, Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "effects") })
            {
                string[] files;
                try
                {
                    files = UserFiles.Run(delegate { return Directory.Exists(dir) ? Directory.GetFiles(dir, "*.json") : null; });
                }
                catch (Exception ex) { Log.Problem(dir, ex.Message); continue; }
                if (files == null) continue;
                Array.Sort(files, StringComparer.OrdinalIgnoreCase);
                foreach (string path in files)
                {
                    if (!string.Equals(Path.GetExtension(path), ".json", StringComparison.OrdinalIgnoreCase)) continue;
                    try
                    {
                        CustomEffect effect = UserFiles.Run(delegate { return Read(path, ids); });
                        ids.Add(effect.Id);
                        effects.Add(effect);
                    }
                    catch (Exception ex)
                    {
                        string message = ex.Message.Replace('\r', ' ').Replace('\n', ' ');
                        Log.Problem("Custom effect " + path, message.Substring(0, Math.Min(message.Length, 200)));
                    }
                }
            }
        }

        static double Number(object value, double min, double max)
        {
            if (!(value is int || value is long || value is decimal || value is double))
                throw new InvalidDataException("Expected a number.");
            double n = Convert.ToDouble(value, CultureInfo.InvariantCulture);
            if (!(n >= min && n <= max)) throw new InvalidDataException("Number outside allowed range.");
            return n;
        }

        public static bool ValidName(string name)
        {
            return !string.IsNullOrWhiteSpace(name) && name.Length <= 40 && !Array.Exists(name.ToCharArray(), char.IsControl);
        }

        public static CustomEffect ReadImport(string path, IEnumerable<IEffect> existing)
        {
            RequireJson(path);
            var reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "static", LibraryEffects.RetiredGalaxyId };
            foreach (var item in existing)
                if (!(item is CustomEffect) || ((CustomEffect)item).IsLibrary) reserved.Add(item.Id);
            return Read(path, reserved);
        }

        static void RequireJson(string path)
        {
            if (!string.Equals(Path.GetExtension(path), ".json", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Choose a .json file.");
        }

        static CustomEffect Read(string path, HashSet<string> ids)
        {
            string json;
            using (var file = File.OpenRead(path))
            {
                if (file.Length > Limit) throw new InvalidDataException("File exceeds 64 KB.");
                using (var reader = new StreamReader(file, new UTF8Encoding(false, true))) json = reader.ReadToEnd();
            }
            return Parse(json, ids, path, false);
        }

        internal static CustomEffect Parse(string json, HashSet<string> ids, string path, bool library)
        {
            if (Encoding.UTF8.GetByteCount(json) > Limit) throw new InvalidDataException("File exceeds 64 KB.");
            // No type resolver or reflection-based binding to classes from the file.
            var parser = new JavaScriptSerializer { MaxJsonLength = Limit, RecursionLimit = 6 };
            Dictionary<string, object> data;
            try { data = parser.DeserializeObject(json) as Dictionary<string, object>; }
            catch (ArgumentException) { throw new InvalidDataException("The file contains invalid JSON."); }
            catch (InvalidOperationException) { throw new InvalidDataException("The file contains invalid JSON."); }
            if (data == null) throw new InvalidDataException("Expected a JSON object.");
            foreach (string field in new[] { "id", "name", "type", "direction", "usesPickedColor", "colors", "size", "speedFactor" })
                if (!data.ContainsKey(field)) throw new InvalidDataException("Missing field: " + field + ".");
            string id = data["id"] as string;
            Guid guid;
            if (ids.Contains(id)) throw new InvalidDataException("Effect id already exists.");
            if (id == null || id.Length != 36 || !Guid.TryParseExact(id, "D", out guid) || guid == Guid.Empty) throw new InvalidDataException("Invalid effect GUID.");
            string name = data["name"] as string;
            string type = data["type"] as string;
            string direction = data["direction"] as string;
            if (!ValidName(name) || Array.IndexOf(CustomEffect.Types, type) < 0 ||
                (direction != "forward" && direction != "backward") || !(data["usesPickedColor"] is bool))
                throw new InvalidDataException("Invalid name, type, direction or picked color flag.");
            var stops = data["colors"] as object[];
            int minimum = MinColors(type);
            if (stops == null || stops.Length < minimum || stops.Length > 5)
                throw new InvalidDataException("Expected " + minimum + " to 5 colors.");
            var colors = ParseColors(stops);
            return new CustomEffect(guid.ToString(), name.Trim(), type, colors, direction == "backward",
                Number(data["size"], 0.1, 1), Number(data["speedFactor"], 0.25, 4), (bool)data["usesPickedColor"], path, library);
        }

        static Color[] ParseColors(object[] stops)
        {
            var colors = new Color[stops.Length];
            for (int i = 0; i < stops.Length; i++)
            {
                string hex = stops[i] as string;
                int rgb;
                if (hex == null || hex.Length != 7 || hex[0] != '#' ||
                    hex.IndexOf((char)0) >= 0 ||
                    !int.TryParse(hex.Substring(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out rgb))
                    throw new InvalidDataException("Expected #RRGGBB.");
                colors[i] = Color.FromArgb(rgb >> 16, (rgb >> 8) & 255, rgb & 255);
            }
            return colors;
        }

        static void ApplyLibraryOverrides(List<IEffect> effects)
        {
            string dir = OverridesFolder;
            var libraryIndex = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < effects.Count; i++)
            {
                var lib = effects[i] as CustomEffect;
                if (lib != null && lib.IsLibrary) libraryIndex[lib.Id] = i;
            }
            string[] files;
            try
            {
                files = UserFiles.Run(delegate { return Directory.Exists(dir) ? Directory.GetFiles(dir, "*.json") : null; });
            }
            catch (Exception ex) { Log.Problem(dir, ex.Message); return; }
            if (files == null) return;
            Array.Sort(files, StringComparer.OrdinalIgnoreCase);
            foreach (string path in files)
            {
                if (!string.Equals(Path.GetExtension(path), ".json", StringComparison.OrdinalIgnoreCase)) continue;
                try
                {
                    string id = Path.GetFileNameWithoutExtension(path);
                    int index;
                    if (!libraryIndex.TryGetValue(id, out index))
                        throw new InvalidDataException("Unknown Library effect ID.");
                    var lib = (CustomEffect)effects[index];
                    effects[index] = UserFiles.Run(delegate { return ReadOverride(path, lib); });
                }
                catch (Exception ex)
                {
                    string message = ex.Message.Replace('\r', ' ').Replace('\n', ' ');
                    Log.Problem("Library override " + path, message.Substring(0, Math.Min(message.Length, 200)));
                }
            }
        }

        static CustomEffect ReadOverride(string path, CustomEffect library)
        {
            string json;
            using (var file = File.OpenRead(path))
            {
                if (file.Length > Limit) throw new InvalidDataException("File exceeds 64 KB.");
                using (var reader = new StreamReader(file, new UTF8Encoding(false, true))) json = reader.ReadToEnd();
            }
            if (Encoding.UTF8.GetByteCount(json) > Limit) throw new InvalidDataException("File exceeds 64 KB.");
            var parser = new JavaScriptSerializer { MaxJsonLength = Limit, RecursionLimit = 6 };
            Dictionary<string, object> data;
            try { data = parser.DeserializeObject(json) as Dictionary<string, object>; }
            catch (ArgumentException) { throw new InvalidDataException("The file contains invalid JSON."); }
            catch (InvalidOperationException) { throw new InvalidDataException("The file contains invalid JSON."); }
            if (data == null) throw new InvalidDataException("Expected a JSON object.");
            if (!data.ContainsKey("colors") || !data.ContainsKey("usesPickedColor") || !(data["usesPickedColor"] is bool))
                throw new InvalidDataException("Expected colors and usesPickedColor.");
            var stops = data["colors"] as object[];
            int minimum = MinColors(library.Type);
            if (stops == null || stops.Length < minimum || stops.Length > 5)
                throw new InvalidDataException("Expected " + minimum + " to 5 colors.");
            return library.WithColors(ParseColors(stops), (bool)data["usesPickedColor"], true);
        }

        internal static string OverridePath(string id)
        {
            return Path.Combine(OverridesFolder, id + ".json");
        }

        public static void SaveLibraryOverride(CustomEffect effect)
        {
            if (effect == null || !effect.IsLibrary)
                throw new InvalidOperationException("Expected a Library effect.");
            string path = OverridePath(effect.Id);
            string json = new JavaScriptSerializer().Serialize(new {
                colors = Array.ConvertAll(effect.Stops, Hex),
                usesPickedColor = effect.UsesPickedColor
            });
            UserFiles.Run(delegate { WriteJson(json, path, File.Exists(path)); });
        }

        public static void ResetLibraryOverride(string id)
        {
            string path = OverridePath(id);
            UserFiles.Run(delegate { if (File.Exists(path)) File.Delete(path); });
        }

        public static string Hex(Color color) { return "#" + (color.ToArgb() & 0xffffff).ToString("X6"); }

        public static void Save(CustomEffect effect)
        {
            if (effect.IsLibrary)
            {
                SaveLibraryOverride(effect);
                return;
            }
            string path = effect.FilePath ?? Path.Combine(Folder, effect.Id + ".json");
            UserFiles.Run(delegate { Write(effect, path, effect.FilePath != null); });
        }

        public static void Export(CustomEffect effect, string path)
        {
            RequireJson(path);
            Write(effect, path, File.Exists(path));
        }

        static void Write(CustomEffect effect, string path, bool replace)
        {
            string json = new JavaScriptSerializer().Serialize(new {
                id = effect.Id, name = effect.Name, type = effect.Type,
                colors = Array.ConvertAll(effect.Stops, Hex),
                direction = effect.Backward ? "backward" : "forward",
                size = effect.Size, speedFactor = effect.SpeedFactor, usesPickedColor = effect.UsesPickedColor
            });
            WriteJson(json, path, replace);
        }

        static void WriteJson(string json, string path, bool replace)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllText(temp, json, new UTF8Encoding(false, true));
            if (!replace) File.Move(temp, path);
            else File.Replace(temp, path, null);
        }
    }
}
