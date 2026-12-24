using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace Prism
{
    sealed class ReleaseInfo
    {
        public readonly string Tag;
        public readonly string AssetUrl;
        public readonly string Sha256;
        public readonly long Size;
        public readonly string PageUrl;
        public readonly string InstallProblem;

        public bool CanInstall { get { return AssetUrl != null && Sha256 != null && InstallProblem == null; } }

        public ReleaseInfo(string tag, string assetUrl, string sha256, long size, string pageUrl, string installProblem)
        {
            Tag = tag;
            AssetUrl = assetUrl;
            Sha256 = sha256;
            Size = size;
            PageUrl = pageUrl;
            InstallProblem = installProblem;
        }
    }

    static class Updates
    {
        const string Endpoint = "https://api.github.com/repos/ShadowStudioApps/Lumos/releases";
        const string ReleaseDownloadPrefix = "/ShadowStudioApps/Lumos/releases/download/";
        internal const string AssetName = "Lumos.exe";
        internal const long MaxAssetBytes = 64L * 1024 * 1024;
        const int MaxRedirects = 5;
        const int Limit = 4 * 1024 * 1024;

        static readonly Regex Tag = new Regex(
            @"\Av?([0-9]+)\.([0-9]+)\.([0-9]+)(?:-([0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*))?(?:\+[0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*)?\z");
        static readonly Regex Sha256Hex = new Regex(@"\A[0-9a-fA-F]{64}\z");

        static readonly HashSet<string> AllowedDownloadHosts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "github.com",
            "objects.githubusercontent.com",
            "release-assets.githubusercontent.com",
            "github-releases.githubusercontent.com",
        };

        static bool Numeric(string part)
        {
            foreach (char c in part) if (c < '0' || c > '9') return false;
            return true;
        }

        // Numeric identifiers have no leading zeroes. Comparing length first
        // avoids integer overflow even for very large version components.
        static string[] Parts(string tag)
        {
            if (string.IsNullOrEmpty(tag) || tag.Length > 256) return null;
            var match = Tag.Match(tag);
            if (!match.Success) return null;
            var parts = new List<string> { match.Groups[1].Value, match.Groups[2].Value, match.Groups[3].Value };
            if (match.Groups[4].Success) parts.AddRange(match.Groups[4].Value.Split('.'));
            foreach (string part in parts)
                if (part.Length > 1 && part[0] == '0' && Numeric(part)) return null;
            return parts.ToArray();
        }

        internal static int Compare(string left, string right)
        {
            var a = Parts(left);
            var b = Parts(right);
            if (a == null || b == null) throw new FormatException("Invalid release version.");
            for (int i = 0; i < Math.Min(a.Length, b.Length); i++)
            {
                if (a[i] == b[i]) continue;
                bool x = Numeric(a[i]), y = Numeric(b[i]);
                if (x != y) return x ? -1 : 1;
                if (x && a[i].Length != b[i].Length) return a[i].Length.CompareTo(b[i].Length);
                return string.CompareOrdinal(a[i], b[i]);
            }
            // A final release outranks any prerelease of the same version.
            if (a.Length == 3 || b.Length == 3) return b.Length.CompareTo(a.Length);
            return a.Length.CompareTo(b.Length);
        }

        internal static string ReleasePageUrl(string tag)
        {
            return WebLinks.Repo + "/releases/tag/" + Uri.EscapeDataString(tag ?? "");
        }

        internal static string ParseDigest(string digest)
        {
            if (string.IsNullOrEmpty(digest)) return null;
            const string prefix = "sha256:";
            if (!digest.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return null;
            string hex = digest.Substring(prefix.Length);
            if (!Sha256Hex.IsMatch(hex)) return null;
            return hex.ToLowerInvariant();
        }

        internal static bool IsAllowedDownloadHost(string host)
        {
            return !string.IsNullOrEmpty(host) && AllowedDownloadHosts.Contains(host);
        }

        internal static Uri ValidateDownloadUri(string url, bool requireRepoPath)
        {
            Uri uri;
            if (!Uri.TryCreate(url, UriKind.Absolute, out uri)
                || uri.Scheme != Uri.UriSchemeHttps
                || !uri.IsWellFormedOriginalString()
                || uri.UserInfo.Length != 0
                || !uri.IsDefaultPort)
                throw new InvalidDataException("Download link is not a valid HTTPS URL.");

            if (!IsAllowedDownloadHost(uri.Host))
                throw new InvalidDataException("Download host is not allowed: " + uri.Host);

            if (requireRepoPath || string.Equals(uri.Host, "github.com", StringComparison.OrdinalIgnoreCase))
            {
                string path = uri.AbsolutePath;
                if (!path.StartsWith(ReleaseDownloadPrefix, StringComparison.OrdinalIgnoreCase)
                    || !path.EndsWith("/" + AssetName, StringComparison.Ordinal)
                    || url.IndexOf("..", StringComparison.Ordinal) >= 0
                    || url.IndexOf("%2e", StringComparison.OrdinalIgnoreCase) >= 0)
                    throw new InvalidDataException("Download link is not a Lumos.exe release asset from ShadowStudioApps/Lumos.");
            }
            return uri;
        }

        internal static bool HashesEqual(string left, string right)
        {
            if (left == null || right == null || left.Length != right.Length) return false;
            int diff = 0;
            for (int i = 0; i < left.Length; i++)
                diff |= char.ToLowerInvariant(left[i]) ^ char.ToLowerInvariant(right[i]);
            return diff == 0;
        }

        static bool TryReadLong(object value, out long result)
        {
            result = 0;
            if (value is int) { result = (int)value; return true; }
            if (value is long) { result = (long)value; return true; }
            if (value is decimal)
            {
                decimal d = (decimal)value;
                if (d == Math.Truncate(d) && d >= 0 && d <= long.MaxValue) { result = (long)d; return true; }
            }
            return false;
        }

        static ReleaseInfo ParseRelease(Dictionary<string, object> release, string tag)
        {
            string pageUrl = ReleasePageUrl(tag);
            object assetsObj;
            var assets = release.TryGetValue("assets", out assetsObj) ? assetsObj as object[] : null;
            if (assets == null)
                return new ReleaseInfo(tag, null, null, 0, pageUrl, "This release does not list any downloadable files.");

            Dictionary<string, object> match = null;
            foreach (var item in assets)
            {
                var asset = item as Dictionary<string, object>;
                object nameObj;
                if (asset == null || !asset.TryGetValue("name", out nameObj)) continue;
                if (string.Equals(nameObj as string, AssetName, StringComparison.Ordinal))
                {
                    if (match != null)
                        return new ReleaseInfo(tag, null, null, 0, pageUrl, "This release contains more than one Lumos.exe file.");
                    match = asset;
                }
            }
            if (match == null)
                return new ReleaseInfo(tag, null, null, 0, pageUrl, "This release does not include Lumos.exe.");

            object urlObj;
            string url = match.TryGetValue("browser_download_url", out urlObj) ? urlObj as string : null;
            try { ValidateDownloadUri(url, true); }
            catch (InvalidDataException ex) { return new ReleaseInfo(tag, null, null, 0, pageUrl, ex.Message); }

            long size = 0;
            object sizeObj;
            if (match.TryGetValue("size", out sizeObj) && sizeObj != null)
            {
                if (!TryReadLong(sizeObj, out size) || size <= 0 || size > MaxAssetBytes)
                    return new ReleaseInfo(tag, null, null, 0, pageUrl, "The Lumos.exe file size is invalid or exceeds the safety limit.");
            }

            object digestObj;
            string sha256 = match.TryGetValue("digest", out digestObj) ? ParseDigest(digestObj as string) : null;
            if (sha256 == null)
                return new ReleaseInfo(tag, null, null, size, pageUrl, "This release does not include a valid SHA-256 digest for Lumos.exe.");

            return new ReleaseInfo(tag, url, sha256, size, pageUrl, null);
        }

        static Dictionary<string, object> FindBestRelease(string json, out string bestTag)
        {
            var releases = new JavaScriptSerializer { MaxJsonLength = Limit }.DeserializeObject(json) as object[];
            if (releases == null) throw new InvalidDataException("Unexpected GitHub response.");
            bestTag = null;
            Dictionary<string, object> bestRelease = null;
            foreach (var item in releases)
            {
                var release = item as Dictionary<string, object>;
                object draft, value;
                if (release == null || !release.TryGetValue("draft", out draft) || !false.Equals(draft)
                    || !release.TryGetValue("tag_name", out value)) continue;
                string tag = value as string;
                if (Parts(tag) != null && (bestTag == null || Compare(tag, bestTag) > 0))
                {
                    bestTag = tag;
                    bestRelease = release;
                }
            }
            if (bestTag == null) throw new InvalidDataException("No published Lumos versions found.");
            return bestRelease;
        }

        internal static string Latest(string json)
        {
            string best;
            FindBestRelease(json, out best);
            return Compare(best, AppVersion.Display) > 0 ? best : null;
        }

        internal static ReleaseInfo LatestRelease(string json)
        {
            return LatestRelease(json, AppVersion.Display);
        }

        internal static ReleaseInfo LatestRelease(string json, string currentVersion)
        {
            string best;
            var release = FindBestRelease(json, out best);
            if (Compare(best, currentVersion) <= 0) return null;
            return ParseRelease(release, best);
        }

        internal static bool Due(Settings settings, long now)
        {
            return settings.AutoUpdates && now - settings.LastUpdateCheckUtcTicks >= TimeSpan.TicksPerDay;
        }

        internal static bool ShouldNotify(Settings settings, string tag)
        {
            return settings.AutoUpdates && !string.IsNullOrEmpty(tag)
                && !string.Equals(settings.SkippedUpdateTag, tag, StringComparison.OrdinalIgnoreCase);
        }

        public static async Task<string> CheckAsync()
        {
            ReleaseInfo info = await CheckReleaseAsync().ConfigureAwait(false);
            return info == null ? null : info.Tag;
        }

        public static async Task<ReleaseInfo> CheckReleaseAsync()
        {
            // HttpWebRequest captures the protocol at creation. GitHub needs TLS 1.2 alone.
            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
            var request = (HttpWebRequest)WebRequest.Create(Endpoint);
            request.UserAgent = "Lumos";
            request.AllowAutoRedirect = false;
            request.Timeout = request.ReadWriteTimeout = 10000;
            var check = Task.Run(delegate
            {
                using (var response = (HttpWebResponse)request.GetResponse())
                using (var reader = new StreamReader(response.GetResponseStream()))
                {
                    if (response.StatusCode != HttpStatusCode.OK) throw new IOException("Unexpected GitHub status: " + response.StatusCode);
                    var text = new StringBuilder();
                    var buffer = new char[8192];
                    int count;
                    while ((count = reader.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        if (text.Length + count > Limit) throw new InvalidDataException("GitHub response too large.");
                        text.Append(buffer, 0, count);
                    }
                    return LatestRelease(text.ToString());
                }
            });
            if (await Task.WhenAny(check, Task.Delay(12000)).ConfigureAwait(false) != check)
            {
                request.Abort();
                ObserveTimeout(check);
                throw new TimeoutException("GitHub did not respond in time.");
            }
            return await check.ConfigureAwait(false);
        }

        static bool IsRedirect(HttpStatusCode code)
        {
            int c = (int)code;
            return c == 301 || c == 302 || c == 303 || c == 307 || c == 308;
        }

        public static async Task<string> DownloadAsync(ReleaseInfo info, Action<long, long> onProgress, CancellationToken cancel)
        {
            if (info == null) throw new ArgumentNullException("info");
            if (!info.CanInstall)
                throw new InvalidOperationException(info.InstallProblem ?? "This release cannot be installed automatically.");

            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
            string stageDir = Path.Combine(Path.GetTempPath(), "Lumos-update-" + Guid.NewGuid().ToString("N"));
            string stagedPath = Path.Combine(stageDir, AssetName);
            UserFiles.Run(delegate { Directory.CreateDirectory(stageDir); });
            bool success = false;
            try
            {
                string actualHash = await Task.Run(delegate
                {
                    Uri current = ValidateDownloadUri(info.AssetUrl, true);
                    for (int hop = 0; hop <= MaxRedirects; hop++)
                    {
                        cancel.ThrowIfCancellationRequested();
                        var request = (HttpWebRequest)WebRequest.Create(current);
                        request.UserAgent = "Lumos";
                        request.AllowAutoRedirect = false;
                        request.Timeout = request.ReadWriteTimeout = 30000;
                        using (cancel.Register(delegate { try { request.Abort(); } catch { } }))
                        using (var response = (HttpWebResponse)request.GetResponse())
                        {
                            if (IsRedirect(response.StatusCode))
                            {
                                if (hop == MaxRedirects)
                                    throw new InvalidDataException("Too many redirects while downloading update.");
                                string location = response.Headers["Location"];
                                current = ValidateDownloadUri(location, false);
                                continue;
                            }
                            if (response.StatusCode != HttpStatusCode.OK)
                                throw new IOException("Unexpected download status: " + response.StatusCode);

                            long contentLen = response.ContentLength;
                            if (contentLen > MaxAssetBytes)
                                throw new InvalidDataException("Update file exceeds the safety size limit.");
                            if (info.Size > 0 && contentLen > 0 && contentLen != info.Size)
                                throw new InvalidDataException("Update file size does not match GitHub metadata.");
                            long expectedTotal = info.Size > 0 ? info.Size : contentLen;

                            // Open the staging file under the de-elevated user token; the open handle
                            // may safely receive downloaded bytes after the impersonation scope ends.
                            using (var stream = response.GetResponseStream())
                            using (var file = UserFiles.Run(delegate
                            {
                                return new FileStream(stagedPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                            }))
                            using (var sha = SHA256.Create())
                            {
                                var buffer = new byte[81920];
                                long received = 0;
                                int read;
                                while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
                                {
                                    cancel.ThrowIfCancellationRequested();
                                    received += read;
                                    if (received > MaxAssetBytes || (info.Size > 0 && received > info.Size))
                                        throw new InvalidDataException("Update file exceeds the expected size.");
                                    file.Write(buffer, 0, read);
                                    sha.TransformBlock(buffer, 0, read, null, 0);
                                    if (onProgress != null) onProgress(received, expectedTotal);
                                }
                                if (received <= 0)
                                    throw new InvalidDataException("Downloaded update file is empty.");
                                if (info.Size > 0 && received != info.Size)
                                    throw new InvalidDataException("Downloaded update file is incomplete.");
                                sha.TransformFinalBlock(buffer, 0, 0);
                                return BitConverter.ToString(sha.Hash).Replace("-", "").ToLowerInvariant();
                            }
                        }
                    }
                    throw new InvalidDataException("Could not download update.");
                }, cancel).ConfigureAwait(false);

                if (!HashesEqual(actualHash, info.Sha256))
                    throw new InvalidDataException("Downloaded file failed SHA-256 verification. Nothing was installed.");

                success = true;
                return stagedPath;
            }
            finally
            {
                if (!success) CleanupStage(stagedPath);
            }
        }

        internal static void CleanupStage(string stagedPath)
        {
            try
            {
                UserFiles.Run(delegate
                {
                    if (!string.IsNullOrEmpty(stagedPath) && File.Exists(stagedPath)) File.Delete(stagedPath);
                    string dir = string.IsNullOrEmpty(stagedPath) ? null : Path.GetDirectoryName(stagedPath);
                    if (!string.IsNullOrEmpty(dir)
                        && Path.GetFileName(dir).StartsWith("Lumos-update-", StringComparison.OrdinalIgnoreCase)
                        && Directory.Exists(dir))
                        Directory.Delete(dir, false);
                });
            }
            catch { }
        }

        // Opens the untrusted staged file strictly under the de-elevated user token, copies it
        // into <targetDir>\Lumos.exe.new, verifies SHA-256 on that protected copy, and cleans %TEMP%.
        internal static string CopyStagedToProtected(string stagedExe, string targetExe, string expectedSha256, bool enforceAcl)
        {
            if (string.IsNullOrEmpty(stagedExe)) throw new ArgumentException("Missing staged update path.", "stagedExe");
            if (string.IsNullOrEmpty(targetExe)) throw new ArgumentException("Missing target path.", "targetExe");
            string cleanHash = expectedSha256 == null ? null : expectedSha256.Trim().ToLowerInvariant();
            if (cleanHash == null || !Sha256Hex.IsMatch(cleanHash))
                throw new ArgumentException("Invalid SHA-256 digest.", "expectedSha256");

            string targetDir = Path.GetDirectoryName(targetExe);
            string tmpPath = targetExe + ".new";
            bool keepTmp = false;
            try
            {
                if (!Directory.Exists(targetDir))
                    throw new DirectoryNotFoundException("Install folder does not exist: " + targetDir);
                if (SecureInstall.HasReparsePoint(targetDir))
                    throw new IOException("Refusing linked install folder: " + targetDir);
                if (File.Exists(tmpPath) && SecureInstall.HasReparsePoint(tmpPath))
                    throw new IOException("Refusing linked staging file: " + tmpPath);

                using (var inStream = UserFiles.Run(delegate
                {
                    if (!File.Exists(stagedExe))
                        throw new FileNotFoundException("Downloaded update file is missing.", stagedExe);
                    if (SecureInstall.HasReparsePoint(stagedExe))
                        throw new IOException("Refusing linked staged update file.");
                    return new FileStream(stagedExe, FileMode.Open, FileAccess.Read, FileShare.Read);
                }))
                using (var outStream = new FileStream(tmpPath, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    var buffer = new byte[81920];
                    long copied = 0;
                    int read;
                    while ((read = inStream.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        copied += read;
                        if (copied > MaxAssetBytes)
                            throw new InvalidDataException("Update file exceeds the safety size limit.");
                        outStream.Write(buffer, 0, read);
                    }
                    if (copied <= 0)
                        throw new InvalidDataException("Downloaded update file is empty.");
                }

                string actualHash = SecureInstall.ComputeSha256(tmpPath);
                if (!HashesEqual(actualHash, cleanHash))
                    throw new InvalidDataException("Copied update file failed SHA-256 verification.");

                if (enforceAcl) SecureInstall.ApplyAndVerifyAcl(tmpPath, false);
                keepTmp = true;
                return tmpPath;
            }
            finally
            {
                if (!keepTmp)
                {
                    try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch { }
                }
                CleanupStage(stagedExe);
            }
        }

        internal static string PowerShellPath()
        {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),
                @"WindowsPowerShell\v1.0\powershell.exe");
        }

        internal static string SystemModulesPath()
        {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),
                @"WindowsPowerShell\v1.0\Modules");
        }

        // Restrict PSModulePath to the System32 module directory so no user-writable
        // module can be autoloaded into the elevated updater process.
        internal static void ApplySafeEnvironment(ProcessStartInfo psi)
        {
            psi.EnvironmentVariables["PSModulePath"] = SystemModulesPath();
        }

        // Single-quoted PowerShell literal: double ASCII single quote AND all four Unicode
        // single-quote characters that PowerShell's lexer treats as string delimiters.
        internal static string PsQuote(string value)
        {
            if (value == null) return "''";
            var sb = new StringBuilder(value.Length + 2);
            sb.Append('\'');
            foreach (char c in value)
            {
                if (c == '\'' || c == '\u2018' || c == '\u2019' || c == '\u201A' || c == '\u201B')
                    sb.Append(c).Append(c);
                else
                    sb.Append(c);
            }
            sb.Append('\'');
            return sb.ToString();
        }

        // Windows CommandLineToArgvW quoting for a single argument passed to CreateProcess.
        internal static string WinArgQuote(string arg)
        {
            var sb = new StringBuilder();
            sb.Append('"');
            int backslashes = 0;
            foreach (char c in arg)
            {
                if (c == '\\') backslashes++;
                else if (c == '"')
                {
                    sb.Append('\\', backslashes * 2 + 1);
                    sb.Append('"');
                    backslashes = 0;
                }
                else
                {
                    if (backslashes > 0) sb.Append('\\', backslashes);
                    sb.Append(c);
                    backslashes = 0;
                }
            }
            if (backslashes > 0) sb.Append('\\', backslashes * 2);
            sb.Append('"');
            return sb.ToString();
        }

        // Checks whether applying this release would downgrade a newer installed copy.
        internal static bool CanUpgradeTarget(ReleaseInfo info, string installedExe, out string problem)
        {
            problem = null;
            if (info == null || !info.CanInstall)
            {
                problem = info == null ? "No update is available." : info.InstallProblem;
                return false;
            }
            if (!string.IsNullOrEmpty(installedExe) && File.Exists(installedExe))
            {
                string installedVersion = SecureInstall.ReadProductVersion(installedExe);
                if (!string.IsNullOrEmpty(installedVersion))
                {
                    try
                    {
                        if (Compare(info.Tag, installedVersion) < 0)
                        {
                            problem = "A newer version (" + installedVersion + ") is already installed in "
                                + Path.GetDirectoryName(installedExe) + ". Lumos will not downgrade it.";
                            return false;
                        }
                    }
                    catch { }
                }
            }
            return true;
        }

        // Builds a single-line PowerShell script with zero double quotes and zero newlines.
        // Never writes a script file to disk, never uses -EncodedCommand, and never touches %TEMP%.
        // Always replaces and launches only $target (Program Files\Lumos\Lumos.exe in production).
        internal static string BuildInstallerScript(string targetExe, string expectedSha256,
            string version, string releasePageUrl, int oldPid, string[] launchArgs)
        {
            return BuildInstallerScript(targetExe, expectedSha256, version, releasePageUrl, oldPid, launchArgs, true);
        }

        internal static string BuildInstallerScript(string targetExe, string expectedSha256,
            string version, string releasePageUrl, int oldPid, string[] launchArgs, bool verifyProtectedAcl)
        {
            if (string.IsNullOrEmpty(targetExe)) throw new ArgumentException("Missing target path.", "targetExe");
            string cleanHash = expectedSha256 == null ? null : expectedSha256.Trim().ToLowerInvariant();
            if (cleanHash == null || !Sha256Hex.IsMatch(cleanHash))
                throw new ArgumentException("Invalid SHA-256 digest.", "expectedSha256");
            if (oldPid <= 0) throw new ArgumentOutOfRangeException("oldPid");
            string safeUrl = WebLinks.Validate(releasePageUrl ?? (WebLinks.Repo + "/releases")).AbsoluteUri;

            string argsLiteral = "$null";
            if (launchArgs != null && launchArgs.Length > 0)
            {
                var quoted = new string[launchArgs.Length];
                for (int i = 0; i < launchArgs.Length; i++) quoted[i] = PsQuote(launchArgs[i]);
                argsLiteral = "@(" + string.Join(",", quoted) + ")";
            }

            var sb = new StringBuilder();
            sb.Append("$ErrorActionPreference='Stop'; ");
            sb.Append("try{$host.UI.RawUI.WindowTitle='Lumos Update'}catch{}; ");
            sb.Append("$target=").Append(PsQuote(targetExe)).Append("; ");
            sb.Append("$expected=").Append(PsQuote(cleanHash)).Append("; ");
            sb.Append("$version=").Append(PsQuote(version ?? "")).Append("; ");
            sb.Append("$url=").Append(PsQuote(safeUrl)).Append("; ");
            sb.Append("$oldPid=").Append(oldPid).Append("; ");
            sb.Append("$verifyAcl=").Append(verifyProtectedAcl ? "$true" : "$false").Append("; ");
            sb.Append("$bak=$target+'.bak'; ");
            sb.Append("$tmp=$target+'.new'; ");
            sb.Append("$launchArgs=").Append(argsLiteral).Append("; ");
            sb.Append("$hadInstalled=$false; ");
            sb.Append("$targetSafe=$false; ");
            sb.Append("$movedOld=$false; ");
            sb.Append("$replaced=$false; ");
            sb.Append("$failed=$false; ");
            sb.Append("function Assert-NotLink($p){if((Test-Path -LiteralPath $p) -and (([System.IO.File]::GetAttributes($p) -band [System.IO.FileAttributes]::ReparsePoint) -ne 0)){throw ('Refusing linked path: '+$p)}}; ");
            sb.Append("function Assert-ProtectedAcl($p,$requireProtected){");
            sb.Append("$sec=Get-Acl -LiteralPath $p; ");
            sb.Append("$own=$sec.GetOwner([System.Security.Principal.SecurityIdentifier]).Value; ");
            sb.Append("if($own -ne 'S-1-5-32-544'){throw 'Install path owner is not Administrators.'}; ");
            sb.Append("if($requireProtected -and -not $sec.AreAccessRulesProtected){throw 'Install path permission inheritance is not disabled.'}; ");
            sb.Append("$rx=[int]([System.Security.AccessControl.FileSystemRights]::ReadAndExecute -bor [System.Security.AccessControl.FileSystemRights]::Synchronize); ");
            sb.Append("$reqRx=[int][System.Security.AccessControl.FileSystemRights]::ReadAndExecute; ");
            sb.Append("$full=[int][System.Security.AccessControl.FileSystemRights]::FullControl; ");
            sb.Append("$hasSys=$false;$hasAdm=$false;$hasUsr=$false; ");
            sb.Append("foreach($r in $sec.GetAccessRules($true,$true,[System.Security.Principal.SecurityIdentifier])){");
            sb.Append("$sid=$r.IdentityReference.Value;$rt=[int]$r.FileSystemRights; ");
            sb.Append("if($r.AccessControlType -eq [System.Security.AccessControl.AccessControlType]::Deny){if($sid -in @('S-1-5-18','S-1-5-32-544','S-1-5-32-545')){throw 'Unexpected deny rule on install path.'};continue}; ");
            sb.Append("if($sid -eq 'S-1-5-18'){if(($rt -band $full) -eq $full){$hasSys=$true}}");
            sb.Append("elseif($sid -eq 'S-1-5-32-544'){if(($rt -band $full) -eq $full){$hasAdm=$true}}");
            sb.Append("elseif($sid -eq 'S-1-5-32-545'){if(($rt -band (-bnot $rx)) -ne 0){throw 'Users has unexpected write permissions on install path.'};if(($rt -band $reqRx) -eq $reqRx){$hasUsr=$true}}");
            sb.Append("else{throw ('Unexpected allow rule on install path: '+$sid)}}; ");
            sb.Append("if(-not ($hasSys -and $hasAdm -and $hasUsr)){throw 'Install path is missing required permissions.'}}; ");
            sb.Append("function Start-Lumos($path,$argList){");
            sb.Append("$wd=Split-Path -Parent $path; ");
            sb.Append("if($argList -and $argList.Count -gt 0){return Start-Process -FilePath $path -ArgumentList $argList -WorkingDirectory $wd -PassThru}");
            sb.Append("else{return Start-Process -FilePath $path -WorkingDirectory $wd -PassThru}}; ");
            sb.Append("function Confirm-Started($p){if($null -eq $p){return $false}; Start-Sleep -Milliseconds 1500; return -not $p.HasExited}; ");
            sb.Append("try{");
            sb.Append("Write-Host ('Updating Lumos to '+$version+'...'); ");
            sb.Append("Write-Host 'Waiting for Lumos to close...'; ");
            sb.Append("$old=Get-Process -Id $oldPid -ErrorAction SilentlyContinue; ");
            sb.Append("if($null -ne $old){if(-not $old.WaitForExit(30000)){throw 'Timed out waiting for Lumos to close.'}}; ");
            sb.Append("Write-Host 'Checking protected install folder...'; ");
            sb.Append("$dir=Split-Path -Parent $target; ");
            sb.Append("if(-not (Test-Path -LiteralPath $dir -PathType Container)){throw 'Install folder does not exist.'}; ");
            sb.Append("$hadInstalled=(Test-Path -LiteralPath $target -PathType Leaf); ");
            sb.Append("Assert-NotLink $dir; Assert-NotLink $target; Assert-NotLink $tmp; Assert-NotLink $bak; ");
            sb.Append("if($verifyAcl){Assert-ProtectedAcl $dir $true}; ");
            sb.Append("if($hadInstalled -and $verifyAcl){Assert-ProtectedAcl $target $false}; ");
            sb.Append("$targetSafe=$true; ");
            sb.Append("if(-not (Test-Path -LiteralPath $tmp -PathType Leaf)){throw 'Staged update file in protected folder is missing.'}; ");
            sb.Append("Write-Host 'Verifying update integrity (SHA-256)...'; ");
            sb.Append("$tmpHash=(Get-FileHash -LiteralPath $tmp -Algorithm SHA256).Hash.ToLowerInvariant(); ");
            sb.Append("if($tmpHash -ne $expected){throw 'Staged update file failed SHA-256 verification.'}; ");
            sb.Append("Write-Host 'Backing up previous version...'; ");
            sb.Append("if(Test-Path -LiteralPath $bak){Remove-Item -LiteralPath $bak -Force}; ");
            sb.Append("for($i=0;$i -lt 10;$i++){try{if($hadInstalled -and (Test-Path -LiteralPath $target)){Move-Item -LiteralPath $target -Destination $bak -Force; $movedOld=$true}; break}catch{if($i -eq 9){throw}; Start-Sleep -Milliseconds 500}}; ");
            sb.Append("try{Move-Item -LiteralPath $tmp -Destination $target -Force; $replaced=$true}catch{if($movedOld -and (Test-Path -LiteralPath $bak) -and -not (Test-Path -LiteralPath $target)){Move-Item -LiteralPath $bak -Destination $target -Force; $movedOld=$false}; throw}; ");
            sb.Append("Write-Host 'Starting updated Lumos...'; ");
            sb.Append("$newProc=Start-Lumos $target $launchArgs; ");
            sb.Append("if(-not (Confirm-Started $newProc)){throw 'The new Lumos exited immediately after starting.'}; ");
            sb.Append("Write-Host ('Lumos '+$version+' is installed and running.'); ");
            sb.Append("Start-Sleep -Seconds 2");
            sb.Append("}catch{");
            sb.Append("$failed=$true; ");
            sb.Append("Write-Host ''; ");
            sb.Append("Write-Host ('Update failed: '+$_.Exception.Message); ");
            sb.Append("if(($replaced -or $movedOld) -and (Test-Path -LiteralPath $bak)){");
            sb.Append("Write-Host 'Restoring previous version...'; ");
            sb.Append("try{if(Test-Path -LiteralPath $target){Remove-Item -LiteralPath $target -Force}; Move-Item -LiteralPath $bak -Destination $target -Force; Write-Host 'Previous version restored.'}");
            sb.Append("catch{Write-Host ('Could not restore backup automatically: '+$_.Exception.Message)}}; ");
            sb.Append("if($hadInstalled -and $targetSafe -and (Test-Path -LiteralPath $target)){");
            sb.Append("Write-Host 'Restarting previous Lumos...'; ");
            sb.Append("try{$null=Start-Lumos $target $launchArgs}");
            sb.Append("catch{Write-Host ('Could not restart Lumos: '+$_.Exception.Message)}}");
            sb.Append("elseif($hadInstalled){Write-Host 'Existing installed copy did not pass security checks and was not started. Please reinstall Lumos manually.'}");
            sb.Append("else{Write-Host 'No previous installed copy was found. Please start Lumos manually.'}; ");
            sb.Append("Write-Host ''; ");
            sb.Append("Write-Host ('Releases page: '+$url); ");
            sb.Append("Write-Host 'Press Enter to close this window.'; ");
            sb.Append("try{$null=Read-Host}catch{}");
            sb.Append("}finally{");
            sb.Append("if(Test-Path -LiteralPath $tmp){Remove-Item -LiteralPath $tmp -Force -ErrorAction SilentlyContinue}");
            sb.Append("}; ");
            sb.Append("if($failed){exit 1}");
            return sb.ToString();
        }

        internal static string BuildInstallerArguments(string script)
        {
            return "-NoProfile -Command " + WinArgQuote(script);
        }

        // Always targets <ProgramFiles>\Lumos\Lumos.exe, never the running portable path.
        // Copies the staged file from %TEMP% (opened under UserFiles.Run) into Program Files\Lumos,
        // verifies SHA-256 there, cleans %TEMP%, and launches PowerShell with zero %TEMP% access.
        public static ProcessStartInfo BuildInstallerStartInfo(string stagedExe, ReleaseInfo info,
            int oldPid, string[] launchArgs)
        {
            if (LumosData.IsTest)
                throw new InvalidOperationException("Self-update is disabled in test builds.");
            string problem;
            if (!CanUpgradeTarget(info, SecureInstall.InstalledExePath, out problem))
            {
                CleanupStage(stagedExe);
                throw new InvalidOperationException(problem);
            }

            string protectedDir = SecureInstall.InstalledDir;
            string protectedExe = SecureInstall.InstalledExePath;
            if (!Directory.Exists(protectedDir)) Directory.CreateDirectory(protectedDir);
            SecureInstall.ApplyAndVerifyAcl(protectedDir, true);
            if (File.Exists(protectedExe))
            {
                if (SecureInstall.HasReparsePoint(protectedExe))
                {
                    CleanupStage(stagedExe);
                    throw new IOException("Refusing to overwrite a linked executable: " + protectedExe);
                }
                // Repair owner/DACL on an existing installed copy (e.g. inherited perms after a previous update).
                SecureInstall.ApplyAndVerifyAcl(protectedExe, false);
            }

            CopyStagedToProtected(stagedExe, protectedExe, info.Sha256, true);
            string script = BuildInstallerScript(protectedExe, info.Sha256, info.Tag, info.PageUrl, oldPid, launchArgs, true);
            var psi = new ProcessStartInfo(PowerShellPath(), BuildInstallerArguments(script))
            {
                UseShellExecute = false,
                CreateNoWindow = false,
                WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.System),
            };
            ApplySafeEnvironment(psi);
            return psi;
        }

        public static void LaunchInstaller(string stagedExe, ReleaseInfo info, int oldPid, string[] launchArgs)
        {
            var psi = BuildInstallerStartInfo(stagedExe, info, oldPid, launchArgs);
            using (Process.Start(psi)) { }
        }

        static async void ObserveTimeout(Task check)
        {
            try { await check.ConfigureAwait(false); }
            catch (Exception) { } // Caller already received the timeout.
        }
    }
}
