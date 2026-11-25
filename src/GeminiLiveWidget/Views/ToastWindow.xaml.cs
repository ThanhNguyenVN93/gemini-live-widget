using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;

namespace GeminiLiveWidget.Views;

/// <summary>
/// Non-blocking, non-activating notification shown at the bottom-right of the work area.
/// Auto-closes after the given duration; a click dismisses it immediately.
/// </summary>
public partial class ToastWindow : Window
{
    private const double ScreenMargin = 8;

    private readonly DispatcherTimer _closeTimer;
    private readonly double _stackOffset;
    private bool _closing;

    public ToastWindow(string title, string message, int durationMs = 5000, double stackOffset = 0)
    {
        InitializeComponent();
        TitleText.Text = title;
        MessageText.Text = message;
        ToolTip = message;
        _stackOffset = stackOffset;

        _closeTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(Math.Max(500, durationMs)) };
        _closeTimer.Tick += (_, _) => Dismiss();

        // Position once the content height is known (SizeToContent).
        Loaded += (_, _) =>
        {
            PositionBottomRight();
            _closeTimer.Start();
        };
    }

    private void PositionBottomRight()
    {
        var workArea = SystemParameters.WorkArea;
        Left = workArea.Right - ActualWidth - ScreenMargin;
        Top = Math.Max(workArea.Top, workArea.Bottom - ActualHeight - ScreenMargin - _stackOffset);
    }

    public void Dismiss()
    {
        if (_closing)
        {
            return;
        }

        _closing = true;
        _closeTimer.Stop();
        Close();
    }

    private void OnMouseLeftButtonUp(object sender, MouseButtonEventArgs e) => Dismiss();
}
