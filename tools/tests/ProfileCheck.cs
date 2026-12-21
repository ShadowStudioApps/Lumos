using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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
                    Check(!Settings.Load().AllowCodePlugins, "plugins default to off");
                    Check(Settings.Load().OffOnPowerDown, "shutdown setting defaults on for a fresh profile");
                    if (LumosData.IsTest && !string.Equals(LumosData.AppData, real, StringComparison.OrdinalIgnoreCase))
                    {
                        CheckUpdatesAndReports();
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
