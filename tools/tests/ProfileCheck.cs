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

        static void CheckUpdatesAndReports()
        {
            Check(WebLinks.Validate("https://pawnio.eu/").Host == "pawnio.eu" &&
                WebLinks.Validate(WebLinks.Repo + "/issues/new").Query == "", "HTTPS links and clean issue URL");
            foreach (var url in new[] { "http://example.org/", "file:///C:/test", "javascript:alert(1)", "relative" })
            {
                bool rejected = false;
                try { WebLinks.Validate(url); }
                catch (ArgumentException) { rejected = true; }
                Check(rejected, "unsafe link rejected: " + url);
            }

            string[] ordered = { "0.1.9", "v0.1.10", "0.2.0-alpha", "0.2.0-alpha.1", "0.2.0-alpha.beta",
                "0.2.0-beta", "0.2.0-beta.2", "0.2.0-beta.11", "0.2.0-rc.1", "0.2.0", "1.0.0" };
            for (int i = 1; i < ordered.Length; i++)
                Check(Updates.Compare(ordered[i - 1], ordered[i]) < 0 && Updates.Compare(ordered[i], ordered[i - 1]) > 0,
                    ordered[i - 1] + " precedes " + ordered[i]);
            Check(Updates.Compare("v1.2.3+one", "1.2.3+two") == 0, "build metadata ignored");
            Check(Updates.Latest(@"[{""tag_name"":""v99.0.0-beta"",""draft"":false,""prerelease"":true},
                {""tag_name"":""v100.0.0"",""draft"":true},{""tag_name"":""v99.01.0"",""draft"":false},
                {""tag_name"":""v98.0.0"",""draft"":false}]") == "v99.0.0-beta", "published beta wins, drafts and invalid tags ignored");
            Check(Updates.Latest("[{\"draft\":false,\"tag_name\":\"v" + AppVersion.Display + "\"}]") == null,
                "same version gives no notification");

            long now = DateTime.UtcNow.Ticks;
            var settings = Settings.Load();
            Check(!Updates.Due(settings, now), "automatic checks off by default");
            settings.AutoUpdates = true;
            Check(Updates.Due(settings, now), "first opt-in check due");
            settings.LastUpdateCheckUtcTicks = now;
            settings.Save();
            settings = Settings.Load();
            Check(!Updates.Due(settings, now + TimeSpan.TicksPerDay - 1) && Updates.Due(settings, now + TimeSpan.TicksPerDay),
                "24-hour interval survives restart");

            string sample = "work-PC\\A.B at C:\\Users\\Another Person\\private.txt\r\n" +
                "c:/users/Elsewhere/Documents/log.txt\r\nD:\\\\Users\\\\Someone\\\\log\r\nGPU 123";
            string safe = ProblemReport.Sanitize(sample, "a.b", "WORK-PC");
            Check(safe == "[redacted]\\[redacted] at [profile path]\r\n[profile path]\r\n[profile path]\r\nGPU 123",
                "case, regex characters, machine, other profiles, spaces and slash variants");
            Directory.CreateDirectory(Log.Folder);
            using (var writer = new StreamWriter(Path.Combine(Log.Folder, "prism.1.log")))
                for (int i = 0; i < 200; i++) writer.WriteLine("line-" + i);
            File.WriteAllText(Path.Combine(Log.Folder, "prism.log"), "line-200\nline-201\n");
            string report = ProblemReport.Create("Device C:\\Users\\Other Name\\test");
            Check(report.Contains("Windows build") && !report.Contains("Other Name") &&
                report.Contains("[Recent log]\r\nline-2\r\n") && report.EndsWith("line-201\r\n"),
                "sanitized device report with last 200 lines across log rotation");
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
                    Check(Settings.Load().OffOnPowerDown, "shutdown setting defaults on for a fresh profile");
                    if (LumosData.IsTest && !string.Equals(LumosData.AppData, real, StringComparison.OrdinalIgnoreCase))
                    {
                        CheckUpdatesAndReports();
                        CustomEffectCheck.Run(Check);
                        PowerOffCheck.Run(Check);
                    }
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
                    Check(Settings.Load().OffOnPowerDown, "shutdown setting defaults on with legacy settings");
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
