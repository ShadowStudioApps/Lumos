using System;
using System.IO;
using System.Reflection;

namespace Prism
{
    // Files that are built into Lumos.exe so it can run on its own: devices.json and the PawnIO
    // SMBus module. A file of the same name next to Lumos.exe always wins, so users can still
    // edit devices.json or replace the module.
    public static class Embedded
    {
        public static byte[] Read(string name)
        {
            try
            {
                using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream("Lumos." + name))
                {
                    if (s == null) return null;
                    using (var memory = new MemoryStream())
                    {
                        s.CopyTo(memory);
                        return memory.ToArray();
                    }
                }
            }
            catch { return null; }
        }

        // The file next to Lumos.exe if there is one, otherwise the built-in copy written once to
        // the Lumos data folder. Returns null when neither exists.
        public static string PathFor(string name)
        {
            string beside = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, name);
            if (File.Exists(beside)) return beside;
            byte[] data = Read(name);
            if (data == null) return null;
            string copy = Path.Combine(LumosData.Folder, name);
            try
            {
                if (!File.Exists(copy) || new FileInfo(copy).Length != data.Length || !SameBytes(File.ReadAllBytes(copy), data))
                {
                    Directory.CreateDirectory(LumosData.Folder);
                    File.WriteAllBytes(copy, data);
                }
                return copy;
            }
            catch { return null; }
        }

        static bool SameBytes(byte[] a, byte[] b)
        {
            if (a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
            return true;
        }
    }
}
