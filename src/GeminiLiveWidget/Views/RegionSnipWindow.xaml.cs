using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace GeminiLiveWidget.Views;

/// <summary>
/// Full virtual-screen overlay that lets the user drag a rectangle to capture.
/// The resulting <see cref="SelectedRegion"/> is in physical screen pixels.
/// Esc or right-click cancels.
/// </summary>
public partial class RegionSnipWindow : Window
{
    private const double MinSelectionSize = 4;

    private System.Windows.Point _start;
    private bool _isDragging;
    private bool _isDrawing;
    private bool _completed;
    private System.Windows.Shapes.Polyline? _activePolyline;
    private List<System.Drawing.Point>? _activeStroke;

    /// <summary>Red-pen annotation strokes in physical screen coordinates (hold Shift + Left-Drag to draw).</summary>
    public List<List<System.Drawing.Point>> AnnotationStrokes { get; } = [];

    /// <summary>Raised when the user finishes a selection (physical screen pixels).</summary>
    public event Action<System.Drawing.Rectangle>? RegionSelected;

    /// <summary>The selected region in physical screen pixels, or null if cancelled.</summary>
    public System.Drawing.Rectangle? SelectedRegion { get; private set; }

    public RegionSnipWindow()
    {
        InitializeComponent();

        Left = SystemParameters.VirtualScreenLeft;
        Top = SystemParameters.VirtualScreenTop;
        Width = SystemParameters.VirtualScreenWidth;
        Height = SystemParameters.VirtualScreenHeight;

        Loaded += (_, _) =>
        {
            Activate();
            Focus();
        };
    }

    private void OnMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        var pos = e.GetPosition(SnipCanvas);
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
        {
            _isDrawing = true;
            _activePolyline = new System.Windows.Shapes.Polyline
            {
                Stroke = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(239, 68, 68)),
                StrokeThickness = 3.5,
                StrokeLineJoin = System.Windows.Media.PenLineJoin.Round
            };
            _activePolyline.Points.Add(pos);
            SnipCanvas.Children.Add(_activePolyline);

            var ptScreen = SnipCanvas.PointToScreen(pos);
            _activeStroke = [new System.Drawing.Point((int)Math.Round(ptScreen.X), (int)Math.Round(ptScreen.Y))];
            AnnotationStrokes.Add(_activeStroke);
            CaptureMouse();
            return;
        }

        _start = pos;
        _isDragging = true;
        CaptureMouse();
        UpdateSelection(_start);
        SelectionRect.Visibility = Visibility.Visible;
    }

    private void OnMouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        var pos = e.GetPosition(SnipCanvas);
        if (_isDrawing && _activePolyline is not null && _activeStroke is not null)
        {
            _activePolyline.Points.Add(pos);
            var ptScreen = SnipCanvas.PointToScreen(pos);
            _activeStroke.Add(new System.Drawing.Point((int)Math.Round(ptScreen.X), (int)Math.Round(ptScreen.Y)));
            return;
        }

        if (_isDragging)
        {
            UpdateSelection(pos);
        }
    }

    private void OnMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_isDrawing)
        {
            _isDrawing = false;
            _activePolyline = null;
            _activeStroke = null;
            ReleaseMouseCapture();
            return;
        }

        if (!_isDragging)
        {
            return;
        }

        _isDragging = false;
        ReleaseMouseCapture();

        var end = e.GetPosition(SnipCanvas);
        var x1 = Math.Min(_start.X, end.X);
        var y1 = Math.Min(_start.Y, end.Y);
        var x2 = Math.Max(_start.X, end.X);
        var y2 = Math.Max(_start.Y, end.Y);

        if (x2 - x1 < MinSelectionSize || y2 - y1 < MinSelectionSize)
        {
            // Too small (e.g. a plain click) — reset and let the user try again.
            SelectionRect.Visibility = Visibility.Collapsed;
            return;
        }

        // PointToScreen accounts for DPI scaling and yields physical pixels.
        var topLeft = SnipCanvas.PointToScreen(new System.Windows.Point(x1, y1));
        var bottomRight = SnipCanvas.PointToScreen(new System.Windows.Point(x2, y2));
        var region = System.Drawing.Rectangle.FromLTRB(
            (int)Math.Round(topLeft.X),
            (int)Math.Round(topLeft.Y),
            (int)Math.Round(bottomRight.X),
            (int)Math.Round(bottomRight.Y));

        Complete(region);
    }

    private void OnMouseRightButtonUp(object sender, MouseButtonEventArgs e) => Cancel();

    private void OnKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Cancel();
        }
    }

    private void UpdateSelection(System.Windows.Point current)
    {
        var x = Math.Min(_start.X, current.X);
        var y = Math.Min(_start.Y, current.Y);
        Canvas.SetLeft(SelectionRect, x);
        Canvas.SetTop(SelectionRect, y);
        SelectionRect.Width = Math.Abs(current.X - _start.X);
        SelectionRect.Height = Math.Abs(current.Y - _start.Y);
    }

    private void Complete(System.Drawing.Rectangle region)
    {
        if (_completed)
        {
            return;
        }

        _completed = true;
        SelectedRegion = region;
        // Close first so the overlay isn't part of a capture triggered by the event.
        // Callers should still capture on a later dispatcher tick to let the desktop repaint.
        CloseWithResult(true);
        RegionSelected?.Invoke(region);
    }

    private void Cancel()
    {
        if (_completed)
        {
            return;
        }

        _completed = true;
        _isDragging = false;
        ReleaseMouseCapture();
        SelectedRegion = null;
        CloseWithResult(false);
    }

    private void CloseWithResult(bool result)
    {
        try
        {
            DialogResult = result; // Closes the window when shown via ShowDialog().
        }
        catch (InvalidOperationException)
        {
            Close(); // Shown modelessly.
        }
    }
}
