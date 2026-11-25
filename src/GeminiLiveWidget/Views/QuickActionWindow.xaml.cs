using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using GeminiLiveWidget.Services;

namespace GeminiLiveWidget.Views;

/// <summary>
/// Compact popup shown near the mouse cursor offering one-shot actions (translate, explain,
/// find bugs, summarize) on the selected text via the Gemini generateContent REST API.
/// </summary>
public partial class QuickActionWindow : Window
{
    private const int MaxPreviewChars = 80;

    private readonly string _apiKey;
    private readonly string _selectedText;
    private CancellationTokenSource? _requestCts;

    public QuickActionWindow(string apiKey, string selectedText)
    {
        InitializeComponent();
        _apiKey = apiKey;
        _selectedText = selectedText;

        Title = LocalizationService.Get("AppTitle");
        TranslateButton.Content = "🌐 " + LocalizationService.Get("QaTranslate");
        ExplainButton.Content = "💡 " + LocalizationService.Get("QaExplain");
        FindBugsButton.Content = "🐞 " + LocalizationService.Get("QaFindBugs");
        SummarizeButton.Content = "📝 " + LocalizationService.Get("QaSummarize");
        QaConvertButton.Content = "🧮 " + LocalizationService.Get("QaConvert");

        var preview = selectedText.ReplaceLineEndings(" ").Trim();
        SelectionPreview.Text = preview.Length > MaxPreviewChars ? preview[..MaxPreviewChars] + "…" : preview;
        SelectionPreview.ToolTip = selectedText.Length > 2000 ? selectedText[..2000] + "…" : selectedText;

        Loaded += (_, _) =>
        {
            PositionNearCursor();
            Activate();
            TranslateButton.Focus();
        };
    }

    /// <summary>Builds the prompt sent for a given action tag (Translate / Explain / FindBugs / Summarize / Convert).</summary>
    public static string BuildPrompt(string action, string text)
    {
        var instruction = action switch
        {
            "Translate" =>
                "If the following text is Vietnamese, translate it into natural English; otherwise translate it into natural Vietnamese. Output ONLY the translation.",
            "Explain" =>
                "Explain the following briefly (2-4 sentences) in the same language as the text. No markdown headings.",
            "FindBugs" =>
                "Review the following code. List concrete bugs or risky spots, each with a one-line fix. If it is not code or there are no bugs, say so briefly.",
            "Summarize" =>
                "Summarize the following in exactly 3 concise bullet points, in the same language as the text.",
            "Convert" =>
                "If the following contains a currency amount or a measurement, convert it to the most useful other currency/unit(s) (VND/USD for money, metric/imperial for units), using approximate current rates. If it is a math expression or problem, solve it. Answer concisely with the result and at most one short line of working, in the same language as the text.",
            _ => "Respond helpfully and concisely to the following text."
        };

        return instruction + "\n\n" + text;
    }

    private void PositionNearCursor()
    {
        var cursor = System.Windows.Forms.Cursor.Position;
        var screen = System.Windows.Forms.Screen.FromPoint(cursor).WorkingArea;
        var fromDevice = PresentationSource.FromVisual(this)?.CompositionTarget?.TransformFromDevice ?? Matrix.Identity;

        var pos = fromDevice.Transform(new System.Windows.Point(cursor.X + 12, cursor.Y + 12));
        var topLeft = fromDevice.Transform(new System.Windows.Point(screen.Left, screen.Top));
        var bottomRight = fromDevice.Transform(new System.Windows.Point(screen.Right, screen.Bottom));

        Left = Math.Max(topLeft.X, Math.Min(pos.X, bottomRight.X - ActualWidth));
        Top = Math.Max(topLeft.Y, Math.Min(pos.Y, bottomRight.Y - ActualHeight));
    }

    private async void OnActionClick(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.Button { Tag: string action })
        {
            return;
        }

        _requestCts?.Cancel();
        _requestCts?.Dispose();
        var cts = new CancellationTokenSource();
        _requestCts = cts;

        CopyButton.IsEnabled = false;
        ResultBox.Text = "…";
        try
        {
            var result = await GeminiRestClient.GenerateTextAsync(_apiKey, BuildPrompt(action, _selectedText), cts.Token);
            if (!cts.IsCancellationRequested)
            {
                ResultBox.Text = result;
                CopyButton.IsEnabled = true;
            }
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            // Superseded by another action or the window closed.
        }
        catch (Exception ex)
        {
            DiagnosticsService.Log("QuickAction", ex.Message);
            ResultBox.Text = $"{LocalizationService.Get("StateError")}: {ex.Message}";
        }
    }

    private void OnCopyClick(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(ResultBox.Text))
        {
            return;
        }

        try
        {
            System.Windows.Clipboard.SetText(ResultBox.Text);
        }
        catch (System.Runtime.InteropServices.ExternalException ex)
        {
            // Clipboard temporarily locked by another process.
            DiagnosticsService.Log("QuickAction", ex.Message);
        }
    }

    private void OnHeaderMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left)
        {
            DragMove();
        }
    }

    private void OnWindowKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Close();
        }
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();

    protected override void OnClosed(EventArgs e)
    {
        _requestCts?.Cancel();
        _requestCts?.Dispose();
        _requestCts = null;
        base.OnClosed(e);
    }
}
