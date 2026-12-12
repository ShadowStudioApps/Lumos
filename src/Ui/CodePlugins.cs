using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;

namespace Prism
{
    // A single startup snapshot. Scans and JSON reloads never discover or execute DLLs.
    sealed class CodePlugins
    {
        public readonly bool Enabled;
        public readonly int Found;
        public readonly int Loaded;
        public readonly Dictionary<string, IDriver> Drivers;
        public readonly List<IEffect> Effects;
        public readonly List<string> Problems = new List<string>();

        public CodePlugins(bool enabled)
        {
            Enabled = enabled;
            Drivers = DriverRegistry.Load(Problems);
            Effects = EffectRegistry.Load(Problems);
            var files = new List<string>();
            Discover("drivers", files);
            Discover("effects", files);
            Found = files.Count;
            if (!enabled)
            {
                if (Found > 0) Log.Info("Code plugins disabled. Skipped: " + string.Join(", ", files));
                return;
            }

            foreach (string file in files)
            {
                string hash = "unavailable";
                try
                {
                    string path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, file);
                    if (IsLink(Path.GetDirectoryName(path)) || IsLink(path))
                        throw new IOException("Linked plugin paths are not allowed.");
                    // Keep writers and replacements out between hashing and loading.
                    using (var stream = File.OpenRead(path))
                    {
                        using (var sha = SHA256.Create())
                            hash = BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "");
                        var assembly = Assembly.LoadFrom(path);
                        if (!string.Equals(assembly.Location, path, StringComparison.OrdinalIgnoreCase))
                            throw new InvalidOperationException("Assembly identity already loaded from another path.");
                        Register(assembly, Path.GetDirectoryName(file) == "drivers");
                    }
                    Loaded++;
                    Log.Info("Loaded plugin " + file + " SHA-256=" + hash);
                }
                catch (Exception ex)
                {
                    var cause = ex.GetBaseException();
                    string error = cause.Message.Replace('\r', ' ').Replace('\n', ' ');
                    Problems.Add(file + ": " + error);
                    Log.Problem("Skipped plugin " + file, "SHA-256=" + hash + " " + error);
                }
            }
        }

        static bool IsLink(string path)
        {
            return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
        }

        static void Discover(string folder, List<string> files)
        {
            string path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, folder);
            try
            {
                if (!Directory.Exists(path)) return;
                if (IsLink(path)) throw new IOException("Linked plugin folders are not allowed.");
                var entries = Directory.GetFiles(path, "*.dll", SearchOption.TopDirectoryOnly);
                Array.Sort(entries, StringComparer.OrdinalIgnoreCase);
                foreach (string entry in entries)
                    if (string.Equals(Path.GetExtension(entry), ".dll", StringComparison.OrdinalIgnoreCase))
                        files.Add(Path.Combine(folder, Path.GetFileName(entry)));
            }
            catch (Exception ex) { Log.Problem("Plugin folder " + folder, ex.Message); }
        }

        // Stage all registrations so a constructor failure cannot leave half a DLL active.
        void Register(Assembly assembly, bool driver)
        {
            var drivers = new Dictionary<string, IDriver>(StringComparer.OrdinalIgnoreCase);
            var effects = new List<IEffect>();
            var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "static" };
            if (!driver) foreach (var effect in Effects) ids.Add(effect.Id);
            Type contract = driver ? typeof(IDriver) : typeof(IEffect);
            foreach (Type type in assembly.GetExportedTypes())
            {
                if (type.IsAbstract || !contract.IsAssignableFrom(type)) continue;
                object instance = Activator.CreateInstance(type);
                if (driver)
                {
                    var item = (IDriver)instance;
                    string id = item.Id;
                    if (string.IsNullOrWhiteSpace(id) || Drivers.ContainsKey(id) || drivers.ContainsKey(id)) continue;
                    drivers.Add(id, item);
                }
                else
                {
                    var item = (IEffect)instance;
                    string id = item.Id;
                    if (string.IsNullOrWhiteSpace(id) || !ids.Add(id)) continue;
                    if (string.IsNullOrWhiteSpace(item.Name)) throw new InvalidDataException("Missing effect name.");
                    effects.Add(item);
                }
            }
            if (drivers.Count + effects.Count == 0)
                throw new InvalidDataException("No new " + contract.Name + " implementations found.");
            foreach (var pair in drivers) Drivers.Add(pair.Key, pair.Value);
            Effects.AddRange(effects);
        }
    }
}
