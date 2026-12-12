using System;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Prism
{
    // Asks Windows to draw its own parts of the window (scroll bars and the window frame)
    // in the dark theme, so no light system chrome shows around Lumos. Every call is
    // best-effort: on a Windows version that doesn't know a setting, nothing changes.
    static class DarkChrome
    {
        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
        static extern int SetWindowTheme(IntPtr window, string appName, string idList);
        [DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

        const int DWMWA_BORDER_COLOR = 34;

        // Dark scroll bars for a scrolling panel.
        public static void Scrollbars(Control control)
        {
            control.HandleCreated += delegate { ApplyScrollbars(control); };
            if (control.IsHandleCreated) ApplyScrollbars(control);
        }

        // A dark frame for a top-level window, with the border in the Lumos border color.
        // Only the border color is changed, and only once the window is on screen, so Windows
        // never has to recompute the window frame while it is being created.
        public static void Window(Form form)
        {
            form.Shown += delegate { ApplyWindow(form); };
            if (form.Visible && form.IsHandleCreated) ApplyWindow(form);
        }

        static void ApplyScrollbars(Control control)
        {
            try { SetWindowTheme(control.Handle, "DarkMode_Explorer", null); }
            catch { }
        }

        static void ApplyWindow(Form form)
        {
            try
            {
                var c = LumosTheme.Border;
                int border = c.R | (c.G << 8) | (c.B << 16); // COLORREF is 0x00BBGGRR
                DwmSetWindowAttribute(form.Handle, DWMWA_BORDER_COLOR, ref border, sizeof(int));
            }
            catch { }
        }
    }
}
