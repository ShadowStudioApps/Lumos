using System;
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

        public static bool MigrateFromPrism()
        {
            string appData = AppData;
            string destination = Path.Combine(appData, "Lumos");
            string legacy = Path.Combine(appData, "Prism");
            if (Directory.Exists(destination) || !Directory.Exists(legacy)) return false;

            // Publish the new folder only after the copy is complete. A failed copy leaves
            // the old folder intact and the next launch can retry the migration.
            string staging = destination + ".migration-" + Guid.NewGuid().ToString("N");
            Directory.CreateDirectory(staging);
            // Only an explicit choice in Lumos can authorize administrator-level DLLs.
            string ini = Path.Combine(legacy, "settings.ini");
            if (File.Exists(ini))
            {
                var lines = new System.Collections.Generic.List<string>(File.ReadAllLines(ini));
                lines.RemoveAll(delegate(string line)
                {
                    int eq = line.IndexOf('=');
                    return eq >= 0 && line.Substring(0, eq).Trim() == "plugins";
                });
                lines.Add("plugins=0");
                File.WriteAllLines(Path.Combine(staging, "settings.ini"), lines);
            }
            CopyIfPresent(legacy, staging, "devices.user.json");
            string logs = Path.Combine(legacy, "logs");
            if (Directory.Exists(logs)) CopyFolder(logs, Path.Combine(staging, "logs"));
            Directory.Move(staging, destination);
            return true;
        }

        static void CopyIfPresent(string source, string destination, string name)
        {
            try { File.Copy(Path.Combine(source, name), Path.Combine(destination, name)); }
            catch (FileNotFoundException) { }
        }

        static void CopyFolder(string source, string destination)
        {
            Directory.CreateDirectory(destination);
            foreach (string file in Directory.GetFiles(source))
                File.Copy(file, Path.Combine(destination, Path.GetFileName(file)));
            foreach (string folder in Directory.GetDirectories(source))
                CopyFolder(folder, Path.Combine(destination, Path.GetFileName(folder)));
        }
    }
}
