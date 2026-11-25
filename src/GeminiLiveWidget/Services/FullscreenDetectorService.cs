using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace GeminiLiveWidget.Services;

/// <summary>
/// Detects whether the current foreground window is a non-shell window covering its whole monitor
/// (games, video players, presentations).
/// </summary>
public static class FullscreenDetectorService
{
    private static readonly HashSet<string> ShellClasses =
        new(StringComparer.OrdinalIgnoreCase) { "Progman", "WorkerW", "Shell_TrayWnd" };

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

    /// <summary>Pure helper: true when the window covers the full screen bounds and is not a shell window.</summary>
    public static bool IsRectFullscreen(Rectangle windowRect, Rectangle screenBounds, string className)
    {
        if (ShellClasses.Contains(className ?? string.Empty))
        {
            return false;
        }

        if (windowRect.Width <= 0 || windowRect.Height <= 0 || screenBounds.Width <= 0 || screenBounds.Height <= 0)
        {
            return false;
        }

        return windowRect.Left <= screenBounds.Left
            && windowRect.Top <= screenBounds.Top
            && windowRect.Right >= screenBounds.Right
            && windowRect.Bottom >= screenBounds.Bottom;
    }

    public static bool IsForegroundFullscreen()
    {
        try
        {
            var hwnd = GetForegroundWindow();
            if (hwnd == IntPtr.Zero || !GetWindowRect(hwnd, out var r))
            {
                return false;
            }

            var sb = new StringBuilder(256);
            _ = GetClassName(hwnd, sb, sb.Capacity);

            var rect = Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom);
            var bounds = Screen.FromHandle(hwnd).Bounds;
            return IsRectFullscreen(rect, bounds, sb.ToString());
        }
        catch
        {
            return false;
        }
    }
}
