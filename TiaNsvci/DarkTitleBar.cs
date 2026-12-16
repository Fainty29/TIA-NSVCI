using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace TiaNsvci
{
    // Makes the Windows title bar dark (Windows 10 1809+ / Windows 11).
    // WPF doesn't theme the title bar itself - it's drawn by Windows - so we
    // ask the Desktop Window Manager (DWM) to use the dark mode attribute.
    public static class DarkTitleBar
    {
        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(
            IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        // Attribute id for "use dark mode title bar".
        // 20 works on Windows 10 1903+ and Windows 11; 19 on early 1809.
        private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
        private const int DWMWA_USE_IMMERSIVE_DARK_MODE_OLD = 19;

        // Apply to a WPF window. Call after the window has a handle
        // (e.g. in its SourceInitialized event or after Show).
        public static void Apply(Window window)
        {
            Apply(window, true);
        }

        // Apply with explicit dark/light choice.
        public static void Apply(Window window, bool dark)
        {
            try
            {
                IntPtr hwnd = new WindowInteropHelper(window).Handle;
                if (hwnd == IntPtr.Zero) return;

                int useDark = dark ? 1 : 0;

                int result = DwmSetWindowAttribute(hwnd,
                    DWMWA_USE_IMMERSIVE_DARK_MODE, ref useDark, sizeof(int));

                if (result != 0)
                {
                    DwmSetWindowAttribute(hwnd,
                        DWMWA_USE_IMMERSIVE_DARK_MODE_OLD, ref useDark, sizeof(int));
                }
            }
            catch
            {
                // Older Windows or API missing - keep the default title bar.
            }
        }
    }
}