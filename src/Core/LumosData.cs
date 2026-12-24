using System;
using System.Collections.Generic;
using System.IO;

namespace Prism
{
    static class LumosData
    {
        // Only the desktop build opts into the real profile. Standalone tools
        // (including DetectCheck) and test builds get a fresh root per process.
#if LUMOS_DESKTOP
        public static readonly bool IsTest = Array.IndexOf(Environment.GetCommandLineArgs(), "--test-profile") >= 0;
#else
        public static readonly bool IsTest = true;
#endif
        public static readonly string AppData = IsTest
            ? Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "test-data", Guid.NewGuid().ToString("N"))
            : Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        public static readonly string Folder = Path.Combine(AppData, "Lumos");

        // Warnings captured during migration, logged only after the folder move completes.
        internal static List<string> MigrationWarnings = new List<string>();
        internal static string MigrationTokenError;

        static bool IsReparse(string path)
        {
            return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
        }

        public static bool MigrateFromPrism()
        {
            return MigrateFromPrism(AppData);
        }

        internal static bool MigrateFromPrism(string appData)
        {
            var warnings = new List<string>();
            string tokenError = null;
            bool migrated = false;
            try
            {
                migrated = UserFiles.Run(delegate
                {
                    string destination = Path.Combine(appData, "Lumos");
                    string legacy = Path.Combine(appData, "Prism");
                    if (Directory.Exists(destination) || !Directory.Exists(legacy)) return false;
                    if (IsReparse(legacy))
                    {
                        warnings.Add("Skipped Prism migration because the legacy folder is a linked path.");
                        return false;
                    }

                    // Publish the new folder only after the copy is complete. A failed copy leaves
                    // the old folder intact and the next launch can retry the migration.
                    // Old logs stay in the Prism folder and are never copied.
                    string staging = destination + ".migration-" + Guid.NewGuid().ToString("N");
                    Directory.CreateDirectory(staging);
                    try
                    {
                        CopySettings(legacy, staging, warnings);
                        CopyIfPresent(legacy, staging, "devices.user.json", warnings);
                        Directory.Move(staging, destination);
                        return true;
                    }
                    catch
                    {
                        try { if (Directory.Exists(staging)) Directory.Delete(staging, true); } catch { }
                        throw;
                    }
                });
            }
            catch (UserTokenException ex)
            {
                // Do not block startup for every user if de-elevation token setup fails;
                // Settings.Load will also fail closed and run with defaults without saving.
                tokenError = ex.Message;
                migrated = false;
            }
            MigrationTokenError = tokenError;
            MigrationWarnings = warnings;
            return migrated;
        }

        static void CopySettings(string legacy, string staging, List<string> warnings)
        {
            string ini = Path.Combine(legacy, "settings.ini");
            try
            {
                if (!File.Exists(ini)) return;
                if (IsReparse(ini))
                {
                    warnings.Add("Skipped legacy settings.ini because it is a linked file.");
                    return;
                }
                var lines = new List<string>(File.ReadAllLines(ini));
                // Strip legacy code-plugin opt-in entries during migration; external plugins are no longer supported.
                lines.RemoveAll(delegate(string line)
                {
                    int eq = line.IndexOf('=');
                    return eq >= 0 && line.Substring(0, eq).Trim() == "plugins";
                });
                File.WriteAllLines(Path.Combine(staging, "settings.ini"), lines);
            }
            catch (Exception ex)
            {
                warnings.Add("Skipped legacy settings.ini: " + ex.Message);
            }
        }

        static void CopyIfPresent(string source, string destination, string name, List<string> warnings)
        {
            string src = Path.Combine(source, name);
            try
            {
                if (!File.Exists(src)) return;
                if (IsReparse(src))
                {
                    warnings.Add("Skipped legacy " + name + " because it is a linked file.");
                    return;
                }
                File.Copy(src, Path.Combine(destination, name));
            }
            catch (Exception ex)
            {
                warnings.Add("Skipped legacy " + name + ": " + ex.Message);
            }
        }
    }
}
