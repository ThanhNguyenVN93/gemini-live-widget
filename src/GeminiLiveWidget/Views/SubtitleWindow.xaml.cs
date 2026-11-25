using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;

namespace GeminiLiveWidget.Views;

/// <summary>
/// Click-through floating caption bar near the bottom of the work area that shows the latest
/// 1–2 lines of live transcript and auto-hides after a period of inactivity.
/// </summary>
public partial class SubtitleWindow : Window
{
    private const int MaxChars = 140;
    private static readonly TimeSpan HideDelay = TimeSpan.FromSeconds(6);

    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_TRANSPARENT = 0x00000020;
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const int WS_EX_NOACTIVATE = 0x08000000;

    private readonly DispatcherTimer _hideTimer;

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    public SubtitleWindow()
    {
        InitializeComponent();

        _hideTimer = new DispatcherTimer { Interval = HideDelay };
        _hideTimer.Tick += (_, _) => Clear();

        SourceInitialized += (_, _) => MakeClickThrough();
    }

    /// <summary>Shows (or updates) the caption; long text keeps only its tail.</summary>
    public void ShowText(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        var normalized = text.Replace("\r", " ").Replace("\n", " ").Trim();
        if (normalized.Length > MaxChars)
        {
            var tail = normalized[^MaxChars..];
            var space = tail.IndexOf(' ');
            if (space is > 0 and < 24)
            {
                tail = tail[(space + 1)..];
            }

            normalized = "…" + tail;
        }

        CaptionText.Text = normalized;
        PositionAtBottom();

        if (!IsVisible)
        {
            Show();
        }

        _hideTimer.Stop();
        _hideTimer.Start();
    }

    /// <summary>Clears and hides the caption.</summary>
    public void Clear()
    {
        _hideTimer.Stop();
        CaptionText.Text = string.Empty;
        if (IsVisible)
        {
            Hide();
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        _hideTimer.Stop();
        base.OnClosed(e);
    }

    private void PositionAtBottom()
    {
        var workArea = SystemParameters.WorkArea;
        Left = workArea.Left + (workArea.Width - Width) / 2.0;
        Top = workArea.Bottom - Height - 56;
    }

    private void MakeClickThrough()
    {
        var handle = new WindowInteropHelper(this).Handle;
        if (handle == IntPtr.Zero)
        {
            return;
        }

        var style = GetWindowLongPtr(handle, GWL_EXSTYLE).ToInt64();
        style |= WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE;
        SetWindowLongPtr(handle, GWL_EXSTYLE, new IntPtr(style));
    }
}
