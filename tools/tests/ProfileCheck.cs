using System;
using System.IO;
using System.Security.Cryptography;

namespace Prism
{
    // Checks that a test build never touches the real user data and that migration from the
    // old Prism folder can never switch code plugins on. Run through "build.cmd test".
    // Modes: fresh, legacy, legacy-enabled.
    static class ProfileCheck
    {
        static int failures;

        static void Check(bool ok, string what)
        {
            Console.WriteLine((ok ? "PASS  " : "FAIL  ") + what);
            if (!ok) failures++;
        }

        static string Fingerprint(string path)
        {
            if (!File.Exists(path)) return "missing";
            using (var sha = SHA256.Create())
            using (var stream = File.OpenRead(path))
                return BitConverter.ToString(sha.ComputeHash(stream));
        }

        static int Main(string[] args)
        {
            string mode = args.Length > 0 ? args[0] : "fresh";
            string real = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            string realSettings = Path.Combine(real, "Lumos", "settings.ini");
            string realPrism = Path.Combine(real, "Prism", "settings.ini");
            string before1 = Fingerprint(realSettings), before2 = Fingerprint(realPrism);

            Console.WriteLine("mode: " + mode);
            Console.WriteLine("data root: " + LumosData.AppData);
            Check(LumosData.IsTest, "test build uses an isolated profile");
            Check(!string.Equals(LumosData.AppData, real, StringComparison.OrdinalIgnoreCase), "data root is not the real %APPDATA%");
            Check(LumosData.AppData.StartsWith(AppDomain.CurrentDomain.BaseDirectory, StringComparison.OrdinalIgnoreCase),
                "data root is under the test build folder");

            string root = LumosData.AppData;
            string legacy = Path.Combine(root, "Prism");
            string lumos = Path.Combine(root, "Lumos");
            try
            {
                if (mode == "fresh")
                {
                    Check(!Directory.Exists(lumos), "no Lumos folder before the first run");
                    Check(!LumosData.MigrateFromPrism(), "nothing to migrate on a fresh profile");
                    Check(!Settings.Load().AllowCodePlugins, "plugins default to off");
                }
                else
                {
                    Directory.CreateDirectory(Path.Combine(legacy, "logs"));
                    string plugins = mode == "legacy-enabled" ? "plugins=1" + Environment.NewLine : "";
                    File.WriteAllText(Path.Combine(legacy, "settings.ini"),
                        "effect=Static" + Environment.NewLine + "color=FF8080" + Environment.NewLine + plugins + "brightness=40" + Environment.NewLine);
                    File.WriteAllText(Path.Combine(legacy, "devices.user.json"), "[]");
                    File.WriteAllText(Path.Combine(legacy, "logs", "prism.log"), "old log");

                    Check(LumosData.MigrateFromPrism(), "legacy folder is migrated");
                    string ini = File.ReadAllText(Path.Combine(lumos, "settings.ini"));
                    Check(ini.Contains("color=FF8080") && ini.Contains("brightness=40"), "color and brightness are kept");
                    Check(ini.Contains("plugins=0") && !ini.Contains("plugins=1"), "migrated settings keep plugins off");
                    Check(File.Exists(Path.Combine(lumos, "devices.user.json")), "device overrides are copied");
                    Check(File.Exists(Path.Combine(lumos, "logs", "prism.log")), "logs are copied");
                    Check(File.Exists(Path.Combine(legacy, "settings.ini")), "the old Prism folder is left intact");
                    Check(!Settings.Load().AllowCodePlugins, "Settings.Load reports plugins off");
                    Check(!LumosData.MigrateFromPrism(), "a second run does not migrate again");
                }
            }
            catch (Exception ex)
            {
                Check(false, "unexpected error: " + ex.Message);
            }

            Check(Fingerprint(realSettings) == before1, "real Lumos settings.ini is unchanged");
            Check(Fingerprint(realPrism) == before2, "real Prism settings.ini is unchanged");

            try { Directory.Delete(root, true); } catch { }
            Console.WriteLine(failures == 0 ? "ALL PASSED" : failures + " FAILED");
            return failures == 0 ? 0 : 1;
        }
    }
}
