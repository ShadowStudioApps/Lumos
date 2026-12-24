using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Xml;

namespace Prism
{
    enum InstalledAction
    {
        None,
        RefreshAndHandoff,
        HandoffOnly,
    }

    sealed class AclRuleSummary
    {
        public readonly SecurityIdentifier Sid;
        public readonly FileSystemRights Rights;
        public readonly AccessControlType Type;

        public AclRuleSummary(SecurityIdentifier sid, FileSystemRights rights, AccessControlType type)
        {
            Sid = sid;
            Rights = rights;
            Type = type;
        }
    }

    sealed class SecureInstallResult
    {
        public readonly string InstalledExe;
        public readonly string InstalledDir;
        public readonly bool CopiedExe;
        public readonly bool ShouldHandoff;
        public readonly int MigratedEffects;
        public readonly List<string> Warnings = new List<string>();

        public SecureInstallResult(string installedExe, bool copiedExe, bool shouldHandoff, int migratedEffects)
        {
            InstalledExe = installedExe;
            InstalledDir = Path.GetDirectoryName(installedExe);
            CopiedExe = copiedExe;
            ShouldHandoff = shouldHandoff;
            MigratedEffects = migratedEffects;
        }
    }

    static class SecureInstall
    {
        public const string TaskName = "Lumos";
        public const string LegacyTaskName = "Prism";
        const int MaxEffectBytes = 64 * 1024;
        const FileSystemRights AllowedUserRights = FileSystemRights.ReadAndExecute | FileSystemRights.Synchronize;

        static readonly SecurityIdentifier SystemSid = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
        static readonly SecurityIdentifier AdminsSid = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
        static readonly SecurityIdentifier UsersSid = new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null);

        static readonly HashSet<string> AllowedExtraFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "LICENSE",
            "LICENSE.txt",
            "LICENSE.md",
            "README",
            "README.txt",
            "README.md",
            "COPYING-PawnIO.Modules",
        };

        public static string InstalledDir
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Lumos"); }
        }

        public static string InstalledExePath
        {
            get { return Path.Combine(InstalledDir, "Lumos.exe"); }
        }

        internal static string SchtasksPath()
        {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "schtasks.exe");
        }

        internal static string NormalizeFullPath(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return null;
            string trimmed = path.Trim();
            if (trimmed.Length >= 2 && trimmed[0] == '"' && trimmed[trimmed.Length - 1] == '"')
                trimmed = trimmed.Substring(1, trimmed.Length - 2).Trim();
            if (string.IsNullOrEmpty(trimmed)) return null;
            try
            {
                if (!Path.IsPathRooted(trimmed)) return null;
                string full = Path.GetFullPath(trimmed);
                string root = Path.GetPathRoot(full);
                if (!string.Equals(full, root, StringComparison.OrdinalIgnoreCase))
                    full = full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                return full;
            }
            catch { return null; }
        }

        internal static bool IsInstalledPath(string candidateExe, string expectedInstalledExe)
        {
            string a = NormalizeFullPath(candidateExe);
            string b = NormalizeFullPath(expectedInstalledExe);
            return a != null && b != null && string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        }

        // Pure Task Scheduler XML parser: disables DTD/external entities and accepts
        // exactly one Exec/Command action.
        internal static string ParseTaskActionCommand(string xml)
        {
            if (string.IsNullOrWhiteSpace(xml)) return null;
            try
            {
                var doc = new XmlDocument { XmlResolver = null };
                var settings = new XmlReaderSettings
                {
                    DtdProcessing = DtdProcessing.Prohibit,
                    XmlResolver = null,
                    MaxCharactersInDocument = 256 * 1024,
                };
                using (var sr = new StringReader(xml))
                using (var reader = XmlReader.Create(sr, settings))
                    doc.Load(reader);

                var execNodes = doc.GetElementsByTagName("Exec");
                if (execNodes == null || execNodes.Count != 1) return null;
                var exec = execNodes[0];
                string command = null;
                foreach (XmlNode child in exec.ChildNodes)
                {
                    if (!string.Equals(child.LocalName, "Command", StringComparison.OrdinalIgnoreCase)) continue;
                    if (command != null) return null;
                    command = child.InnerText;
                }
                return string.IsNullOrWhiteSpace(command) ? null : command.Trim();
            }
            catch { return null; }
        }

        internal static bool IsTaskActionValid(string xml, string expectedInstalledExe)
        {
            string command = ParseTaskActionCommand(xml);
            return command != null && IsInstalledPath(command, expectedInstalledExe);
        }

        // Pure version/hash policy when a copy outside Program Files starts while the
        // autostart task already points to the installed copy. Never downgrades.
        internal static InstalledAction DecideInstalledAction(
            string currentExePath, string expectedInstalledExe,
            string currentVersion, string currentSha256,
            bool installedExists, string installedVersion, string installedSha256)
        {
            if (IsInstalledPath(currentExePath, expectedInstalledExe)) return InstalledAction.None;
            if (!installedExists || string.IsNullOrEmpty(installedSha256) || string.IsNullOrEmpty(installedVersion))
                return InstalledAction.RefreshAndHandoff;

            int cmp;
            try { cmp = Updates.Compare(currentVersion, installedVersion); }
            catch { return InstalledAction.RefreshAndHandoff; }

            if (cmp > 0) return InstalledAction.RefreshAndHandoff;
            if (cmp < 0) return InstalledAction.HandoffOnly;
            return Updates.HashesEqual(currentSha256, installedSha256)
                ? InstalledAction.HandoffOnly
                : InstalledAction.RefreshAndHandoff;
        }

        internal static bool ShouldAllowHandoff(bool targetSecurityOk, InstalledAction action)
        {
            return targetSecurityOk && (action == InstalledAction.RefreshAndHandoff || action == InstalledAction.HandoffOnly);
        }

        // Pure helper reporting the real DeleteTask results instead of assuming removal succeeded.
        internal static string BuildMigrationFailureMessage(
            bool lumosUnsafe, int? lumosDeleteCode,
            bool prismUnsafe, int? prismDeleteCode,
            string errorMessage)
        {
            var sb = new StringBuilder();
            if (lumosUnsafe)
            {
                if (lumosDeleteCode == 0)
                    sb.Append("Removed the unsafe Lumos autostart task");
                else if (lumosDeleteCode.HasValue)
                    sb.Append("Could not remove the unsafe Lumos autostart task (exit code ").Append(lumosDeleteCode.Value).Append(")");
                else
                    sb.Append("Could not remove the unsafe Lumos autostart task");
                sb.Append(" because Lumos could not be secured in Program Files: ").Append(errorMessage);
            }
            else
            {
                sb.Append("Autostart migration failed: ").Append(errorMessage);
            }

            if (prismUnsafe)
            {
                if (prismDeleteCode == 0)
                    sb.Append(" Removed the unsafe legacy Prism autostart task.");
                else if (prismDeleteCode.HasValue)
                    sb.Append(" Could not remove the unsafe legacy Prism autostart task (exit code ").Append(prismDeleteCode.Value).Append(").");
                else
                    sb.Append(" Could not remove the unsafe legacy Prism autostart task.");
            }
            return sb.ToString();
        }

        // Pure ACL evaluator: owner must be Administrators, inheritance disabled,
        // SYSTEM and Administrators FullControl, Users ReadAndExecute only, no other Allow rules,
        // and no Deny rules targeting SYSTEM, Administrators, or Users.
        internal static bool EvaluateSecurity(
            SecurityIdentifier owner, bool areAccessRulesProtected,
            IEnumerable<AclRuleSummary> rules, out string problem)
        {
            if (owner == null || !owner.Equals(AdminsSid))
            {
                problem = "Owner must be BUILTIN\\Administrators.";
                return false;
            }
            if (!areAccessRulesProtected)
            {
                problem = "Permission inheritance must be disabled.";
                return false;
            }
            if (rules == null)
            {
                problem = "Access rules are missing.";
                return false;
            }

            bool hasSystemFull = false;
            bool hasAdminsFull = false;
            bool hasUsersRx = false;

            foreach (var rule in rules)
            {
                if (rule == null || rule.Sid == null)
                {
                    problem = "Invalid access rule.";
                    return false;
                }
                if (rule.Type == AccessControlType.Deny)
                {
                    if (rule.Sid.Equals(SystemSid) || rule.Sid.Equals(AdminsSid) || rule.Sid.Equals(UsersSid))
                    {
                        problem = "Unexpected deny rule for a required account.";
                        return false;
                    }
                    continue;
                }
                if (rule.Type != AccessControlType.Allow) continue;

                if (rule.Sid.Equals(SystemSid))
                {
                    if ((rule.Rights & FileSystemRights.FullControl) == FileSystemRights.FullControl)
                        hasSystemFull = true;
                }
                else if (rule.Sid.Equals(AdminsSid))
                {
                    if ((rule.Rights & FileSystemRights.FullControl) == FileSystemRights.FullControl)
                        hasAdminsFull = true;
                }
                else if (rule.Sid.Equals(UsersSid))
                {
                    if ((rule.Rights & ~AllowedUserRights) != 0)
                    {
                        problem = "Users account has permissions beyond Read & Execute.";
                        return false;
                    }
                    if ((rule.Rights & FileSystemRights.ReadAndExecute) == FileSystemRights.ReadAndExecute)
                        hasUsersRx = true;
                }
                else
                {
                    problem = "Unexpected allow rule for " + rule.Sid.Value + ".";
                    return false;
                }
            }

            if (!hasSystemFull) { problem = "SYSTEM is missing Full Control."; return false; }
            if (!hasAdminsFull) { problem = "Administrators is missing Full Control."; return false; }
            if (!hasUsersRx) { problem = "Users is missing Read & Execute."; return false; }
            problem = null;
            return true;
        }

        internal static bool HasReparsePoint(string path)
        {
            return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
        }

        internal static string ComputeSha256(string path)
        {
            using (var sha = SHA256.Create())
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "").ToLowerInvariant();
        }

        internal static string ReadProductVersion(string exePath)
        {
            try
            {
                var info = FileVersionInfo.GetVersionInfo(exePath);
                if (!string.IsNullOrWhiteSpace(info.ProductVersion)) return info.ProductVersion.Trim();
                if (info.FileMajorPart > 0 || info.FileMinorPart > 0 || info.FileBuildPart > 0)
                    return info.FileMajorPart + "." + info.FileMinorPart + "." + info.FileBuildPart;
                return null;
            }
            catch { return null; }
        }

        static FileSystemSecurity CreateSecureSecurity(bool isDirectory)
        {
            if (isDirectory)
            {
                var ds = new DirectorySecurity();
                ds.SetOwner(AdminsSid);
                ds.SetAccessRuleProtection(true, false);
                const InheritanceFlags inherit = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
                ds.AddAccessRule(new FileSystemAccessRule(SystemSid, FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
                ds.AddAccessRule(new FileSystemAccessRule(AdminsSid, FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
                ds.AddAccessRule(new FileSystemAccessRule(UsersSid, FileSystemRights.ReadAndExecute, inherit, PropagationFlags.None, AccessControlType.Allow));
                return ds;
            }
            else
            {
                var fs = new FileSecurity();
                fs.SetOwner(AdminsSid);
                fs.SetAccessRuleProtection(true, false);
                fs.AddAccessRule(new FileSystemAccessRule(SystemSid, FileSystemRights.FullControl, AccessControlType.Allow));
                fs.AddAccessRule(new FileSystemAccessRule(AdminsSid, FileSystemRights.FullControl, AccessControlType.Allow));
                fs.AddAccessRule(new FileSystemAccessRule(UsersSid, FileSystemRights.ReadAndExecute, AccessControlType.Allow));
                return fs;
            }
        }

        internal static void ApplyAndVerifyAcl(string path, bool isDirectory)
        {
            if (HasReparsePoint(path))
                throw new IOException("Refusing linked path: " + path);

            if (isDirectory)
                Directory.SetAccessControl(path, (DirectorySecurity)CreateSecureSecurity(true));
            else
                File.SetAccessControl(path, (FileSecurity)CreateSecureSecurity(false));

            string problem;
            if (!VerifyAcl(path, isDirectory, out problem))
                throw new UnauthorizedAccessException("Security verification failed for " + path + ": " + problem);
        }

        internal static bool VerifyAcl(string path, bool isDirectory, out string problem)
        {
            FileSystemSecurity sec = isDirectory
                ? (FileSystemSecurity)Directory.GetAccessControl(path, AccessControlSections.Owner | AccessControlSections.Access)
                : File.GetAccessControl(path, AccessControlSections.Owner | AccessControlSections.Access);
            var owner = sec.GetOwner(typeof(SecurityIdentifier)) as SecurityIdentifier;
            var rawRules = sec.GetAccessRules(true, true, typeof(SecurityIdentifier));
            var list = new List<AclRuleSummary>(rawRules.Count);
            foreach (FileSystemAccessRule r in rawRules)
                list.Add(new AclRuleSummary(r.IdentityReference as SecurityIdentifier, r.FileSystemRights, r.AccessControlType));
            return EvaluateSecurity(owner, sec.AreAccessRulesProtected, list, out problem);
        }

        // Copies only allowed documentation/license files beside Lumos.exe. Never copies DLLs,
        // devices.json, PawnIO modules, or subdirectories.
        // Source reads run de-elevated; protected destination writes stay elevated.
        internal static List<string> CopyAllowedExtras(string sourceDir, string targetDir, bool applyAcl)
        {
            var copied = new List<string>();
            if (string.IsNullOrEmpty(sourceDir)) return copied;
            bool srcValid = UserFiles.Run(delegate
            {
                return Directory.Exists(sourceDir) && !HasReparsePoint(sourceDir);
            });
            if (!srcValid) return copied;
            foreach (string name in AllowedExtraFiles)
            {
                string src = Path.Combine(sourceDir, name);
                FileStream inStream = UserFiles.Run(delegate
                {
                    if (!File.Exists(src) || HasReparsePoint(src)) return null;
                    return new FileStream(src, FileMode.Open, FileAccess.Read, FileShare.Read);
                });
                if (inStream == null) continue;
                string dst = Path.Combine(targetDir, name);
                if (File.Exists(dst) && HasReparsePoint(dst))
                {
                    inStream.Dispose();
                    throw new IOException("Refusing linked destination file: " + dst);
                }
                string tmp = dst + ".install-" + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    using (inStream)
                    using (var outStream = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                        inStream.CopyTo(outStream);
                    if (applyAcl) ApplyAndVerifyAcl(tmp, false);
                    if (File.Exists(dst)) File.Replace(tmp, dst, null);
                    else File.Move(tmp, dst);
                    if (applyAcl) ApplyAndVerifyAcl(dst, false);
                    copied.Add(name);
                }
                finally
                {
                    try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
                }
            }
            return copied;
        }

        // Preserves data-only custom effect *.json files from <sourceDir>\effects into the user data
        // effects folder so moving to Program Files does not lose them. Never copies DLLs.
        internal static int PreserveCustomEffects(string sourceDir, string userEffectsDir)
        {
            if (string.IsNullOrEmpty(sourceDir) || string.IsNullOrEmpty(userEffectsDir)) return 0;
            string srcEffects = Path.Combine(sourceDir, "effects");
            string[] files;
            try
            {
                files = UserFiles.Run(delegate
                {
                    if (!Directory.Exists(srcEffects) || HasReparsePoint(srcEffects)) return null;
                    return Directory.GetFiles(srcEffects, "*.json", SearchOption.TopDirectoryOnly);
                });
            }
            catch { return 0; }
            if (files == null || files.Length == 0) return 0;

            Array.Sort(files, StringComparer.OrdinalIgnoreCase);
            var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "static", LibraryEffects.RetiredGalaxyId };
            foreach (var lib in LibraryEffects.Defaults()) ids.Add(lib.Id);

            if (Directory.Exists(userEffectsDir))
            {
                try
                {
                    UserFiles.Run(delegate
                    {
                        if (!Directory.Exists(userEffectsDir) || HasReparsePoint(userEffectsDir)) return;
                        foreach (string existing in Directory.GetFiles(userEffectsDir, "*.json", SearchOption.TopDirectoryOnly))
                        {
                            try
                            {
                                if (HasReparsePoint(existing)) continue;
                                string json = ReadSmallUtf8(existing);
                                var parsed = CustomFiles.Parse(json, ids, existing, false);
                                ids.Add(parsed.Id);
                            }
                            catch { }
                        }
                    });
                }
                catch { }
            }

            int migrated = 0;
            foreach (string path in files)
            {
                try
                {
                    if (!string.Equals(Path.GetExtension(path), ".json", StringComparison.OrdinalIgnoreCase)) continue;
                    string json = UserFiles.Run(delegate
                    {
                        if (HasReparsePoint(path)) return null;
                        return ReadSmallUtf8(path);
                    });
                    if (json == null) continue;
                    var effect = CustomFiles.Parse(json, ids, path, false);
                    bool wrote = UserFiles.Run(delegate
                    {
                        Directory.CreateDirectory(userEffectsDir);
                        if (HasReparsePoint(userEffectsDir)) return false;
                        string dst = Path.Combine(userEffectsDir, effect.Id + ".json");
                        if (File.Exists(dst)) return false;
                        string tmp = dst + "." + Guid.NewGuid().ToString("N") + ".tmp";
                        try
                        {
                            File.WriteAllText(tmp, json, new UTF8Encoding(false, true));
                            File.Move(tmp, dst);
                            return true;
                        }
                        finally
                        {
                            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
                        }
                    });
                    if (!wrote) continue;
                    ids.Add(effect.Id);
                    migrated++;
                }
                catch (Exception ex)
                {
                    Log.Problem("Migrate custom effect " + path, ex.Message);
                }
            }
            return migrated;
        }

        static string ReadSmallUtf8(string path)
        {
            using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                if (file.Length > MaxEffectBytes) throw new InvalidDataException("File exceeds 64 KB.");
                using (var reader = new StreamReader(file, new UTF8Encoding(false, true)))
                    return reader.ReadToEnd();
            }
        }

        // Verifies owner and DACL on both the installed folder and executable, repairing ACLs if needed
        // (for example, after an update leaves inherited permissions on the new exe).
        // Returns false without throwing if either path is missing, linked, or cannot be repaired.
        internal static bool EnsureProtectedInstall(string installedExe, out string problem)
        {
            string exe = NormalizeFullPath(installedExe);
            if (exe == null) { problem = "Invalid installed executable path."; return false; }
            string dir = Path.GetDirectoryName(exe);
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir))
            {
                problem = "Install folder does not exist.";
                return false;
            }
            if (!File.Exists(exe))
            {
                problem = "Installed executable does not exist.";
                return false;
            }
            try
            {
                if (HasReparsePoint(dir)) { problem = "Install folder is a linked path."; return false; }
                if (HasReparsePoint(exe)) { problem = "Installed executable is a linked path."; return false; }

                string aclProblem;
                if (!VerifyAcl(dir, true, out aclProblem))
                    ApplyAndVerifyAcl(dir, true);
                if (!VerifyAcl(exe, false, out aclProblem))
                    ApplyAndVerifyAcl(exe, false);
                problem = null;
                return true;
            }
            catch (Exception ex)
            {
                problem = ex.Message;
                return false;
            }
        }

        // Core install routine with injectable target path and ACL toggle (for isolated tests).
        internal static SecureInstallResult InstallWithDetails(string sourceExe, string targetExe, string userEffectsDir, bool enforceAcl)
        {
            string src = NormalizeFullPath(sourceExe);
            string dst = NormalizeFullPath(targetExe);
            if (src == null || !File.Exists(src))
                throw new FileNotFoundException("Source executable not found.", sourceExe);
            if (dst == null)
                throw new ArgumentException("Invalid destination path.", "targetExe");
            if (HasReparsePoint(src))
                throw new IOException("Refusing to install from a linked executable.");

            string srcDir = Path.GetDirectoryName(src);
            string dstDir = Path.GetDirectoryName(dst);
            if (HasReparsePoint(srcDir))
                throw new IOException("Refusing to install from a linked folder.");

            bool samePath = string.Equals(src, dst, StringComparison.OrdinalIgnoreCase);
            int migrated = samePath ? 0 : PreserveCustomEffects(srcDir, userEffectsDir);

            if (!Directory.Exists(dstDir)) Directory.CreateDirectory(dstDir);
            if (HasReparsePoint(dstDir))
                throw new IOException("Refusing to install into a linked folder: " + dstDir);
            if (enforceAcl) ApplyAndVerifyAcl(dstDir, true);

            var result = new SecureInstallResult(dst, !samePath, !samePath, migrated);

            if (!samePath)
            {
                if (File.Exists(dst) && HasReparsePoint(dst))
                    throw new IOException("Refusing to overwrite a linked executable: " + dst);

                string tmp = dst + ".install-" + Guid.NewGuid().ToString("N") + ".tmp";
                string srcHash;
                try
                {
                    using (var inStream = new FileStream(src, FileMode.Open, FileAccess.Read, FileShare.Read))
                    using (var outStream = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    using (var sha = SHA256.Create())
                    {
                        var buffer = new byte[81920];
                        int read;
                        while ((read = inStream.Read(buffer, 0, buffer.Length)) > 0)
                        {
                            outStream.Write(buffer, 0, read);
                            sha.TransformBlock(buffer, 0, read, null, 0);
                        }
                        sha.TransformFinalBlock(buffer, 0, 0);
                        srcHash = BitConverter.ToString(sha.Hash).Replace("-", "").ToLowerInvariant();
                    }

                    string tmpHash = ComputeSha256(tmp);
                    if (!Updates.HashesEqual(tmpHash, srcHash))
                        throw new IOException("Copied executable failed SHA-256 verification.");

                    if (enforceAcl) ApplyAndVerifyAcl(tmp, false);
                    if (File.Exists(dst)) File.Replace(tmp, dst, null);
                    else File.Move(tmp, dst);
                    if (enforceAcl) ApplyAndVerifyAcl(dst, false);

                    string finalHash = ComputeSha256(dst);
                    if (!Updates.HashesEqual(finalHash, srcHash))
                        throw new IOException("Installed executable failed SHA-256 verification.");
                }
                finally
                {
                    try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
                }

                try { CopyAllowedExtras(srcDir, dstDir, enforceAcl); }
                catch (Exception ex) { result.Warnings.Add("Could not copy readme/license files: " + ex.Message); }
            }
            else if (enforceAcl)
            {
                ApplyAndVerifyAcl(dst, false);
            }

            return result;
        }

        // Policy-aware install with injectable paths/versions: never downgrades a newer installed copy.
        internal static SecureInstallResult InstallWithPolicy(
            string sourceExe, string targetExe, string userEffectsDir, bool enforceAcl,
            string sourceVersion, string installedVersion)
        {
            string src = NormalizeFullPath(sourceExe);
            string dst = NormalizeFullPath(targetExe);
            if (src == null || !File.Exists(src))
                throw new FileNotFoundException("Source executable not found.", sourceExe);
            if (dst == null)
                throw new ArgumentException("Invalid destination path.", "targetExe");
            if (HasReparsePoint(src))
                throw new IOException("Refusing to install from a linked executable.");

            bool samePath = string.Equals(src, dst, StringComparison.OrdinalIgnoreCase);
            bool installedExists = File.Exists(dst);
            string srcHash = ComputeSha256(src);
            string dstHash = installedExists && !HasReparsePoint(dst) ? ComputeSha256(dst) : null;
            string effectiveInstalledVer = installedVersion ?? (installedExists ? ReadProductVersion(dst) : null);

            var action = DecideInstalledAction(src, dst, sourceVersion, srcHash, installedExists, effectiveInstalledVer, dstHash);
            if (action == InstalledAction.RefreshAndHandoff)
                return InstallWithDetails(src, dst, userEffectsDir, enforceAcl);

            // HandoffOnly (installed is newer or identical) or None (already running from installed path):
            // never overwrite/downgrade, only secure the existing folder and executable.
            string dstDir = Path.GetDirectoryName(dst);
            if (HasReparsePoint(dstDir))
                throw new IOException("Refusing to use a linked folder: " + dstDir);
            if (installedExists && HasReparsePoint(dst))
                throw new IOException("Refusing to use a linked executable: " + dst);
            if (enforceAcl)
            {
                string problem;
                if (!EnsureProtectedInstall(dst, out problem))
                    throw new UnauthorizedAccessException("Security verification failed for " + dst + ": " + problem);
            }
            return new SecureInstallResult(dst, false, !samePath, 0);
        }

        static void RequireDesktopBuild()
        {
            if (LumosData.IsTest)
                throw new InvalidOperationException("Autostart installation is disabled in test builds.");
        }

        internal static int RunSchtasks(string args, out string output)
        {
            RequireDesktopBuild();
            var psi = new ProcessStartInfo(SchtasksPath(), args)
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.System),
            };
            using (var p = Process.Start(psi))
            {
                string so = p.StandardOutput.ReadToEnd();
                string se = p.StandardError.ReadToEnd();
                p.WaitForExit(15000);
                output = so + se;
                return p.HasExited ? p.ExitCode : -1;
            }
        }

        public static bool TaskExists(string taskName, out string xml)
        {
            int code = RunSchtasks("/Query /TN " + taskName + " /XML", out xml);
            if (code != 0) { xml = null; return false; }
            return true;
        }

        public static int RegisterTask(string installedExe)
        {
            RequireDesktopBuild();
            if (!IsInstalledPath(installedExe, InstalledExePath))
                throw new InvalidOperationException("Autostart task may only target " + InstalledExePath + ".");
            string user = Environment.UserDomainName + "\\" + Environment.UserName;
            string run = "\\\"" + InstalledExePath + "\\\" --hidden";
            string ignored;
            return RunSchtasks("/Create /F /TN " + TaskName + " /SC ONLOGON /DELAY 0000:10 /RL HIGHEST /IT /RU \"" + user + "\" /TR \"" + run + "\"", out ignored);
        }

        public static int DeleteTask(string taskName)
        {
            string ignored;
            return RunSchtasks("/Delete /F /TN " + taskName, out ignored);
        }

        internal static string StartMenuShortcutPath()
        {
            string programs = Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms);
            return string.IsNullOrEmpty(programs) ? null : Path.Combine(programs, "Lumos.lnk");
        }

        internal static void EnsureStartMenuShortcut(string targetExe)
        {
            if (LumosData.IsTest) return;
            try
            {
                string lnkPath = StartMenuShortcutPath();
                if (string.IsNullOrEmpty(lnkPath) || File.Exists(lnkPath)) return;
                string programs = Path.GetDirectoryName(lnkPath);
                if (!Directory.Exists(programs) || HasReparsePoint(programs)) return;
                var temp = new SecureInstallResult(targetExe, false, false, 0);
                TryCreateStartMenuShortcut(targetExe, temp);
                foreach (string w in temp.Warnings) Log.Warn("Shortcut: " + w);
            }
            catch (Exception ex) { Log.Warn("Could not ensure Start Menu shortcut: " + ex.Message); }
        }

        static void TryCreateStartMenuShortcut(string targetExe, SecureInstallResult result)
        {
            try
            {
                string lnkPath = StartMenuShortcutPath();
                if (string.IsNullOrEmpty(lnkPath)) return;
                string programs = Path.GetDirectoryName(lnkPath);
                if (!Directory.Exists(programs) || HasReparsePoint(programs)) return;
                if (File.Exists(lnkPath) && HasReparsePoint(lnkPath))
                    throw new IOException("Start Menu shortcut path is a link.");

                Type shellType = Type.GetTypeFromProgID("WScript.Shell");
                if (shellType == null) return;
                object shell = Activator.CreateInstance(shellType);
                object shortcut = shellType.InvokeMember("CreateShortcut",
                    System.Reflection.BindingFlags.InvokeMethod, null, shell, new object[] { lnkPath });
                Type scType = shortcut.GetType();
                scType.InvokeMember("TargetPath", System.Reflection.BindingFlags.SetProperty, null, shortcut, new object[] { targetExe });
                scType.InvokeMember("WorkingDirectory", System.Reflection.BindingFlags.SetProperty, null, shortcut, new object[] { Path.GetDirectoryName(targetExe) });
                scType.InvokeMember("IconLocation", System.Reflection.BindingFlags.SetProperty, null, shortcut, new object[] { targetExe + ",0" });
                scType.InvokeMember("Description", System.Reflection.BindingFlags.SetProperty, null, shortcut, new object[] { "Lumos RGB Lighting" });
                scType.InvokeMember("Save", System.Reflection.BindingFlags.InvokeMethod, null, shortcut, null);
            }
            catch (Exception ex)
            {
                result.Warnings.Add("Could not create Start Menu shortcut: " + ex.Message);
            }
        }

        public static SecureInstallResult InstallAndRegister(string sourceExe)
        {
            RequireDesktopBuild();
            string userEffects = Path.Combine(LumosData.Folder, "effects");
            var result = InstallWithPolicy(sourceExe, InstalledExePath, userEffects, true, AppVersion.Display, null);
            int code = RegisterTask(result.InstalledExe);
            if (code != 0)
                throw new InvalidOperationException("schtasks exited with code " + code + ".");
            string verifyXml;
            if (!TaskExists(TaskName, out verifyXml) || !IsTaskActionValid(verifyXml, InstalledExePath))
                throw new InvalidOperationException("Scheduled task verification failed.");
            TryCreateStartMenuShortcut(result.InstalledExe, result);
            return result;
        }

        public static SecureInstallResult RefreshInstalled(string sourceExe)
        {
            RequireDesktopBuild();
            string userEffects = Path.Combine(LumosData.Folder, "effects");
            var result = InstallWithDetails(sourceExe, InstalledExePath, userEffects, true);
            TryCreateStartMenuShortcut(result.InstalledExe, result);
            return result;
        }
    }
}
