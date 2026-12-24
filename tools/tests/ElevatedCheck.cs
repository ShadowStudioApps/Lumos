using System;
using System.Diagnostics;
using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;

namespace Prism
{
    // Must be run from an elevated (Administrator) terminal via "build.cmd elevatedcheck".
    // Proves UserFiles.Run blocks junction/hard-link traversal into admin-only files while
    // allowing normal user files and files previously created elevated inside a user folder.
    // Creates only isolated temp directories and cleans up strictly what it created.
    static class ElevatedCheck
    {
        static int failures;

        static void Check(bool ok, string what)
        {
            Console.WriteLine((ok ? "PASS  " : "FAIL  ") + what);
            if (!ok) failures++;
        }

        static void RunCmd(string args)
        {
            string cmd = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "cmd.exe");
            var psi = new ProcessStartInfo(cmd, "/c " + args)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            using (var p = Process.Start(psi))
            {
                string so = p.StandardOutput.ReadToEnd();
                string se = p.StandardError.ReadToEnd();
                p.WaitForExit(15000);
                if (p.ExitCode != 0) throw new InvalidOperationException("cmd failed (" + p.ExitCode + "): " + so + se);
            }
        }

        static SecurityIdentifier CurrentUserSid()
        {
            using (var id = WindowsIdentity.GetCurrent()) return id.User;
        }

        static void ApplyAdminOnlyAcl(string path, bool isDir)
        {
            var sys = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
            var adm = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
            if (isDir)
            {
                var ds = new DirectorySecurity();
                ds.SetOwner(adm);
                ds.SetAccessRuleProtection(true, false);
                var inh = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
                ds.AddAccessRule(new FileSystemAccessRule(sys, FileSystemRights.FullControl, inh, PropagationFlags.None, AccessControlType.Allow));
                ds.AddAccessRule(new FileSystemAccessRule(adm, FileSystemRights.FullControl, inh, PropagationFlags.None, AccessControlType.Allow));
                Directory.SetAccessControl(path, ds);
            }
            else
            {
                var fs = new FileSecurity();
                fs.SetOwner(adm);
                fs.SetAccessRuleProtection(true, false);
                fs.AddAccessRule(new FileSystemAccessRule(sys, FileSystemRights.FullControl, AccessControlType.Allow));
                fs.AddAccessRule(new FileSystemAccessRule(adm, FileSystemRights.FullControl, AccessControlType.Allow));
                File.SetAccessControl(path, fs);
            }
        }

        static void ApplyUserFolderAcl(string dir, SecurityIdentifier userSid)
        {
            var sys = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
            var adm = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
            var ds = new DirectorySecurity();
            ds.SetOwner(userSid);
            ds.SetAccessRuleProtection(true, false);
            var inh = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
            ds.AddAccessRule(new FileSystemAccessRule(sys, FileSystemRights.FullControl, inh, PropagationFlags.None, AccessControlType.Allow));
            ds.AddAccessRule(new FileSystemAccessRule(adm, FileSystemRights.FullControl, inh, PropagationFlags.None, AccessControlType.Allow));
            ds.AddAccessRule(new FileSystemAccessRule(userSid, FileSystemRights.FullControl, inh, PropagationFlags.None, AccessControlType.Allow));
            Directory.SetAccessControl(dir, ds);
        }

        static bool IsDenied(Action action)
        {
            try { action(); return false; }
            catch (UnauthorizedAccessException) { return true; }
        }

        static int Main()
        {
            if (!UserFiles.IsProcessElevated())
            {
                Console.Error.WriteLine("FAIL  elevatedcheck must be run from an Administrator terminal.");
                return 2;
            }

            string root = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "elevated-check-" + Guid.NewGuid().ToString("N"));
            string secretDir = Path.Combine(root, "admin-secret");
            string userDir = Path.Combine(root, "user-folder");
            string junction = Path.Combine(userDir, "link-to-secret");
            string secretFile = Path.Combine(secretDir, "secret.txt");
            string hardlinkFile = Path.Combine(userDir, "hardlink.txt");
            string normalFile = Path.Combine(userDir, "normal.txt");
            string elevatedOwnedFile = Path.Combine(userDir, "elevated-owned.txt");
            string createdByHelper = Path.Combine(userDir, "created-by-helper.txt");
            string controlDeleteFile = Path.Combine(secretDir, "control-delete.txt");
            string controlWriteFile = Path.Combine(junction, "control-write.txt");

            try
            {
                SecurityIdentifier userSid = CurrentUserSid();
                Directory.CreateDirectory(root);
                Directory.CreateDirectory(secretDir);
                ApplyAdminOnlyAcl(secretDir, true);
                File.WriteAllText(secretFile, "ADMIN-ONLY-SECRET");
                ApplyAdminOnlyAcl(secretFile, false);
                File.WriteAllText(controlDeleteFile, "delete-me");
                ApplyAdminOnlyAcl(controlDeleteFile, false);

                Directory.CreateDirectory(userDir);
                ApplyUserFolderAcl(userDir, userSid);

                // File previously created by an elevated process inside the user folder.
                File.WriteAllText(elevatedOwnedFile, "created-elevated");
                // Normal user file.
                UserFiles.Run(delegate { File.WriteAllText(normalFile, "user-ok"); });

                // Plant junction and hard link inside userDir targeting admin-only folder/file.
                RunCmd("mklink /J \"" + junction + "\" \"" + secretDir + "\"");
                RunCmd("mklink /H \"" + hardlinkFile + "\" \"" + secretFile + "\"");

                // Control (WITHOUT UserFiles.Run): must succeed, proving the test catches elevation leaks.
                string ctrlRead = File.ReadAllText(Path.Combine(junction, "secret.txt"));
                File.WriteAllText(controlWriteFile, "elevated-write");
                File.Delete(Path.Combine(junction, "control-delete.txt"));
                string ctrlHardRead = File.ReadAllText(hardlinkFile);
                Check(ctrlRead == "ADMIN-ONLY-SECRET" && ctrlHardRead == "ADMIN-ONLY-SECRET"
                    && File.Exists(controlWriteFile) && !File.Exists(controlDeleteFile),
                    "control without UserFiles.Run succeeds on junction and hard link");
                File.Delete(controlWriteFile);

                // Protected (WITH UserFiles.Run): admin-only targets through junction and hard link MUST be denied.
                Check(IsDenied(delegate { UserFiles.Run(delegate { File.ReadAllText(Path.Combine(junction, "secret.txt")); }); }),
                    "UserFiles.Run denies reading admin-only file through junction");
                Check(IsDenied(delegate { UserFiles.Run(delegate { File.WriteAllText(Path.Combine(junction, "pwn.txt"), "x"); }); }),
                    "UserFiles.Run denies writing admin-only folder through junction");
                Check(IsDenied(delegate { UserFiles.Run(delegate { File.Delete(Path.Combine(junction, "secret.txt")); }); }),
                    "UserFiles.Run denies deleting admin-only file through junction");
                Check(IsDenied(delegate { UserFiles.Run(delegate { File.ReadAllText(hardlinkFile); }); }),
                    "UserFiles.Run denies reading admin-only file through hard link");
                Check(IsDenied(delegate { UserFiles.Run(delegate { File.WriteAllText(hardlinkFile, "x"); }); }),
                    "UserFiles.Run denies writing admin-only file through hard link");
                // Deleting the hard link in the user folder is expected to succeed (FILE_DELETE_CHILD),
                // and must leave the admin-only target file completely untouched.
                try { UserFiles.Run(delegate { File.Delete(hardlinkFile); }); }
                catch (UnauthorizedAccessException) { }
                Check(File.Exists(secretFile) && File.ReadAllText(secretFile) == "ADMIN-ONLY-SECRET",
                    "hard link delete attempt leaves admin-secret\\secret.txt intact and unchanged");

                // Normal user files (including file created previously while elevated) MUST work.
                string norm = UserFiles.Run(delegate { return File.ReadAllText(normalFile); });
                UserFiles.Run(delegate { File.WriteAllText(normalFile, "user-updated"); });
                UserFiles.Run(delegate { File.Delete(normalFile); });
                Check(norm == "user-ok" && !File.Exists(normalFile),
                    "UserFiles.Run reads, writes, and deletes normal user file");

                UserFiles.Run(delegate { File.WriteAllText(createdByHelper, "owned-by-user"); });
                var createdOwner = File.GetAccessControl(createdByHelper, AccessControlSections.Owner).GetOwner(typeof(SecurityIdentifier)) as SecurityIdentifier;
                Check(createdOwner != null && createdOwner.Equals(userSid),
                    "file created inside UserFiles.Run is owned by the user SID");

                string elevText = UserFiles.Run(delegate { return File.ReadAllText(elevatedOwnedFile); });
                UserFiles.Run(delegate { File.WriteAllText(elevatedOwnedFile, "updated-by-helper"); });
                UserFiles.Run(delegate { File.Delete(elevatedOwnedFile); });
                Check(elevText == "created-elevated" && !File.Exists(elevatedOwnedFile),
                    "UserFiles.Run reads, writes, and deletes file previously created elevated in user folder");
            }
            catch (Exception ex)
            {
                Check(false, "unexpected error: " + ex.Message);
            }
            finally
            {
                // Remove ONLY the junction link itself (never recurse through it), then our own temp files/dirs.
                try { if (Directory.Exists(junction)) Directory.Delete(junction, false); } catch { }
                try { if (File.Exists(hardlinkFile)) File.Delete(hardlinkFile); } catch { }
                try { if (Directory.Exists(userDir)) Directory.Delete(userDir, true); } catch { }
                try { if (Directory.Exists(secretDir)) Directory.Delete(secretDir, true); } catch { }
                try { if (Directory.Exists(root)) Directory.Delete(root, false); } catch { }
            }

            Console.WriteLine(failures == 0 ? "ALL PASSED" : failures + " FAILED");
            return failures == 0 ? 0 : 1;
        }
    }
}
