using System;
using System.Drawing;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;

[assembly: AssemblyTitle("Lumos")]
[assembly: AssemblyProduct("Lumos")]
[assembly: AssemblyDescription("Lumos RGB lighting control")]

namespace Prism
{
    static class LumosIcons
    {
        // The C# compiler uses this resource ID for the group supplied to /win32icon.
        static readonly IntPtr IconResource = new IntPtr(32512);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        static extern IntPtr GetModuleHandle(string moduleName);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern IntPtr LoadImage(IntPtr module, IntPtr name, uint type, int width, int height, uint flags);

        [DllImport("user32.dll")]
        static extern bool DestroyIcon(IntPtr icon);

        public static Icon Load(Size size)
        {
            IntPtr handle = LoadImage(GetModuleHandle(null), IconResource, 1 /* IMAGE_ICON */, size.Width, size.Height, 0);
            if (handle == IntPtr.Zero) return Icon.ExtractAssociatedIcon(Application.ExecutablePath) ?? (Icon)SystemIcons.Application.Clone();
            try
            {
                using (var borrowed = Icon.FromHandle(handle)) return (Icon)borrowed.Clone();
            }
            finally { DestroyIcon(handle); }
        }
    }
}
