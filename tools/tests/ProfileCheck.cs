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
            try { Updates.BuildInstallerStartInfo(@"C:\temp\Lumos.exe", @"C:\temp\new.exe", ok, 1234, null); }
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
            string trickyStage = @"C:\Temp\Lumos-update-" + curly + @"-123\Lumos.exe";
            string script = Updates.BuildInstallerScript(trickyTarget, trickyStage, validLower, "v99.0.0", ok.PageUrl, 4242, new[] { "--hidden" });
            string psArgs = Updates.BuildInstallerArguments(script);
            Check(File.Exists(Updates.PowerShellPath())
                && Updates.PowerShellPath().IndexOf(@"\System32\WindowsPowerShell\v1.0\powershell.exe", StringComparison.OrdinalIgnoreCase) >= 0,
                "PowerShell path uses full System32 WindowsPowerShell path");
            Check(psArgs.StartsWith("-NoProfile -Command \"", StringComparison.Ordinal)
                && psArgs.IndexOf("EncodedCommand", StringComparison.OrdinalIgnoreCase) < 0
                && psArgs.IndexOf(".ps1", StringComparison.OrdinalIgnoreCase) < 0,
                "installer command uses -NoProfile -Command without script file or EncodedCommand");
            Check(script.IndexOf('"') < 0 && script.IndexOf('\n') < 0 && script.IndexOf('\r') < 0
                && script.Contains("'C:\\Temp\\space dir\\O''Brien \u2018\u2018\u2019\u2019\u201A\u201A\u201B\u201B $cost (a&b)\\تجربة\\Lumos.exe'")
                && script.Contains("'C:\\Temp\\Lumos-update-\u2018\u2018\u2019\u2019\u201A\u201A\u201B\u201B-123\\Lumos.exe'"),
                "installer script safely doubles ASCII and all four Unicode single quotes on one line");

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
                @"C:\Temp\plain\Lumos.exe", @"C:\Temp\Lumos-update-base\Lumos.exe", sha256, "v99.0.0", releaseUrl, 4242, new[] { "--hidden" });
            string baseSig = GetAstSignature(baseline);
            bool allMatch = baseSig.StartsWith("SIG=", StringComparison.Ordinal);
            string[] quoteChars = { "'", "\u2018", "\u2019", "\u201A", "\u201B" };
            foreach (string q in quoteChars)
            {
                string inject = q + ";Write-Host PWNED;" + q;
                string hostile = Updates.BuildInstallerScript(
                    @"C:\Temp\" + inject + @"\Lumos.exe",
                    @"C:\Temp\Lumos-update-" + inject + @"\Lumos.exe",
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

                // 1. Happy path with spaces, ASCII single quote, all four Unicode single quotes, $, parentheses, &, and non-ASCII
                const string curly = "\u2018\u2019\u201A\u201B";
                string dir1 = Path.Combine(root, @"space dir\O'Brien " + curly + @" $cost (a&b)\تجربة");
                Directory.CreateDirectory(dir1);
                string target1 = Path.Combine(dir1, "Lumos.exe");
                File.Copy(oldBin, target1);
                string stageDir1 = Path.Combine(root, "Lumos-update-" + curly + "-case1");
                Directory.CreateDirectory(stageDir1);
                string staged1 = Path.Combine(stageDir1, "Lumos.exe");
                File.Copy(newBin, staged1);
                int waiterPid;
                using (var wp = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(waitBin) { UseShellExecute = false, CreateNoWindow = true }))
                    waiterPid = wp.Id;
                string out1;
                int ec1 = RunInstallerScript(Updates.BuildInstallerScript(target1, staged1, newHash, "v99.0.0", releaseUrl, waiterPid, new[] { "--hidden" }), out out1);
                string log1 = File.Exists(Path.Combine(dir1, "started.log")) ? File.ReadAllText(Path.Combine(dir1, "started.log")) : "";
                Check(ec1 == 0 && Sha256File(target1) == newHash && File.Exists(target1 + ".bak") && Sha256File(target1 + ".bak") == oldHash
                    && !File.Exists(staged1) && !Directory.Exists(stageDir1) && log1.Contains("new:--hidden"),
                    "E2E happy path waits, verifies, backs up, replaces, cleans up, and starts exe at tricky Unicode path");

                // 2. Hash mismatch keeps old exe and restarts it
                string dir2 = Path.Combine(root, "case2-hash");
                Directory.CreateDirectory(dir2);
                string target2 = Path.Combine(dir2, "Lumos.exe");
                File.Copy(oldBin, target2);
                string stageDir2 = Path.Combine(root, "Lumos-update-case2");
                Directory.CreateDirectory(stageDir2);
                string staged2 = Path.Combine(stageDir2, "Lumos.exe");
                File.WriteAllText(staged2, "tampered");
                string out2;
                int ec2 = RunInstallerScript(Updates.BuildInstallerScript(target2, staged2, newHash, "v99.0.0", releaseUrl, 999999, null), out out2);
                string log2 = WaitForLog(dir2, "old:");
                bool ok2 = ec2 != 0 && Sha256File(target2) == oldHash && out2.Contains("SHA-256") && out2.Contains(releaseUrl) && log2.Contains("old:");
                if (!ok2) Console.WriteLine("  CASE2 ec=" + ec2 + " log=[" + log2.Trim() + "] out=[" + out2.Replace("\r", " ").Replace("\n", " | ") + "]");
                Check(ok2, "E2E hash mismatch keeps old exe, prints error + releases URL, and restarts old exe");

                // 3. New exe exits immediately -> rollback backup and restart old exe
                string dir3 = Path.Combine(root, "case3-crash");
                Directory.CreateDirectory(dir3);
                string target3 = Path.Combine(dir3, "Lumos.exe");
                File.Copy(oldBin, target3);
                string stageDir3 = Path.Combine(root, "Lumos-update-case3");
                Directory.CreateDirectory(stageDir3);
                string staged3 = Path.Combine(stageDir3, "Lumos.exe");
                File.Copy(crashBin, staged3);
                string out3;
                int ec3 = RunInstallerScript(Updates.BuildInstallerScript(target3, staged3, crashHash, "v99.0.0", releaseUrl, 999999, null), out out3);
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
                string stageDir4 = Path.Combine(root, "Lumos-update-case4");
                Directory.CreateDirectory(stageDir4);
                string staged4 = Path.Combine(stageDir4, "Lumos.exe");
                File.Copy(newBin, staged4);
                int ec4;
                string out4;
                using (var locker = new FileStream(target4, FileMode.Open, FileAccess.Read, FileShare.Read))
                    ec4 = RunInstallerScript(Updates.BuildInstallerScript(target4, staged4, newHash, "v99.0.0", releaseUrl, 999999, null), out out4);
                string log4 = WaitForLog(dir4, "old:");
                bool ok4 = ec4 != 0 && Sha256File(target4) == oldHash && out4.Contains("Update failed:") && out4.Contains(releaseUrl) && log4.Contains("old:");
                if (!ok4) Console.WriteLine("  CASE4 ec=" + ec4 + " log=[" + log4.Trim() + "] out=[" + out4.Replace("\r", " ").Replace("\n", " | ") + "]");
                Check(ok4, "E2E locked target keeps old exe, prints error + releases URL, and restarts old exe");

                // 5. Missing/unwritable destination folder -> fails cleanly with plain English message + releases URL
                string missingTarget = Path.Combine(root, "missing-folder", "Lumos.exe");
                string stageDir5 = Path.Combine(root, "Lumos-update-case5");
                Directory.CreateDirectory(stageDir5);
                string staged5 = Path.Combine(stageDir5, "Lumos.exe");
                File.Copy(newBin, staged5);
                string out5;
                int ec5 = RunInstallerScript(Updates.BuildInstallerScript(missingTarget, staged5, newHash, "v99.0.0", releaseUrl, 999999, null), out out5);
                Check(ec5 != 0 && !File.Exists(missingTarget) && out5.Contains("does not exist") && out5.Contains(releaseUrl),
                    "E2E missing install folder fails cleanly with plain English message and releases URL");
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
