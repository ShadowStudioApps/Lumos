using System.IO;
using System.Reflection;

namespace Prism
{
    // Files built into Lumos.exe so it can run on its own: devices.json and the PawnIO
    // SMBus module. Always read from memory; never extract executable or database files
    // into user-writable AppData folders.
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
    }
}
