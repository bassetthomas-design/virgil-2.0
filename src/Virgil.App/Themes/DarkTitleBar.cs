using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace Virgil.App.Themes;

public static class DarkTitleBar
{
    public static bool TryApply(IntPtr hwnd, Func<IntPtr, int, int> setAttribute)
    {
        if (hwnd == IntPtr.Zero)
            return false;

        try
        {
            return setAttribute(hwnd, 20) >= 0 || setAttribute(hwnd, 19) >= 0;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException
            or BadImageFormatException or ExternalException)
        {
            return false;
        }
    }

    public static void Apply(Window window)
    {
        TryApply(new WindowInteropHelper(window).Handle, SetDarkMode);
    }

    private static int SetDarkMode(IntPtr hwnd, int attribute)
    {
        int enabled = 1;
        return DwmSetWindowAttribute(hwnd, attribute, ref enabled, sizeof(int));
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int pvAttribute, int cbAttribute);
}
