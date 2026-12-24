using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;

namespace Prism
{
    // Checks that a test build never touches the real user data and that legacy code-plugin
    // settings are ignored. Run through "build.cmd test".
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

        static void CheckSecureInstall()
        {
            string fakeRoot = @"C:\TestRoot\Program Files\Lumos\Lumos.exe";
            // Path decision (injectable root)
            Check(SecureInstall.IsInstalledPath(fakeRoot, fakeRoot)
                && SecureInstall.IsInstalledPath(@"  ""c:\testroot\program files\lumos\lumos.exe""  ", fakeRoot)
                && SecureInstall.IsInstalledPath(@"C:\TestRoot\Program Files\Lumos\sub\..\Lumos.exe", fakeRoot)
                && !SecureInstall.IsInstalledPath(@"C:\Users\Alice\Downloads\Lumos.exe", fakeRoot)
                && !SecureInstall.IsInstalledPath(@"Lumos.exe", fakeRoot)
                && !SecureInstall.IsInstalledPath("", fakeRoot),
                "SecureInstall accepts only exact normalized installed path");
            Check(SecureInstall.SchtasksPath().IndexOf(@"\System32\schtasks.exe", StringComparison.OrdinalIgnoreCase) >= 0,
                "SecureInstall calls schtasks.exe by absolute System32 path");

            // Task XML parsing
            string validXml =
                "<?xml version=\"1.0\" encoding=\"UTF-16\"?>" +
                "<Task xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">" +
                "<Actions><Exec><Command>\"" + fakeRoot + "\"</Command><Arguments>--hidden</Arguments></Exec></Actions></Task>";
            string badPathXml =
                "<Task xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">" +
                "<Actions><Exec><Command>C:\\Users\\Alice\\Lumos.exe</Command></Exec></Actions></Task>";
            string multiExecXml =
                "<Task xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">" +
                "<Actions><Exec><Command>" + fakeRoot + "</Command></Exec><Exec><Command>" + fakeRoot + "</Command></Exec></Actions></Task>";
            string dtdXml = "<!DOCTYPE Task [<!ENTITY xxe \"bad\">]><Task><Actions><Exec><Command>" + fakeRoot + "</Command></Exec></Actions></Task>";
            Check(SecureInstall.ParseTaskActionCommand(validXml) == "\"" + fakeRoot + "\""
                && SecureInstall.IsTaskActionValid(validXml, fakeRoot),
                "Task XML parser accepts single valid Exec command");
            Check(!SecureInstall.IsTaskActionValid(badPathXml, fakeRoot)
                && !SecureInstall.IsTaskActionValid(multiExecXml, fakeRoot)
                && !SecureInstall.IsTaskActionValid(dtdXml, fakeRoot)
                && !SecureInstall.IsTaskActionValid("", fakeRoot),
                "Task XML parser rejects wrong path, multiple Exec actions, DTD, and empty XML");

            // Version/hash decision (never downgrade)
            string hA = new string('a', 64);
            string hB = new string('b', 64);
            string other = @"C:\Users\Alice\Lumos.exe";
            Check(SecureInstall.DecideInstalledAction(fakeRoot, fakeRoot, "0.1.6-beta", hA, true, "0.1.6-beta", hA) == InstalledAction.None,
                "DecideInstalledAction returns None when already running from installed path");
            Check(SecureInstall.DecideInstalledAction(other, fakeRoot, "0.1.6-beta", hA, false, null, null) == InstalledAction.RefreshAndHandoff,
                "DecideInstalledAction refreshes when installed copy is missing");
            Check(SecureInstall.DecideInstalledAction(other, fakeRoot, "0.1.7-beta", hA, true, "0.1.6-beta", hB) == InstalledAction.RefreshAndHandoff,
                "DecideInstalledAction refreshes when running copy is newer");
            Check(SecureInstall.DecideInstalledAction(other, fakeRoot, "0.1.6-beta", hA, true, "0.1.6-beta", hB) == InstalledAction.RefreshAndHandoff,
                "DecideInstalledAction refreshes when same version has different hash");
            Check(SecureInstall.DecideInstalledAction(other, fakeRoot, "0.1.6-beta", hA, true, "0.1.6-beta", hA) == InstalledAction.HandoffOnly,
                "DecideInstalledAction hands off when same version has identical hash");
            Check(SecureInstall.DecideInstalledAction(other, fakeRoot, "0.1.5-beta", hA, true, "0.1.6-beta", hB) == InstalledAction.HandoffOnly,
                "DecideInstalledAction never downgrades when installed copy is newer");

            // Pure ACL evaluation
            var sysSid = new System.Security.Principal.SecurityIdentifier(System.Security.Principal.WellKnownSidType.LocalSystemSid, null);
            var admSid = new System.Security.Principal.SecurityIdentifier(System.Security.Principal.WellKnownSidType.BuiltinAdministratorsSid, null);
            var usrSid = new System.Security.Principal.SecurityIdentifier(System.Security.Principal.WellKnownSidType.BuiltinUsersSid, null);
            var evSid = new System.Security.Principal.SecurityIdentifier(System.Security.Principal.WellKnownSidType.WorldSid, null);
            var goodRules = new[]
            {
                new AclRuleSummary(sysSid, System.Security.AccessControl.FileSystemRights.FullControl, System.Security.AccessControl.AccessControlType.Allow),
                new AclRuleSummary(admSid, System.Security.AccessControl.FileSystemRights.FullControl, System.Security.AccessControl.AccessControlType.Allow),
                new AclRuleSummary(usrSid, System.Security.AccessControl.FileSystemRights.ReadAndExecute | System.Security.AccessControl.FileSystemRights.Synchronize, System.Security.AccessControl.AccessControlType.Allow),
            };
            string aclProblem;
            Check(SecureInstall.EvaluateSecurity(admSid, true, goodRules, out aclProblem),
                "EvaluateSecurity accepts owner Admins, protected DACL, SYSTEM/Admins Full, Users RX");
            Check(!SecureInstall.EvaluateSecurity(usrSid, true, goodRules, out aclProblem),
                "EvaluateSecurity rejects non-Administrators owner");
            Check(!SecureInstall.EvaluateSecurity(admSid, false, goodRules, out aclProblem),
                "EvaluateSecurity rejects unprotected (inherited) DACL");
            Check(!SecureInstall.EvaluateSecurity(admSid, true, new[]
                {
                    goodRules[0], goodRules[1],
                    new AclRuleSummary(usrSid, System.Security.AccessControl.FileSystemRights.Modify, System.Security.AccessControl.AccessControlType.Allow),
                }, out aclProblem),
                "EvaluateSecurity rejects Users with Modify/Write rights");
            Check(!SecureInstall.EvaluateSecurity(admSid, true, new[]
                {
                    goodRules[0], goodRules[1], goodRules[2],
                    new AclRuleSummary(evSid, System.Security.AccessControl.FileSystemRights.ReadAndExecute, System.Security.AccessControl.AccessControlType.Allow),
                }, out aclProblem),
                "EvaluateSecurity rejects extra Allow rule for Everyone");
            Check(!SecureInstall.EvaluateSecurity(admSid, true, new[]
                {
                    goodRules[0], goodRules[2],
                }, out aclProblem),
                "EvaluateSecurity rejects missing Administrators FullControl");
            Check(!SecureInstall.EvaluateSecurity(admSid, true, new[]
                {
                    goodRules[0], goodRules[1], goodRules[2],
                    new AclRuleSummary(usrSid, System.Security.AccessControl.FileSystemRights.ReadAndExecute, System.Security.AccessControl.AccessControlType.Deny),
                }, out aclProblem),
                "EvaluateSecurity rejects Deny rule targeting required account");

            Check(!SecureInstall.ShouldAllowHandoff(false, InstalledAction.HandoffOnly)
                && !SecureInstall.ShouldAllowHandoff(false, InstalledAction.RefreshAndHandoff)
                && SecureInstall.ShouldAllowHandoff(true, InstalledAction.HandoffOnly)
                && SecureInstall.ShouldAllowHandoff(true, InstalledAction.RefreshAndHandoff)
                && !SecureInstall.ShouldAllowHandoff(true, InstalledAction.None),
                "ShouldAllowHandoff blocks hand-off when target security verification fails");

            // Truthful DeleteTask failure reporting (items 4 & 5)
            string msgRemoved = SecureInstall.BuildMigrationFailureMessage(true, 0, true, 0, "boom");
            string msgFailed = SecureInstall.BuildMigrationFailureMessage(true, 1, true, 5, "boom");
            Check(msgRemoved.Contains("Removed the unsafe Lumos autostart task")
                && msgRemoved.Contains("Removed the unsafe legacy Prism autostart task.")
                && msgFailed.Contains("Could not remove the unsafe Lumos autostart task (exit code 1)")
                && msgFailed.Contains("Could not remove the unsafe legacy Prism autostart task (exit code 5).")
                && !msgFailed.Contains("Removed the unsafe"),
                "BuildMigrationFailureMessage reports actual DeleteTask results for Lumos and legacy Prism tasks");

            // Test build refuses mutating real Program Files / scheduled tasks
            bool blockedInstall = false, blockedTask = false;
            try { SecureInstall.InstallAndRegister(typeof(ProfileCheck).Assembly.Location); } catch (InvalidOperationException) { blockedInstall = true; }
            try { SecureInstall.RegisterTask(SecureInstall.InstalledExePath); } catch (InvalidOperationException) { blockedTask = true; }
            Check(blockedInstall && blockedTask, "test build refuses real Program Files install and task registration");

            // Settings.Save must refuse to overwrite existing settings when ReadFailed is set.
            var badSettings = new Settings { ReadFailed = true, LoadError = "access denied" };
            bool refusedSave = false;
            try { badSettings.Save(); } catch (IOException) { refusedSave = true; }
            Check(refusedSave, "Settings.Save refuses to overwrite settings that failed to load");

            // DeviceDatabase loads built-in devices.json from memory without writing it to AppData.
            var dbProblems = new List<string>();
            var dbEntries = DeviceDatabase.Load(dbProblems);
            Check(dbEntries.Count > 0 && !File.Exists(Path.Combine(LumosData.Folder, "devices.json")),
                "DeviceDatabase loads built-in devices.json from memory without writing to AppData");

            // Migration junction tests: Prism as a junction copies nothing; Prism\logs junction never copies marker file.
            string jRoot = Path.Combine(Path.GetTempPath(), "lumos-mig-junc-" + Guid.NewGuid().ToString("N"));
            string cmdExePath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "cmd.exe");
            string appDataA = Path.Combine(jRoot, "adA");
            string realPrismA = Path.Combine(jRoot, "realPrismA");
            string prismJuncA = Path.Combine(appDataA, "Prism");
            string appDataB = Path.Combine(jRoot, "adB");
            string realLogsB = Path.Combine(jRoot, "realLogsB");
            string prismDirB = Path.Combine(appDataB, "Prism");
            string logsJuncB = Path.Combine(prismDirB, "logs");
            try
            {
                Directory.CreateDirectory(appDataA);
                Directory.CreateDirectory(realPrismA);
                File.WriteAllText(Path.Combine(realPrismA, "settings.ini"), "color=AABBCC\r\n");
                File.WriteAllText(Path.Combine(realPrismA, "devices.user.json"), "[]");
                using (var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(cmdExePath,
                    "/c mklink /J \"" + prismJuncA + "\" \"" + realPrismA + "\"")
                    { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true }))
                { p.StandardOutput.ReadToEnd(); p.StandardError.ReadToEnd(); p.WaitForExit(10000); }

                bool migratedA = LumosData.MigrateFromPrism(appDataA);
                Check(!migratedA && !Directory.Exists(Path.Combine(appDataA, "Lumos")),
                    "MigrateFromPrism skips Prism junction without throwing and copies nothing");

                Directory.CreateDirectory(prismDirB);
                Directory.CreateDirectory(realLogsB);
                File.WriteAllText(Path.Combine(prismDirB, "settings.ini"), "color=123456\r\n");
                File.WriteAllText(Path.Combine(realLogsB, "marker.log"), "secret-marker");
                using (var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(cmdExePath,
                    "/c mklink /J \"" + logsJuncB + "\" \"" + realLogsB + "\"")
                    { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true }))
                { p.StandardOutput.ReadToEnd(); p.StandardError.ReadToEnd(); p.WaitForExit(10000); }

                bool migratedB = LumosData.MigrateFromPrism(appDataB);
                string lumosB = Path.Combine(appDataB, "Lumos");
                bool markerCopied = Directory.Exists(lumosB)
                    && Directory.GetFiles(lumosB, "marker.log", SearchOption.AllDirectories).Length > 0;
                Check(migratedB && File.Exists(Path.Combine(lumosB, "settings.ini")) && !markerCopied,
                    "MigrateFromPrism migrates settings and never copies marker behind Prism\\logs junction");
            }
            finally
            {
                try { if (Directory.Exists(prismJuncA)) Directory.Delete(prismJuncA, false); } catch { }
                try { if (Directory.Exists(logsJuncB)) Directory.Delete(logsJuncB, false); } catch { }
                try { Directory.Delete(jRoot, true); } catch { }
            }

            // Isolated temp-folder copy test: only Lumos.exe + license/readme copied, plugins skipped,
            // devices.json & PawnIO module NOT copied, custom effect *.json preserved into user effects folder.
            string tempRoot = Path.Combine(Path.GetTempPath(), "lumos-inst-test-" + Guid.NewGuid().ToString("N"));
            try
            {
                string srcDir = Path.Combine(tempRoot, "portable");
                string dstDir = Path.Combine(tempRoot, "installed");
                string userEffects = Path.Combine(tempRoot, "userdata", "effects");
                Directory.CreateDirectory(Path.Combine(srcDir, "drivers"));
                Directory.CreateDirectory(Path.Combine(srcDir, "effects"));
                Directory.CreateDirectory(Path.Combine(srcDir, "modules"));
                string srcExe = Path.Combine(srcDir, "Lumos.exe");
                File.WriteAllText(srcExe, "dummy-lumos-binary");
                File.WriteAllText(Path.Combine(srcDir, "LICENSE"), "MIT");
                File.WriteAllText(Path.Combine(srcDir, "README.md"), "readme");
                File.WriteAllText(Path.Combine(srcDir, "devices.json"), "[]");
                File.WriteAllText(Path.Combine(srcDir, "SmbusPIIX4.bin"), "module");
                File.WriteAllText(Path.Combine(srcDir, "drivers", "bad.dll"), "dll");
                File.WriteAllText(Path.Combine(srcDir, "effects", "badfx.dll"), "dll");
                string customId = "11111111-2222-3333-4444-555555555555";
                string customJson = "{\"id\":\"" + customId + "\",\"name\":\"Portable Glow\",\"type\":\"pulse\",\"colors\":[\"#FF0000\",\"#0000FF\"],\"direction\":\"forward\",\"size\":0.5,\"speedFactor\":1.0,\"usesPickedColor\":false}";
                File.WriteAllText(Path.Combine(srcDir, "effects", "portable.json"), customJson);
                File.WriteAllText(Path.Combine(srcDir, "effects", "broken.json"), "{not valid");

                string dstExe = Path.Combine(dstDir, "Lumos.exe");
                var res = SecureInstall.InstallWithDetails(srcExe, dstExe, userEffects, false);
                Check(res.CopiedExe && File.Exists(srcExe) && File.Exists(dstExe)
                    && Sha256File(srcExe) == Sha256File(dstExe)
                    && File.Exists(Path.Combine(dstDir, "LICENSE"))
                    && File.Exists(Path.Combine(dstDir, "README.md")),
                    "InstallWithDetails copies (never moves) Lumos.exe and license/readme with matching SHA-256");
                Check(!Directory.Exists(Path.Combine(dstDir, "drivers"))
                    && !Directory.Exists(Path.Combine(dstDir, "effects"))
                    && !Directory.Exists(Path.Combine(dstDir, "modules"))
                    && !File.Exists(Path.Combine(dstDir, "devices.json"))
                    && !File.Exists(Path.Combine(dstDir, "SmbusPIIX4.bin")),
                    "InstallWithDetails never copies drivers, effects DLLs, devices.json, or PawnIO modules");
                Check(res.MigratedEffects == 1 && File.Exists(Path.Combine(userEffects, customId + ".json")),
                    "InstallWithDetails preserves valid custom effect JSON as data only in user effects folder");

                // Item 1: InstallWithPolicy must never downgrade a newer installed copy and must still request hand-off.
                string olderExe = Path.Combine(tempRoot, "older-portable", "Lumos.exe");
                Directory.CreateDirectory(Path.GetDirectoryName(olderExe));
                File.WriteAllText(olderExe, "older-binary");
                string newerInstalledHash = Sha256File(dstExe);
                var policyRes = SecureInstall.InstallWithPolicy(olderExe, dstExe, userEffects, false, "0.1.5-beta", "0.2.0-beta");
                Check(!policyRes.CopiedExe && policyRes.ShouldHandoff && Sha256File(dstExe) == newerInstalledHash,
                    "InstallWithPolicy does not overwrite newer installed exe and still signals hand-off");

                // Item 5: EnsureProtectedInstall fails cleanly on missing target/folder.
                string missingProblem;
                Check(!SecureInstall.EnsureProtectedInstall(Path.Combine(tempRoot, "nope", "Lumos.exe"), out missingProblem)
                    && !string.IsNullOrEmpty(missingProblem),
                    "EnsureProtectedInstall reports missing protected install folder cleanly");
            }
            finally
            {
                try { Directory.Delete(tempRoot, true); } catch { }
            }
        }

        static void CheckCodePluginsRemoved()
        {
            Directory.CreateDirectory(LumosData.Folder);
            string iniPath = Path.Combine(LumosData.Folder, "settings.ini");
            File.WriteAllText(iniPath, "plugins=1\r\ncolor=112233\r\n");
            var settings = Settings.Load();
            Check((settings.Color.ToArgb() & 0xFFFFFF) == 0x112233, "settings file with plugins=1 loads cleanly without errors");
            settings.Save();
            Check(File.ReadAllText(iniPath).IndexOf("plugins=", StringComparison.OrdinalIgnoreCase) < 0,
                "saved settings no longer write plugins=");

            string tempRoot = Path.Combine(Path.GetTempPath(), "lumos-noplug-" + Guid.NewGuid().ToString("N"));
            try
            {
                string driversDir = Path.Combine(tempRoot, "drivers");
                string effectsDir = Path.Combine(tempRoot, "effects");
                Directory.CreateDirectory(driversDir);
                Directory.CreateDirectory(effectsDir);
                string driverDll = Path.Combine(driversDir, "FakePlugin.dll");
                string effectDll = Path.Combine(effectsDir, "FakeEffect.dll");
                File.WriteAllText(driverDll, "not-loaded");
                File.WriteAllText(effectDll, "not-loaded");

                // Also test loading with a real built-in registry instance against tempRoot.
                string beforeLog = Log.RecentLines(500);
                var registry = new CodePlugins(tempRoot);
                string afterLog = Log.RecentLines(500);
                string added = afterLog.StartsWith(beforeLog, StringComparison.Ordinal)
                    ? afterLog.Substring(beforeLog.Length) : afterLog;
                int hits = 0;
                int idx = 0;
                while ((idx = added.IndexOf(CodePlugins.UnsupportedMessage, idx, StringComparison.Ordinal)) >= 0)
                {
                    hits++;
                    idx += CodePlugins.UnsupportedMessage.Length;
                }
                Check(registry.Drivers.Count >= 5 && registry.Effects.Count > 0,
                    "built-in drivers and effects registries keep working");
                Check(File.Exists(driverDll) && File.Exists(effectDll),
                    "external DLLs in drivers\\ and effects\\ are left untouched on disk");
                Check(hits == 1,
                    "external DLLs log exactly one unsupported-plugins message and load nothing");
            }
            finally
            {
                try { Directory.Delete(tempRoot, true); } catch { }
            }
        }

        static string RunProbeExe(string exePath, string workingDir)
        {
            var psi = new System.Diagnostics.ProcessStartInfo(exePath)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                WorkingDirectory = workingDir,
            };
            using (var p = System.Diagnostics.Process.Start(psi))
            {
                string so = p.StandardOutput.ReadToEnd();
                string se = p.StandardError.ReadToEnd();
                p.WaitForExit(15000);
                return p.ExitCode == 0 ? so.Trim() : ("EXIT=" + p.ExitCode + " " + so.Trim() + " " + se.Trim());
            }
        }

        static void CheckNativeDllSecurity()
        {
            string sys32 = Environment.GetFolderPath(Environment.SpecialFolder.System);
            string pf = @"C:\TestPF";
            string norm, reason;

            // PawnIO InstallLocation path validation cases
            Check(!PawnSmbus.TryValidateInstallDir("PawnIO", pf, out norm, out reason), "PawnIO rejects relative path");
            Check(!PawnSmbus.TryValidateInstallDir(@".\PawnIO", pf, out norm, out reason), "PawnIO rejects dot-relative path");
            Check(!PawnSmbus.TryValidateInstallDir(@"\\server\share\PawnIO", pf, out norm, out reason), "PawnIO rejects UNC path");
            Check(!PawnSmbus.TryValidateInstallDir("//server/share/PawnIO", pf, out norm, out reason), "PawnIO rejects slash UNC path");
            Check(!PawnSmbus.TryValidateInstallDir(@"C:\Users\Alice\PawnIO", pf, out norm, out reason), "PawnIO rejects path outside Program Files");
            Check(!PawnSmbus.TryValidateInstallDir(@"C:\TestPF2\PawnIO", pf, out norm, out reason), "PawnIO rejects sibling prefix outside Program Files");
            Check(!PawnSmbus.TryValidateInstallDir(@"C:\TestPF\..\Other\PawnIO", pf, out norm, out reason), "PawnIO rejects traversal outside Program Files");
            Check(!PawnSmbus.TryValidateInstallDir(@"C:\TestPF", pf, out norm, out reason), "PawnIO rejects Program Files root itself");
            Check(PawnSmbus.TryValidateInstallDir("  \"C:\\TestPF\\PawnIO\\\"  ", pf, out norm, out reason)
                && string.Equals(norm, @"C:\TestPF\PawnIO", StringComparison.OrdinalIgnoreCase),
                "PawnIO accepts and canonicalizes quoted path inside Program Files");

            // Reparse point (junction) and valid temp-root PawnIO folder checks
            string tempRoot = Path.Combine(Path.GetTempPath(), "lumos-dllsec-" + Guid.NewGuid().ToString("N"));
            string fakePf = Path.Combine(tempRoot, "PF");
            string realTarget = Path.Combine(tempRoot, "real-pawn");
            string validDir = Path.Combine(fakePf, "PawnIO");
            string junctionDir = Path.Combine(fakePf, "PawnLink");
            string csc = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), @"Microsoft.NET\Framework64\v4.0.30319\csc.exe");
            try
            {
                Directory.CreateDirectory(validDir);
                Directory.CreateDirectory(realTarget);
                string dllInValid = Path.Combine(validDir, "PawnIOLib.dll");
                string dllInReal = Path.Combine(realTarget, "PawnIOLib.dll");
                File.WriteAllText(dllInValid, "dummy");
                File.WriteAllText(dllInReal, "dummy");

                string resolved, resReason;
                Check(PawnSmbus.TryResolveDllPath(validDir, fakePf, out resolved, out resReason)
                    && string.Equals(resolved, dllInValid, StringComparison.OrdinalIgnoreCase),
                    "PawnIO accepts valid folder with PawnIOLib.dll inside Program Files");

                // Create a real NTFS junction via cmd mklink /J to verify reparse-point rejection
                string cmdExe = Path.Combine(sys32, "cmd.exe");
                var mk = new System.Diagnostics.ProcessStartInfo(cmdExe, "/c mklink /J \"" + junctionDir + "\" \"" + realTarget + "\"")
                {
                    UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
                };
                using (var mp = System.Diagnostics.Process.Start(mk))
                {
                    mp.StandardOutput.ReadToEnd();
                    mp.StandardError.ReadToEnd();
                    mp.WaitForExit(10000);
                }
                Check(Directory.Exists(junctionDir) && !PawnSmbus.TryResolveDllPath(junctionDir, fakePf, out resolved, out resReason),
                    "PawnIO rejects reparse point (junction) inside Program Files");

                // Decoy hid.dll test with control build (without DefaultDllImportSearchPaths)
                string sysHid = Path.Combine(sys32, "hid.dll");
                string decoyDir = Path.Combine(tempRoot, "decoy");
                Directory.CreateDirectory(decoyDir);
                string decoyHid = Path.Combine(decoyDir, "hid.dll");
                File.Copy(sysHid, decoyHid);

                string probeCs = Path.Combine(tempRoot, "HidProbe.cs");
                File.WriteAllText(probeCs,
                    "using System; using System.Runtime.InteropServices; using System.Text;\r\n" +
                    "class HidProbe {\r\n" +
                    "  [DllImport(\"hid.dll\")] static extern void HidD_GetHidGuid(out Guid g);\r\n" +
                    "  [DllImport(\"kernel32.dll\", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandle(string name);\r\n" +
                    "  [DllImport(\"kernel32.dll\", CharSet = CharSet.Unicode)] static extern uint GetModuleFileName(IntPtr h, StringBuilder b, int n);\r\n" +
                    "  static void Main() {\r\n" +
                    "    Guid g; HidD_GetHidGuid(out g);\r\n" +
                    "    var sb = new StringBuilder(1024);\r\n" +
                    "    uint len = GetModuleFileName(GetModuleHandle(\"hid.dll\"), sb, sb.Capacity);\r\n" +
                    "    Console.WriteLine(len > 0 ? sb.ToString() : \"UNKNOWN\");\r\n" +
                    "  }\r\n" +
                    "}");

                string attrFile = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, @"..\..\src\Core\NativeSearchPath.cs");
                if (!File.Exists(attrFile)) attrFile = Path.GetFullPath(@"src\Core\NativeSearchPath.cs");
                string protectedExe = Path.Combine(decoyDir, "probe_protected.exe");
                string controlExe = Path.Combine(decoyDir, "probe_control.exe");

                foreach (var pair in new[] { new[] { protectedExe, "\"" + attrFile + "\"" }, new[] { controlExe, "" } })
                {
                    string extra = pair[1].Length > 0 ? " " + pair[1] : "";
                    var cpsi = new System.Diagnostics.ProcessStartInfo(csc, "/nologo /platform:x64 /target:exe /out:\"" + pair[0] + "\" \"" + probeCs + "\"" + extra)
                    {
                        UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
                    };
                    using (var cp = System.Diagnostics.Process.Start(cpsi))
                    {
                        string co = cp.StandardOutput.ReadToEnd();
                        string ce = cp.StandardError.ReadToEnd();
                        cp.WaitForExit(15000);
                        if (cp.ExitCode != 0) throw new InvalidOperationException("Probe compile failed: " + co + ce);
                    }
                }

                string protectedLoaded = RunProbeExe(protectedExe, decoyDir);
                string controlLoaded = RunProbeExe(controlExe, decoyDir);
                Check(controlLoaded.StartsWith(decoyDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase),
                    "control build without DefaultDllImportSearchPaths loads decoy hid.dll (" + controlLoaded + ")");
                Check(protectedLoaded.StartsWith(sys32 + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase),
                    "protected build with DefaultDllImportSearchPaths loads System32 hid.dll (" + protectedLoaded + ")");
            }
            finally
            {
                try { if (Directory.Exists(junctionDir)) Directory.Delete(junctionDir, false); } catch { }
                try { Directory.Delete(tempRoot, true); } catch { }
            }
        }

        static void CheckHardwareGuards()
        {
            int gpuWrites = 0, gpuReads = 0;
            Action<NvGpu, byte, byte[]> write = (gpu, address, report) => gpuWrites++;
            Func<NvGpu, byte, int, byte[]> read = (gpu, address, length) => { gpuReads++; return new byte[] { 1, 1, 1, 0 }; };
            var master = new NvGpu { Vendor = 0x10DE, Device = 0x2B85, SubVendor = 0x1458, SubDevice = 0x416E };
            var other5090 = new NvGpu { Vendor = 0x10DE, Device = 0x2B85, SubVendor = 0x10DE };
            var context = new DetectContext();
            context.Get("nvgpus", () => new List<NvGpu> { master });
            var driver = new GigabyteGpuRtx50Driver();
            var userEntry = new DeviceEntry { Driver = driver.Id };
            userEntry.Match["pci"] = new Dictionary<string, object>
            {
                { "vendor", "10DE" }, { "device", "2B85" }, { "subVendor", "1458" }, { "subDevice", "416E" }
            };
            Check(!driver.Detect(userEntry, context).Any() &&
                Log.RecentLines(10).Contains("can hang the GPU's I2C engine"),
                "an explicit RTX 5090 database match is skipped and logged");
            Check(GpuFusion.Probe(master, 0x75, 1, write, read) == null &&
                GpuFusion.Probe(other5090, 0x74, 1, write, read) == null && gpuWrites == 0 && gpuReads == 0,
                "RTX 5090 skips all I2C detection regardless of address or subsystem");
            Check(NvI2c.LightingBlockReason(master) != null && NvI2c.LightingBlockReason(other5090) != null,
                "RTX 5090 transport policy covers both Gigabyte and other subsystem vendors");

            var eagle = new NvGpu { Vendor = 0x10DE, Device = 0x2C05, SubVendor = 0x1458, SubDevice = 0x4182 };
            Check(GpuFusion.Probe(eagle, 0x75, 1, write, read) != null && gpuWrites == 1 && gpuReads == 1,
                "non-blocked GPU still runs the existing identification exchange");

            int probes = 0;
            Func<RamFury> probe = () => { probes++; return null; };
            RamFury.Open(() => new string[0], probe);
            RamFury.Open(() => new[] { null, " ", "Unknown", "Not Kingston", "Micron" }, probe);
            RamFury.Open(() => { throw new UnauthorizedAccessException("fake WMI access denial"); }, probe);
            RamFury.Open(() => { throw new System.Management.ManagementException("fake WMI failure"); }, probe);
            Check(probes == 0, "no Kingston SMBus probe without a readable Kingston manufacturer match");
            RamFury.Open(() => new[] { null, "Micron", "  kInGsToN  " }, probe);
            RamFury.Open(() => new[] { "Kingston Technology" }, probe);
            RamFury.Open(() => new[] { "Kingston Technology Company, Inc." }, probe);
            RamFury.Open(() => new[] { "Kingston Technology Corporation" }, probe);
            RamFury.Open(() => new[] { "0198" }, probe);
            RamFury.Open(() => new[] { "0x0198" }, probe);
            Check(probes == 6, "known Kingston manufacturer names and JEDEC code allow the SMBus probe");
        }

        static string MakeReleaseJson(string tag, string assetsJson)
        {
            return "[{\"tag_name\":\"" + tag + "\",\"draft\":false,\"prerelease\":false,\"assets\":" + assetsJson + "}]";
        }

        static string MakeAssetJson(string name, string url, long size, string digest)
        {
            string digestPart = digest == null ? "" : ",\"digest\":\"" + digest + "\"";
            return "{\"name\":\"" + name + "\",\"browser_download_url\":\"" + url + "\",\"size\":" + size + digestPart + "}";
        }

        static void CheckSelfUpdate()
        {
            string validHash = new string('A', 64);
            string validLower = validHash.ToLowerInvariant();
            string validUrl = "https://github.com/ShadowStudioApps/Lumos/releases/download/v99.0.0/Lumos.exe";

            // Release parsing & digest validation
            var ok = Updates.LatestRelease(MakeReleaseJson("v99.0.0", "[" + MakeAssetJson("Lumos.exe", validUrl, 500000, "sha256:" + validHash) + "]"));
            Check(ok != null && ok.CanInstall && ok.Sha256 == validLower && ok.Size == 500000 && ok.AssetUrl == validUrl,
                "valid Lumos.exe release with sha256 digest is installable");
            Check(Updates.LatestRelease(MakeReleaseJson("v" + AppVersion.Display, "[" + MakeAssetJson("Lumos.exe", validUrl, 500, "sha256:" + validHash) + "]")) == null,
                "LatestRelease returns null for current version");

            string[] badAssets = {
                "[]",
                "[" + MakeAssetJson("Lumos.zip", "https://github.com/ShadowStudioApps/Lumos/releases/download/v99.0.0/Lumos.zip", 500, "sha256:" + validHash) + "]",
                "[" + MakeAssetJson("lumos.exe", validUrl, 500, "sha256:" + validHash) + "]",
                "[" + MakeAssetJson("Lumos.exe", validUrl, 500, "sha256:" + validHash) + "," + MakeAssetJson("Lumos.exe", validUrl, 500, "sha256:" + validHash) + "]",
                "[" + MakeAssetJson("Lumos.exe", validUrl, 500, null) + "]",
                "[" + MakeAssetJson("Lumos.exe", validUrl, 500, "sha512:" + validHash) + "]",
                "[" + MakeAssetJson("Lumos.exe", validUrl, 500, "sha256:abcd") + "]",
                "[" + MakeAssetJson("Lumos.exe", validUrl, 500, "sha256:" + new string('G', 64)) + "]",
                "[" + MakeAssetJson("Lumos.exe", validUrl, 0, "sha256:" + validHash) + "]",
                "[" + MakeAssetJson("Lumos.exe", validUrl, Updates.MaxAssetBytes + 1, "sha256:" + validHash) + "]",
                "[" + MakeAssetJson("Lumos.exe", "http://github.com/ShadowStudioApps/Lumos/releases/download/v99.0.0/Lumos.exe", 500, "sha256:" + validHash) + "]",
                "[" + MakeAssetJson("Lumos.exe", "https://github.com/OtherOrg/Lumos/releases/download/v99.0.0/Lumos.exe", 500, "sha256:" + validHash) + "]",
                "[" + MakeAssetJson("Lumos.exe", "https://objects.githubusercontent.com/foo/Lumos.exe", 500, "sha256:" + validHash) + "]",
                "[" + MakeAssetJson("Lumos.exe", "https://evil.example/ShadowStudioApps/Lumos/releases/download/v99.0.0/Lumos.exe", 500, "sha256:" + validHash) + "]",
                "[" + MakeAssetJson("Lumos.exe", "https://user@github.com/ShadowStudioApps/Lumos/releases/download/v99.0.0/Lumos.exe", 500, "sha256:" + validHash) + "]",
                "[" + MakeAssetJson("Lumos.exe", "https://github.com:8443/ShadowStudioApps/Lumos/releases/download/v99.0.0/Lumos.exe", 500, "sha256:" + validHash) + "]",
            };
            bool allRefused = true;
            foreach (string assets in badAssets)
            {
                var r = Updates.LatestRelease(MakeReleaseJson("v99.0.0", assets));
                if (r == null || r.CanInstall) { allRefused = false; Console.WriteLine("  NOT REFUSED: " + assets); }
            }
            Check(allRefused, "invalid asset name, duplicate, missing/bad digest, bad size, and bad URL are refused");

            // Host allowlist & redirect URI validation
            Check(Updates.ValidateDownloadUri("https://objects.githubusercontent.com/github-production-release-asset/123", false).Host == "objects.githubusercontent.com"
                && Updates.ValidateDownloadUri("https://release-assets.githubusercontent.com/abc", false).Host == "release-assets.githubusercontent.com"
                && Updates.ValidateDownloadUri("https://github-releases.githubusercontent.com/abc", false).Host == "github-releases.githubusercontent.com"
                && Updates.ValidateDownloadUri(validUrl, false).Host == "github.com",
                "allowed GitHub release hosts pass redirect validation");

            string[] badRedirects = {
                "http://objects.githubusercontent.com/abc",
                "https://github-production-release-asset-2e65be.s3.amazonaws.com/abc",
                "https://raw.githubusercontent.com/ShadowStudioApps/Lumos/main/Lumos.exe",
                "https://gist.githubusercontent.com/user/123",
                "https://github.com.evil.example/ShadowStudioApps/Lumos/releases/download/v99.0.0/Lumos.exe",
                "https://github.com./ShadowStudioApps/Lumos/releases/download/v99.0.0/Lumos.exe",
                "https://github.com/OtherOrg/OtherRepo/releases/download/v1.0.0/Lumos.exe",
                "https://github.com/ShadowStudioApps/Lumos/releases/download/v99.0.0/../other/Lumos.exe",
                "https://127.0.0.1/Lumos.exe",
                "relative/Lumos.exe",
            };
            bool allRedirectsRefused = true;
            foreach (string bad in badRedirects)
            {
                bool threw = false;
                try { Updates.ValidateDownloadUri(bad, false); } catch (InvalidDataException) { threw = true; }
                if (!threw) { allRedirectsRefused = false; Console.WriteLine("  REDIRECT NOT REFUSED: " + bad); }
            }
            Check(allRedirectsRefused, "disallowed redirect hosts, HTTP, traversal, and wrong GitHub paths are rejected");
            Check(Updates.HashesEqual(validLower, validHash) && !Updates.HashesEqual(validLower, new string('b', 64)),
                "HashesEqual compares SHA-256 hex case-insensitively");

            // Test build guard
            bool testGuard = false;
            try { Updates.BuildInstallerStartInfo(@"C:\temp\new.exe", ok, 1234, null); }
            catch (InvalidOperationException) { testGuard = true; }
            Check(testGuard, "test build refuses to launch self-updater");

            // PSModulePath lockdown
            var safePsi = new System.Diagnostics.ProcessStartInfo(Updates.PowerShellPath());
            Updates.ApplySafeEnvironment(safePsi);
            string expectedModules = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),
                @"WindowsPowerShell\v1.0\Modules");
            Check(string.Equals(safePsi.EnvironmentVariables["PSModulePath"], expectedModules, StringComparison.OrdinalIgnoreCase)
                && safePsi.EnvironmentVariables["PSModulePath"].IndexOf(';') < 0,
                "installer restricts PSModulePath solely to System32 WindowsPowerShell Modules");

            // Generated command line & script safety (ASCII + all four Unicode single-quote delimiters)
            const string curly = "\u2018\u2019\u201A\u201B";
            string trickyTarget = @"C:\Temp\space dir\O'Brien " + curly + @" $cost (a&b)\تجربة\Lumos.exe";
            string script = Updates.BuildInstallerScript(trickyTarget, validLower, "v99.0.0", ok.PageUrl, 4242, new[] { "--hidden" }, true);
            string psArgs = Updates.BuildInstallerArguments(script);
            Check(File.Exists(Updates.PowerShellPath())
                && Updates.PowerShellPath().IndexOf(@"\System32\WindowsPowerShell\v1.0\powershell.exe", StringComparison.OrdinalIgnoreCase) >= 0,
                "PowerShell path uses full System32 WindowsPowerShell path");
            Check(psArgs.StartsWith("-NoProfile -Command \"", StringComparison.Ordinal)
                && psArgs.IndexOf("EncodedCommand", StringComparison.OrdinalIgnoreCase) < 0
                && psArgs.IndexOf(".ps1", StringComparison.OrdinalIgnoreCase) < 0,
                "installer command uses -NoProfile -Command without script file or EncodedCommand");
            Check(script.IndexOf('"') < 0 && script.IndexOf('\n') < 0 && script.IndexOf('\r') < 0
                && script.Contains("'C:\\Temp\\space dir\\O''Brien \u2018\u2018\u2019\u2019\u201A\u201A\u201B\u201B $cost (a&b)\\تجربة\\Lumos.exe'"),
                "installer script safely doubles ASCII and all four Unicode single quotes on one line");
            string portablePath = @"C:\Users\Alice\Downloads\PortableLumos\Lumos.exe";
            string protectedPath = @"C:\Program Files\Lumos\Lumos.exe";
            string portableScript = Updates.BuildInstallerScript(protectedPath, validLower, "v99.0.0", ok.PageUrl, 4242, new[] { "--hidden" }, true);
            Check(portableScript.IndexOf(portablePath, StringComparison.OrdinalIgnoreCase) < 0
                && portableScript.Contains("$target='C:\\Program Files\\Lumos\\Lumos.exe'")
                && portableScript.Contains("Get-FileHash -LiteralPath $tmp -Algorithm SHA256")
                && portableScript.IndexOf("$staged", StringComparison.OrdinalIgnoreCase) < 0
                && portableScript.IndexOf("Lumos-update-", StringComparison.OrdinalIgnoreCase) < 0
                && portableScript.IndexOf("Copy-Item", StringComparison.OrdinalIgnoreCase) < 0
                && portableScript.Contains("Assert-ProtectedAcl $dir $true")
                && portableScript.Contains("$targetSafe=$false")
                && portableScript.Contains("if($hadInstalled -and $targetSafe -and (Test-Path -LiteralPath $target))")
                && portableScript.Contains("No previous installed copy was found. Please start Lumos manually."),
                "updater script targets only protected path, never touches TEMP, enforces ACL, and gates relaunch on targetSafe");

            CheckInstallerAstStructure(validLower, ok.PageUrl);
            CheckInstallerEndToEnd();
        }

        static void CompileDummyExe(string csc, string srcPath, string outExe, string tag, int sleepMs, int exitCode)
        {
            string code =
                "using System; using System.IO; using System.Threading;\r\n" +
                "class P { static int Main(string[] args) {\r\n" +
                "  string dir = Path.GetDirectoryName(typeof(P).Assembly.Location);\r\n" +
                "  File.AppendAllText(Path.Combine(dir, \"started.log\"), \"" + tag + ":\" + string.Join(\" \", args) + Environment.NewLine);\r\n" +
                "  if (" + sleepMs + " > 0) Thread.Sleep(" + sleepMs + ");\r\n" +
                "  return " + exitCode + ";\r\n" +
                "} }";
            File.WriteAllText(srcPath, code);
            var psi = new System.Diagnostics.ProcessStartInfo(csc, "/nologo /target:exe /out:\"" + outExe + "\" \"" + srcPath + "\"")
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
            };
            using (var p = System.Diagnostics.Process.Start(psi))
            {
                string stdout = p.StandardOutput.ReadToEnd();
                string stderr = p.StandardError.ReadToEnd();
                p.WaitForExit(15000);
                if (p.ExitCode != 0) throw new InvalidOperationException("Dummy compile failed: " + stdout + stderr);
            }
        }

        static string GetAstSignature(string script)
        {
            string probe =
                "$e=$null;$t=$null;" +
                "$s=[System.IO.File]::ReadAllText($env:LUMOS_AST_FILE,[System.Text.Encoding]::UTF8);" +
                "$a=[System.Management.Automation.Language.Parser]::ParseInput($s,[ref]$t,[ref]$e);" +
                "if($e.Count -ne 0){Write-Output ('ERRORS='+$e.Count);foreach($x in $e){Write-Output $x.Message};exit 2};" +
                "$sig=($a.EndBlock.Statements|ForEach-Object{$_.GetType().Name}) -join ',';" +
                "Write-Output ('SIG='+$sig)";
            string tmp = Path.Combine(Path.GetTempPath(), "lumos-ast-" + Guid.NewGuid().ToString("N") + ".txt");
            try
            {
                File.WriteAllText(tmp, script, new System.Text.UTF8Encoding(false));
                var psi = new System.Diagnostics.ProcessStartInfo(Updates.PowerShellPath(), Updates.BuildInstallerArguments(probe))
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.System),
                };
                Updates.ApplySafeEnvironment(psi);
                psi.EnvironmentVariables["LUMOS_AST_FILE"] = tmp;
                using (var p = System.Diagnostics.Process.Start(psi))
                {
                    string so = p.StandardOutput.ReadToEnd();
                    string se = p.StandardError.ReadToEnd();
                    p.WaitForExit(15000);
                    return p.ExitCode == 0 ? so.Trim() : ("EXIT=" + p.ExitCode + " " + so.Trim() + " " + se.Trim());
                }
            }
            finally
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            }
        }

        static void CheckInstallerAstStructure(string sha256, string releaseUrl)
        {
            string baseline = Updates.BuildInstallerScript(
                @"C:\Temp\plain\Lumos.exe", sha256, "v99.0.0", releaseUrl, 4242, new[] { "--hidden" });
            string baseSig = GetAstSignature(baseline);
            bool allMatch = baseSig.StartsWith("SIG=", StringComparison.Ordinal);
            string[] quoteChars = { "'", "\u2018", "\u2019", "\u201A", "\u201B" };
            foreach (string q in quoteChars)
            {
                string inject = q + ";Write-Host PWNED;" + q;
                string hostile = Updates.BuildInstallerScript(
                    @"C:\Temp\" + inject + @"\Lumos.exe",
                    sha256, "v99.0.0" + inject, releaseUrl, 4242, new[] { "--hidden" });
                string sig = GetAstSignature(hostile);
                if (sig != baseSig)
                {
                    allMatch = false;
                    Console.WriteLine("  AST MISMATCH for U+" + ((int)q[0]).ToString("X4") + ": base=[" + baseSig + "] got=[" + sig + "]");
                }
            }
            Check(allMatch, "PowerShell parse-only AST statement structure is unchanged for ASCII and all four Unicode single quotes");
        }

        static int RunInstallerScript(string script, out string output)
        {
            var psi = new System.Diagnostics.ProcessStartInfo(Updates.PowerShellPath(), Updates.BuildInstallerArguments(script))
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                RedirectStandardInput = true,
                WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.System),
            };
            Updates.ApplySafeEnvironment(psi);
            using (var p = System.Diagnostics.Process.Start(psi))
            {
                p.StandardInput.Close();
                string so = p.StandardOutput.ReadToEnd();
                string se = p.StandardError.ReadToEnd();
                if (!p.WaitForExit(30000)) { try { p.Kill(); } catch { } output = so + se + "\n[TIMEOUT]"; return -1; }
                output = so + se;
                return p.ExitCode;
            }
        }

        static string Sha256File(string path)
        {
            using (var sha = SHA256.Create())
            using (var fs = File.OpenRead(path))
                return BitConverter.ToString(sha.ComputeHash(fs)).Replace("-", "").ToLowerInvariant();
        }

        static string WaitForLog(string dir, string expected)
        {
            string logPath = Path.Combine(dir, "started.log");
            for (int i = 0; i < 20; i++)
            {
                try
                {
                    if (File.Exists(logPath))
                    {
                        string text = File.ReadAllText(logPath);
                        if (text.Contains(expected)) return text;
                    }
                }
                catch { }
                System.Threading.Thread.Sleep(100);
            }
            return File.Exists(logPath) ? File.ReadAllText(logPath) : "";
        }

        static void CheckInstallerEndToEnd()
        {
            string csc = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), @"Microsoft.NET\Framework64\v4.0.30319\csc.exe");
            string root = Path.Combine(Path.GetTempPath(), "lumos-upd-e2e-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                string oldBin = Path.Combine(root, "old.exe");
                string newBin = Path.Combine(root, "new.exe");
                string crashBin = Path.Combine(root, "crash.exe");
                string waitBin = Path.Combine(root, "waiter.exe");
                CompileDummyExe(csc, Path.Combine(root, "old.cs"), oldBin, "old", 3500, 0);
                CompileDummyExe(csc, Path.Combine(root, "new.cs"), newBin, "new", 3500, 0);
                CompileDummyExe(csc, Path.Combine(root, "crash.cs"), crashBin, "crash", 0, 1);
                CompileDummyExe(csc, Path.Combine(root, "waiter.cs"), waitBin, "wait", 500, 0);
                string oldHash = Sha256File(oldBin);
                string newHash = Sha256File(newBin);
                string crashHash = Sha256File(crashBin);
                string releaseUrl = Updates.ReleasePageUrl("v99.0.0");

                // 1. Happy path: CopyStagedToProtected copies from %TEMP% (with curly quotes), verifies hash, cleans %TEMP%,
                //    then script waits, re-verifies, backs up, replaces, and starts exe at tricky Unicode path.
                const string curly = "\u2018\u2019\u201A\u201B";
                string dir1 = Path.Combine(root, @"space dir\O'Brien " + curly + @" $cost (a&b)\تجربة");
                Directory.CreateDirectory(dir1);
                string target1 = Path.Combine(dir1, "Lumos.exe");
                File.Copy(oldBin, target1);
                string stageDir1 = Path.Combine(root, "Lumos-update-" + curly + "-case1");
                Directory.CreateDirectory(stageDir1);
                string staged1 = Path.Combine(stageDir1, "Lumos.exe");
                File.Copy(newBin, staged1);
                string copiedTmp1 = Updates.CopyStagedToProtected(staged1, target1, newHash, false);
                int waiterPid;
                using (var wp = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(waitBin) { UseShellExecute = false, CreateNoWindow = true }))
                    waiterPid = wp.Id;
                string out1;
                int ec1 = RunInstallerScript(Updates.BuildInstallerScript(target1, newHash, "v99.0.0", releaseUrl, waiterPid, new[] { "--hidden" }, false), out out1);
                string log1 = File.Exists(Path.Combine(dir1, "started.log")) ? File.ReadAllText(Path.Combine(dir1, "started.log")) : "";
                Check(ec1 == 0 && copiedTmp1 == target1 + ".new" && Sha256File(target1) == newHash && File.Exists(target1 + ".bak") && Sha256File(target1 + ".bak") == oldHash
                    && !File.Exists(staged1) && !Directory.Exists(stageDir1) && log1.Contains("new:--hidden"),
                    "E2E happy path copies staged, cleans TEMP, waits, verifies, backs up, replaces, and starts exe at tricky Unicode path");

                // 2. Hash mismatch in protected .new keeps old exe and restarts it
                string dir2 = Path.Combine(root, "case2-hash");
                Directory.CreateDirectory(dir2);
                string target2 = Path.Combine(dir2, "Lumos.exe");
                File.Copy(oldBin, target2);
                File.WriteAllText(target2 + ".new", "tampered");
                string out2;
                int ec2 = RunInstallerScript(Updates.BuildInstallerScript(target2, newHash, "v99.0.0", releaseUrl, 999999, null, false), out out2);
                string log2 = WaitForLog(dir2, "old:");
                bool ok2 = ec2 != 0 && Sha256File(target2) == oldHash && out2.Contains("SHA-256") && out2.Contains(releaseUrl) && log2.Contains("old:");
                if (!ok2) Console.WriteLine("  CASE2 ec=" + ec2 + " log=[" + log2.Trim() + "] out=[" + out2.Replace("\r", " ").Replace("\n", " | ") + "]");
                Check(ok2, "E2E hash mismatch keeps old exe, prints error + releases URL, and restarts old exe");

                // 3. New exe exits immediately -> rollback backup and restart old exe
                string dir3 = Path.Combine(root, "case3-crash");
                Directory.CreateDirectory(dir3);
                string target3 = Path.Combine(dir3, "Lumos.exe");
                File.Copy(oldBin, target3);
                File.Copy(crashBin, target3 + ".new");
                string out3;
                int ec3 = RunInstallerScript(Updates.BuildInstallerScript(target3, crashHash, "v99.0.0", releaseUrl, 999999, null, false), out out3);
                string log3 = WaitForLog(dir3, "old:");
                bool ok3 = ec3 != 0 && Sha256File(target3) == oldHash && out3.Contains("restored") && out3.Contains(releaseUrl)
                    && log3.Contains("crash:") && log3.Contains("old:");
                if (!ok3) Console.WriteLine("  CASE3 ec=" + ec3 + " log=[" + log3.Trim() + "] out=[" + out3.Replace("\r", " ").Replace("\n", " | ") + "]");
                Check(ok3, "E2E immediate exit restores backup, prints error + releases URL, and restarts old exe");

                // 4. Target file locked -> keeps old exe untouched and reports failure
                string dir4 = Path.Combine(root, "case4-locked");
                Directory.CreateDirectory(dir4);
                string target4 = Path.Combine(dir4, "Lumos.exe");
                File.Copy(oldBin, target4);
                File.Copy(newBin, target4 + ".new");
                int ec4;
                string out4;
                using (var locker = new FileStream(target4, FileMode.Open, FileAccess.Read, FileShare.Read))
                    ec4 = RunInstallerScript(Updates.BuildInstallerScript(target4, newHash, "v99.0.0", releaseUrl, 999999, null, false), out out4);
                string log4 = WaitForLog(dir4, "old:");
                bool ok4 = ec4 != 0 && Sha256File(target4) == oldHash && out4.Contains("Update failed:") && out4.Contains(releaseUrl) && log4.Contains("old:");
                if (!ok4) Console.WriteLine("  CASE4 ec=" + ec4 + " log=[" + log4.Trim() + "] out=[" + out4.Replace("\r", " ").Replace("\n", " | ") + "]");
                Check(ok4, "E2E locked target keeps old exe, prints error + releases URL, and restarts old exe");

                // 5. Missing/unwritable destination folder -> fails cleanly with plain English message + releases URL
                string missingTarget = Path.Combine(root, "missing-folder", "Lumos.exe");
                string out5;
                int ec5 = RunInstallerScript(Updates.BuildInstallerScript(missingTarget, newHash, "v99.0.0", releaseUrl, 999999, null, false), out out5);
                Check(ec5 != 0 && !File.Exists(missingTarget) && out5.Contains("does not exist") && out5.Contains(releaseUrl),
                    "E2E missing install folder fails cleanly with plain English message and releases URL");

                // 6. First-time install failure (no previous installed copy) -> does NOT relaunch anything; asks user to start manually
                string dir6 = Path.Combine(root, "case6-first-fail");
                Directory.CreateDirectory(dir6);
                string target6 = Path.Combine(dir6, "Lumos.exe");
                File.WriteAllText(target6 + ".new", "tampered");
                string out6;
                int ec6 = RunInstallerScript(Updates.BuildInstallerScript(target6, newHash, "v99.0.0", releaseUrl, 999999, null, false), out out6);
                Check(ec6 != 0 && !File.Exists(target6) && !File.Exists(Path.Combine(dir6, "started.log"))
                    && out6.Contains("No previous installed copy was found. Please start Lumos manually.")
                    && out6.Contains(releaseUrl),
                    "E2E first-time install failure does not launch portable/uninstalled path and asks user to start manually");

                // 7. Unprotected temp folder with verifyProtectedAcl=true must be rejected before writing anything
                string dir7 = Path.Combine(root, "case7-bad-acl");
                Directory.CreateDirectory(dir7);
                string target7 = Path.Combine(dir7, "Lumos.exe");
                File.Copy(newBin, target7 + ".new");
                string out7;
                int ec7 = RunInstallerScript(Updates.BuildInstallerScript(target7, newHash, "v99.0.0", releaseUrl, 999999, null, true), out out7);
                Check(ec7 != 0 && !File.Exists(target7) && out7.Contains("Update failed:"),
                    "E2E updater refuses unprotected install folder when ACL check is enabled");

                // 7b. Existing exe in unprotected folder with verifyProtectedAcl=true must NOT be relaunched on ACL failure
                string dir7b = Path.Combine(root, "case7b-existing-bad-acl");
                Directory.CreateDirectory(dir7b);
                string target7b = Path.Combine(dir7b, "Lumos.exe");
                File.Copy(oldBin, target7b);
                File.Copy(newBin, target7b + ".new");
                string out7b;
                int ec7b = RunInstallerScript(Updates.BuildInstallerScript(target7b, newHash, "v99.0.0", releaseUrl, 999999, null, true), out out7b);
                Check(ec7b != 0 && Sha256File(target7b) == oldHash && !File.Exists(Path.Combine(dir7b, "started.log"))
                    && out7b.Contains("did not pass security checks and was not started"),
                    "E2E updater refuses to relaunch existing exe when ACL check fails");

                // 8. Downgrade check rejects older release when installed exe is newer
                string verCs = Path.Combine(root, "ver99.cs");
                string verExe = Path.Combine(root, "ver99.exe");
                File.WriteAllText(verCs, "[assembly: System.Reflection.AssemblyInformationalVersion(\"99.5.0\")] class P { static void Main() {} }");
                var vpsi = new System.Diagnostics.ProcessStartInfo(csc, "/nologo /target:exe /out:\"" + verExe + "\" \"" + verCs + "\"")
                {
                    UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
                };
                using (var vp = System.Diagnostics.Process.Start(vpsi)) { vp.StandardOutput.ReadToEnd(); vp.StandardError.ReadToEnd(); vp.WaitForExit(15000); }
                var relOlder = new ReleaseInfo("v99.0.0", "https://github.com/ShadowStudioApps/Lumos/releases/download/v99.0.0/Lumos.exe", newHash, 100, releaseUrl, null);
                string downProblem;
                Check(!Updates.CanUpgradeTarget(relOlder, verExe, out downProblem) && downProblem.Contains("99.5.0"),
                    "CanUpgradeTarget refuses to downgrade a newer installed copy");
            }
            finally
            {
                // Give dummy exes a moment to finish sleeping before deleting temp dir.
                System.Threading.Thread.Sleep(4500);
                try { Directory.Delete(root, true); } catch { }
            }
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
            Directory.CreateDirectory(LumosData.Folder);
            File.WriteAllText(Path.Combine(LumosData.Folder, "settings.ini"), "autoUpdates=0\r\n");
            var settings = Settings.Load();
            Check(settings.AutoUpdates && Updates.Due(settings, now), "legacy autoUpdates=0 starts automatic checks on once");
            settings.AutoUpdates = false;
            settings.Save();
            string savedIni = File.ReadAllText(Path.Combine(LumosData.Folder, "settings.ini"));
            settings = Settings.Load();
            Check(savedIni.Contains("autoUpdateChecks=0") && !savedIni.Contains("autoUpdates=")
                && !settings.AutoUpdates && !Updates.Due(settings, now),
                "saved autoUpdateChecks=0 choice survives restart");
            settings.AutoUpdates = true;
            Check(Updates.Due(settings, now), "enabling automatic checks makes first check due");
            settings.LastUpdateCheckUtcTicks = now;
            settings.Save();
            settings = Settings.Load();
            Check(!Updates.Due(settings, now + TimeSpan.TicksPerDay - 1) && Updates.Due(settings, now + TimeSpan.TicksPerDay),
                "24-hour interval survives restart");
            Check(Updates.ShouldNotify(settings, "v99.0.0"), "new version notifies by default");
            settings.SkippedUpdateTag = "v99.0.0";
            settings.Save();
            settings = Settings.Load();
            Check(!Updates.ShouldNotify(settings, "V99.0.0") && Updates.ShouldNotify(settings, "v99.1.0"),
                "Later silences only the dismissed version across restart");
            CheckSelfUpdate();

            string sample = "work-PC\\A.B at C:\\Users\\Another Person\\private.txt\r\n" +
                "c:/users/Elsewhere/Documents/log.txt\r\nD:\\\\Users\\\\Someone\\\\log\r\nGPU 123";
            string safe = ProblemReport.Sanitize(sample, "a.b", "WORK-PC");
            Check(safe == "[redacted]\\[redacted] at [local path]\r\n[local path]\r\n[local path]\r\nGPU 123",
                "case, regex characters, machine, other profiles, spaces and slash variants");

            string details = "HID model | usb 048D:5711 usagePage 0059 usage 0001\r\n" +
                "Graphics card | pci 10DE:2C05 subsys 1458:4182\r\n" +
                @"\\?\HID#VID_048D&PID_5711#InterfaceUnique42#{4d1e55b2-f16f-11cf-88cb-001111000030}" + "\r\n" +
                @"USB\VID_0416&PID_8050\UsbSerialPnp55" + "\r\n" +
                @"PCI\\VEN_10DE&DEV_2C05&SUBSYS_41821458\\PciInstance66" + "\r\n" +
                @"SWD\MMDEVAPI\AudioInstance23" + "\r\n" +
                "Device instance ID: UnfamiliarEnumerator987 | Firmware 2.0\r\n" +
                "\"DeviceInstancePath\":\"OpaqueEnumerator543\"\r\n" +
                "Serial Number: \"Serial 0 A9\" | S/N=LabelledSN19\r\n" +
                "iSerialNumber 3 UsbDescriptorSerial8\r\n" +
                "User name: O'OtherAccount | Computer Name = PrivateHost07\r\n" +
                @"D:\Private Projects\plugin.dll | \\StorageName\PrivateShare\user-report.txt" + "\r\n" +
                @"in 'G:\Users\O'ExampleAccount\private-project.dll'" + "\r\n" +
                @"\\?\E:\Private Archive\plugin.dll | file:///F:/private-path/file.txt" + "\r\n" +
                "Problem at https://github.com/ShadowStudioApps/Lumos/issues";
            string devices = ProblemReport.Create(details, false);
            Check(!devices.Contains("InterfaceUnique42") && !devices.Contains("UsbSerialPnp55") &&
                !devices.Contains("PciInstance66") && !devices.Contains("AudioInstance23") &&
                !devices.Contains("UnfamiliarEnumerator987") && !devices.Contains("OpaqueEnumerator543") &&
                !devices.Contains("4d1e55b2"),
                "device export removes HID links and PnP instance paths");
            Check(!devices.Contains("Serial 0 A9") && !devices.Contains("LabelledSN19") &&
                !devices.Contains("UsbDescriptorSerial8") && !devices.Contains("OtherAccount") &&
                !devices.Contains("PrivateHost07"), "device export removes labeled serials and account names");
            Check(!devices.Contains("Private Projects") && !devices.Contains("StorageName") &&
                !devices.Contains("Private Archive") && !devices.Contains("private-path") && !devices.Contains("ExampleAccount") &&
                devices.Contains("https://github.com/ShadowStudioApps/Lumos/issues"),
                "device export removes local, UNC and file URI paths while retaining HTTPS links");
            Check(devices.Contains("usb 048D:5711 usagePage 0059 usage 0001") &&
                devices.Contains("pci 10DE:2C05 subsys 1458:4182") && devices.Contains("Firmware 2.0") &&
                !devices.Contains("[Recent log]"), "device export retains diagnostic hardware IDs and omits log lines");

            Directory.CreateDirectory(Log.Folder);
            using (var writer = new StreamWriter(Path.Combine(Log.Folder, "prism.1.log")))
                for (int i = 0; i < 200; i++) writer.WriteLine("line-" + i);
            string lampFingerprint = "0123456789aBcDef0123456789AbCdEf";
            File.WriteAllText(Path.Combine(Log.Folder, "prism.log"),
                "Lumos writer hid-lamparray#" + lampFingerprint + @" failed at HID\VID_048D&PID_5711\LogOnlyInstance" +
                " | Serial=LogOnlySerial | User=" + Environment.UserName + " | SHA-256=" + lampFingerprint + "\nline-201\n");
            string report = ProblemReport.Create(details, true);
            Check(report.Contains("Windows build") && !report.Contains("Private Projects") &&
                report.Contains("[Recent log]\r\nline-2\r\n") && report.EndsWith("line-201\r\n"),
                "sanitized device report with last 200 lines across log rotation");
            Check(!report.Contains("LogOnlyInstance") && !report.Contains("LogOnlySerial") &&
                report.Contains("Lumos writer hid-lamparray#[device instance]") && report.Contains("User=[redacted]") &&
                report.Contains("SHA-256=" + lampFingerprint), "problem export redacts log identifiers and retains plugin hashes");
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
                    Check(Settings.Load().OffOnPowerDown, "shutdown setting defaults on for a fresh profile");
                    if (LumosData.IsTest && !string.Equals(LumosData.AppData, real, StringComparison.OrdinalIgnoreCase))
                    {
                        CheckUpdatesAndReports();
                        CheckSecureInstall();
                        CheckCodePluginsRemoved();
                        CheckNativeDllSecurity();
                        CheckHardwareGuards();
                        CustomEffectCheck.Run(Check);
                        PowerOffCheck.Run(Check);
                        LampArrayDriverCheck.Run(Check);
                        OpenRgbCheck.Run(Check);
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
                    Check(!ini.Contains("plugins="), "migrated settings drop legacy plugins entries");
                    Check(File.Exists(Path.Combine(lumos, "devices.user.json")), "device overrides are copied");
                    Check(!File.Exists(Path.Combine(lumos, "logs", "prism.log"))
                        && File.Exists(Path.Combine(legacy, "logs", "prism.log")),
                        "legacy logs stay in Prism folder and are not copied");
                    Check(File.Exists(Path.Combine(legacy, "settings.ini")), "the old Prism folder is left intact");
                    Check((Settings.Load().Color.ToArgb() & 0xFFFFFF) == 0xFF8080, "Settings.Load reads migrated settings cleanly");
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
