using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace GeminiLiveWidget.Services;

/// <summary>
/// Win32 DWM and Display Affinity helpers (exclude widget from screen capture, Windows 11 Acrylic backdrop).
/// </summary>
public static class WindowEffectsService
{
    private const uint WdaNone = 0x00000000;
    private const uint WdaExcludeFromCapture = 0x00000011;
    private const int DwmwaSystemBackdropType = 38;
    private const int DwmsbtTransientWindow = 3; // Acrylic

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowDisplayAffinity(IntPtr hWnd, uint dwAffinity);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    public static void ApplyDisplayAffinity(Window window, bool excludeFromCapture)
    {
        try
        {
            var hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd != IntPtr.Zero)
            {
                SetWindowDisplayAffinity(hwnd, excludeFromCapture ? WdaExcludeFromCapture : WdaNone);
            }
        }
        catch
        {
            // Ignore on unsupported Windows builds
        }
    }

    /// <summary>
    /// True when Windows "app mode" is Light (HKCU\...\Themes\Personalize\AppsUseLightTheme == 1).
    /// Returns false (Dark) if the value is missing or cannot be read.
    /// </summary>
    public static bool IsWindowsLightTheme()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is int value && value == 1;
        }
        catch
        {
            return false;
        }
    }

    public static void ApplyAcrylicBackdrop(Window window, bool enabled)
    {
        if (!enabled) return;
        try
        {
            var hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd != IntPtr.Zero)
            {
                var backdrop = DwmsbtTransientWindow;
                _ = DwmSetWindowAttribute(hwnd, DwmwaSystemBackdropType, ref backdrop, sizeof(int));
            }
        }
        catch
        {
            // Ignore on Windows 10 / unsupported builds
        }
    }
}
