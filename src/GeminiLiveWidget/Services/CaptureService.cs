using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace GeminiLiveWidget.Services;

/// <summary>
/// Captures the active screen / foreground window / screen region as a resized JPEG,
/// reads clipboard text safely and classifies dropped files.
/// </summary>
public static class CaptureService
{
    public const int MaxDroppedTextBytes = 64 * 1024;

    private static readonly HashSet<string> ImageExtensions =
        new(StringComparer.OrdinalIgnoreCase) { ".png", ".jpg", ".jpeg", ".webp", ".bmp" };

    private static readonly HashSet<string> TextExtensions =
        new(StringComparer.OrdinalIgnoreCase) { ".txt", ".md", ".cs", ".py", ".json", ".js", ".ts", ".xml", ".log" };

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

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    public static string GetActiveProcessName()
    {
        try
        {
            var hwnd = GetForegroundWindow();
            if (hwnd == IntPtr.Zero) return string.Empty;
            _ = GetWindowThreadProcessId(hwnd, out var pid);
            if (pid == 0) return string.Empty;
            using var proc = System.Diagnostics.Process.GetProcessById((int)pid);
            return proc.ProcessName;
        }
        catch
        {
            return string.Empty;
        }
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("avicap32.dll", EntryPoint = "capCreateCaptureWindowW", CharSet = CharSet.Unicode)]
    private static extern IntPtr CapCreateCaptureWindow(string lpszWindowName, int dwStyle, int x, int y, int nWidth, int nHeight, IntPtr hwndParent, int nID);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromPoint(Point pt, uint dwFlags);

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(IntPtr hmonitor, int dpiType, out uint dpiX, out uint dpiY);

    private static double GetPrimaryScaleFactor()
    {
        try
        {
            var hMon = MonitorFromPoint(new Point(0, 0), 1); // MONITOR_DEFAULTTOPRIMARY = 1
            if (hMon != IntPtr.Zero && GetDpiForMonitor(hMon, 0, out var dpiX, out _) == 0 && dpiX > 0)
            {
                return dpiX / 96.0;
            }
        }
        catch { }
        return 1.0;
    }

    // DPI thật của MỘT màn hình cụ thể (không giả định mọi màn hình cùng tỉ lệ với primary) —
    // lấy qua điểm giữa working area của nó.
    private static double GetScreenScaleFactor(Rectangle screenWorkingArea)
    {
        try
        {
            var center = new Point(
                screenWorkingArea.Left + screenWorkingArea.Width / 2,
                screenWorkingArea.Top + screenWorkingArea.Height / 2);
            var hMon = MonitorFromPoint(center, 0); // MONITOR_DEFAULTTONULL
            if (hMon != IntPtr.Zero && GetDpiForMonitor(hMon, 0, out var dpiX, out _) == 0 && dpiX > 0)
            {
                return dpiX / 96.0;
            }
        }
        catch { }
        return 1.0;
    }

    /// <summary>
    /// Ensures a saved window coordinate (in WPF DIPs) lies within at least one active monitor's working area.
    /// </summary>
    public static (double Left, double Top) EnsureVisibleOnAnyScreen(double? savedLeft, double? savedTop, double width, double height)
    {
        var scale = GetPrimaryScaleFactor();
        if (savedLeft.HasValue && savedTop.HasValue && !double.IsNaN(savedLeft.Value) && !double.IsNaN(savedTop.Value))
        {
            var savedRect = new Rectangle(
                (int)savedLeft.Value, (int)savedTop.Value,
                (int)Math.Max(40, width), (int)Math.Max(40, height));

            foreach (var screen in Screen.AllScreens)
            {
                // Quy đổi WorkingArea (pixel vật lý) của CHÍNH màn hình này sang DIP bằng DPI riêng
                // của nó — so sánh cùng đơn vị với savedRect, không giả định mọi màn hình cùng tỉ lệ
                // với primary. Cách này tránh cả âm tính giả (màn phụ bị bỏ sót) lẫn dương tính giả
                // (DIP nhỏ "tình cờ" khớp pixel vật lý của màn khác tỉ lệ) mà rawRect cũ gây ra.
                var screenScale = GetScreenScaleFactor(screen.WorkingArea);
                var workAreaDip = new Rectangle(
                    (int)Math.Round(screen.WorkingArea.Left / screenScale),
                    (int)Math.Round(screen.WorkingArea.Top / screenScale),
                    (int)Math.Round(screen.WorkingArea.Width / screenScale),
                    (int)Math.Round(screen.WorkingArea.Height / screenScale));

                if (workAreaDip.IntersectsWith(savedRect))
                {
                    return (savedLeft.Value, savedTop.Value);
                }
            }
        }

        var workArea = System.Windows.SystemParameters.WorkArea;
        if (workArea.Width > 0 && workArea.Height > 0)
        {
            return (workArea.Left + (workArea.Width - width) / 2.0, workArea.Top + 18);
        }

        var primary = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1280, 720);
        return (primary.Left / scale + (primary.Width / scale - width) / 2.0, primary.Top / scale + 18);
    }

    /// <summary>Captures a single frame from the default webcam (if available) as JPEG bytes.</summary>
    public static byte[]? CaptureWebcamJpeg(int maxWidth = 960, long quality = 78L)
    {
        const int wmCapDriverConnect = 0x040A;
        const int wmCapDriverDisconnect = 0x040B;
        const int wmCapGrabFrame = 0x043C;
        const int wmCapFileSaveDibW = 0x0419;

        var tempDib = Path.Combine(Path.GetTempPath(), $"glw_cam_{Guid.NewGuid():N}.bmp");
        var hwnd = IntPtr.Zero;
        try
        {
            hwnd = CapCreateCaptureWindow("GLWCam", 0, 0, 0, 640, 480, IntPtr.Zero, 0);
            if (hwnd == IntPtr.Zero) return null;

            if (SendMessage(hwnd, wmCapDriverConnect, IntPtr.Zero, IntPtr.Zero) == IntPtr.Zero)
            {
                return null;
            }

            SendMessage(hwnd, wmCapGrabFrame, IntPtr.Zero, IntPtr.Zero);
            var ptr = Marshal.StringToHGlobalUni(tempDib);
            try
            {
                SendMessage(hwnd, wmCapFileSaveDibW, IntPtr.Zero, ptr);
            }
            finally
            {
                Marshal.FreeHGlobal(ptr);
            }
            SendMessage(hwnd, wmCapDriverDisconnect, IntPtr.Zero, IntPtr.Zero);

            if (!File.Exists(tempDib)) return null;
            return LoadImageFileAsJpeg(tempDib, maxWidth, quality);
        }
        catch
        {
            return null;
        }
        finally
        {
            if (hwnd != IntPtr.Zero) DestroyWindow(hwnd);
            try { if (File.Exists(tempDib)) File.Delete(tempDib); } catch { }
        }
    }

    /// <summary>Formats a color as <c>#RRGGBB (rgb(R, G, B))</c>.</summary>
    public static string FormatColorInfo(Color c) =>
        $"#{c.R:X2}{c.G:X2}{c.B:X2} (rgb({c.R}, {c.G}, {c.B}))";

    /// <summary>Samples the screen pixel under the mouse cursor. Returns an empty string on failure.</summary>
    public static string GetPixelHexAtCursor()
    {
        try
        {
            var pos = Cursor.Position;
            using var bmp = new Bitmap(1, 1, PixelFormat.Format24bppRgb);
            using (var g = Graphics.FromImage(bmp))
            {
                g.CopyFromScreen(pos, Point.Empty, new Size(1, 1));
            }

            return FormatColorInfo(bmp.GetPixel(0, 0));
        }
        catch
        {
            return string.Empty;
        }
    }

    public static byte[] CaptureActiveScreenJpeg(int maxWidth = 1280, long quality = 78L)
    {
        var cursorPos = Cursor.Position;
        var screen = Screen.FromPoint(cursorPos);
        return CaptureBoundsJpeg(screen.Bounds, maxWidth, quality);
    }

    /// <summary>
    /// Captures the current foreground window. Falls back to <see cref="CaptureActiveScreenJpeg"/>
    /// when there is no valid foreground window (zero handle, minimized, or empty/off-screen rect).
    /// </summary>
    public static byte[] CaptureActiveWindowJpeg(int maxWidth = 1280, long quality = 78L)
    {
        var hwnd = GetForegroundWindow();
        if (hwnd == IntPtr.Zero || !IsWindow(hwnd) || IsIconic(hwnd) || !GetWindowRect(hwnd, out var rect))
        {
            return CaptureActiveScreenJpeg(maxWidth, quality);
        }

        var bounds = Rectangle.FromLTRB(rect.Left, rect.Top, rect.Right, rect.Bottom);
        bounds.Intersect(SystemInformation.VirtualScreen);
        if (bounds.Width <= 0 || bounds.Height <= 0)
        {
            return CaptureActiveScreenJpeg(maxWidth, quality);
        }

        return CaptureBoundsJpeg(bounds, maxWidth, quality);
    }

    /// <summary>Captures and JPEG-encodes a specific screen rectangle (physical pixels), with optional red-pen strokes.</summary>
    public static byte[] CaptureRegionJpeg(
        Rectangle region,
        int maxWidth = 1280,
        long quality = 80L,
        IReadOnlyList<IReadOnlyList<Point>>? annotationStrokes = null)
    {
        var bounds = region;
        bounds.Intersect(SystemInformation.VirtualScreen);
        if (bounds.Width <= 0 || bounds.Height <= 0)
        {
            throw new ArgumentException("Region does not intersect the screen.", nameof(region));
        }

        using var rawBitmap = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format24bppRgb);
        using (var g = Graphics.FromImage(rawBitmap))
        {
            g.CopyFromScreen(bounds.Location, Point.Empty, bounds.Size);
            if (annotationStrokes is { Count: > 0 })
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using var pen = new Pen(Color.FromArgb(240, 239, 68, 68), 3.5f)
                {
                    StartCap = LineCap.Round,
                    EndCap = LineCap.Round,
                    LineJoin = LineJoin.Round
                };
                foreach (var stroke in annotationStrokes)
                {
                    if (stroke.Count < 2) continue;
                    var pts = stroke.Select(p => new Point(p.X - bounds.Left, p.Y - bounds.Top)).ToArray();
                    g.DrawLines(pen, pts);
                }
            }
        }

        return EncodeJpeg(rawBitmap, maxWidth, quality);
    }

    /// <summary>
    ///Loads an image file (png/jpg/bmp/...) without locking the file on disk and re-encodes it as a resized JPEG
    /// (transparent areas are flattened onto white). Throws if the image can't be decoded.
    /// </summary>
    public static byte[] LoadImageFileAsJpeg(string path, int maxWidth = 1280, long quality = 80L)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var source = Image.FromStream(fs);
        using var flat = new Bitmap(source.Width, source.Height, PixelFormat.Format24bppRgb);
        using (var g = Graphics.FromImage(flat))
        {
            g.Clear(Color.White);
            g.DrawImage(source, 0, 0, source.Width, source.Height);
        }

        return EncodeJpeg(flat, maxWidth, quality);
    }

    private static byte[] CaptureBoundsJpeg(Rectangle bounds, int maxWidth, long quality)
    {
        using var rawBitmap = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format24bppRgb);
        using (var g = Graphics.FromImage(rawBitmap))
        {
            g.CopyFromScreen(bounds.Location, Point.Empty, bounds.Size);
        }

        return EncodeJpeg(rawBitmap, maxWidth, quality);
    }

    private static byte[] EncodeJpeg(Bitmap rawBitmap, int maxWidth, long quality)
    {
        Bitmap targetBitmap = rawBitmap;
        Bitmap? resized = null;
        try
        {
            if (rawBitmap.Width > maxWidth)
            {
                var scale = (double)maxWidth / rawBitmap.Width;
                var newHeight = Math.Max(1, (int)Math.Round(rawBitmap.Height * scale));
                resized = new Bitmap(maxWidth, newHeight, PixelFormat.Format24bppRgb);
                using var gResize = Graphics.FromImage(resized);
                gResize.InterpolationMode = InterpolationMode.HighQualityBicubic;
                gResize.DrawImage(rawBitmap, 0, 0, maxWidth, newHeight);
                targetBitmap = resized;
            }

            var jpegEncoder = ImageCodecInfo.GetImageEncoders()
                .FirstOrDefault(c => c.FormatID == ImageFormat.Jpeg.Guid);
            using var ms = new MemoryStream();
            if (jpegEncoder is not null)
            {
                using var encoderParams = new EncoderParameters(1);
                encoderParams.Param[0] = new EncoderParameter(Encoder.Quality, quality);
                targetBitmap.Save(ms, jpegEncoder, encoderParams);
            }
            else
            {
                targetBitmap.Save(ms, ImageFormat.Jpeg);
            }

            return ms.ToArray();
        }
        finally
        {
            resized?.Dispose();
        }
    }

    /// <summary>
    /// Classifies a dropped file by extension. Text files return their content (first 64KB, UTF-8);
    /// images and unsupported/unreadable files return an empty string.
    /// </summary>
    public static (bool IsImage, bool IsText, string ContentOrEmpty) ClassifyDroppedFile(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return (false, false, string.Empty);
        }

        var ext = Path.GetExtension(path);
        if (ImageExtensions.Contains(ext))
        {
            return (File.Exists(path), false, string.Empty);
        }

        if (!TextExtensions.Contains(ext))
        {
            return (false, false, string.Empty);
        }

        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var buffer = new byte[(int)Math.Min(stream.Length, MaxDroppedTextBytes)];
            var total = 0;
            while (total < buffer.Length)
            {
                var read = stream.Read(buffer, total, buffer.Length - total);
                if (read == 0)
                {
                    break;
                }
                total += read;
            }

            using var reader = new StreamReader(new MemoryStream(buffer, 0, total), System.Text.Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            return (false, true, reader.ReadToEnd());
        }
        catch
        {
            return (false, false, string.Empty);
        }
    }

    public static string GetClipboardText()
    {
        try
        {
            return System.Windows.Clipboard.ContainsText()
                ? System.Windows.Clipboard.GetText()
                : string.Empty;
        }
        catch
        {
            return string.Empty;
        }
    }

    public static byte[]? GetClipboardImageJpeg(int maxWidth = 1280, long quality = 80L)
    {
        try
        {
            if (!System.Windows.Clipboard.ContainsImage())
            {
                return null;
            }

            var source = System.Windows.Clipboard.GetImage();
            if (source is null)
            {
                return null;
            }

            using var msPng = new MemoryStream();
            var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
            encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(source));
            encoder.Save(msPng);
            msPng.Position = 0;

            using var bmp = new Bitmap(msPng);
            return EncodeJpeg(bmp, maxWidth, quality);
        }
        catch
        {
            return null;
        }
    }
}
