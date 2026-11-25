using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using GeminiLiveWidget.Models;
using GeminiLiveWidget.Services;

namespace GeminiLiveWidget.Views;

/// <summary>
/// Compact popup shown near the mouse cursor offering one-shot actions (translate, explain,
/// find bugs, summarize) on the selected text via the Gemini generateContent REST API.
/// </summary>
public partial class QuickActionWindow : Window
{
    private const int MaxPreviewChars = 80;

    /// <summary>Maximum number of custom action buttons rendered (keeps the popup compact).</summary>
    public const int MaxCustomActions = 8;

    public const string ColorCritiqueAction = "ColorCritique";

    private readonly string _apiKey;
    private readonly string _selectedText;
    private readonly string _colorContext;
    private CancellationTokenSource? _requestCts;

    public QuickActionWindow(
        string apiKey,
        string selectedText,
        IReadOnlyList<QuickActionItem>? customActions = null,
        string? colorContext = null)
    {
        InitializeComponent();
        _apiKey = apiKey;
        _selectedText = selectedText;

        // Sample now (before this popup can cover the cursor) unless the caller already did.
        _colorContext = string.IsNullOrWhiteSpace(colorContext) ? CaptureService.GetPixelHexAtCursor() : colorContext;

        Title = LocalizationService.Get("AppTitle");
        TranslateButton.Content = "🌐 " + LocalizationService.Get("QaTranslate");
        ExplainButton.Content = "💡 " + LocalizationService.Get("QaExplain");
        FindBugsButton.Content = "🐞 " + LocalizationService.Get("QaFindBugs");
        SummarizeButton.Content = "📝 " + LocalizationService.Get("QaSummarize");
        QaConvertButton.Content = "🧮 " + LocalizationService.Get("QaConvert");
        ColorCritiqueButton.Content = "🎨 " + LocalizationService.Get("QaColorCritique");
        ColorCritiqueButton.ToolTip = string.IsNullOrEmpty(_colorContext) ? null : _colorContext;

        ApplyCustomActions(customActions);

        var preview = selectedText.ReplaceLineEndings(" ").Trim();
        SelectionPreview.Text = preview.Length > MaxPreviewChars ? preview[..MaxPreviewChars] + "…" : preview;
        SelectionPreview.ToolTip = selectedText.Length > 2000 ? selectedText[..2000] + "…" : selectedText;

        Loaded += (_, _) =>
        {
            PositionNearCursor();
            Activate();
            ActionsPanel.Children.OfType<System.Windows.Controls.Button>()
                .FirstOrDefault(b => b.Visibility == Visibility.Visible)?
                .Focus();
        };
    }

    /// <summary>
    /// Replaces the built-in text actions with the user's custom actions (when any are valid).
    /// The 🎨 Color / UI button is always kept last.
    /// </summary>
    private void ApplyCustomActions(IReadOnlyList<QuickActionItem>? customActions)
    {
        var valid = (customActions ?? Array.Empty<QuickActionItem>())
            .Where(a => a is not null && !string.IsNullOrWhiteSpace(a.Label) && !string.IsNullOrWhiteSpace(a.Prompt))
            .Take(MaxCustomActions)
            .ToList();
        if (valid.Count == 0)
        {
            return;
        }

        foreach (var builtIn in new[] { TranslateButton, ExplainButton, FindBugsButton, SummarizeButton, QaConvertButton })
        {
            builtIn.Visibility = Visibility.Collapsed;
        }

        var insertAt = ActionsPanel.Children.IndexOf(ColorCritiqueButton);
        foreach (var action in valid)
        {
            var button = new System.Windows.Controls.Button
            {
                Style = (Style)FindResource("QaButton"),
                Content = action.Label.Trim(),
                ToolTip = action.Prompt.Trim(),
                Tag = action
            };
            button.Click += OnActionClick;
            ActionsPanel.Children.Insert(insertAt++, button);
        }
    }

    /// <summary>
    /// Builds the prompt for a user-defined action: <c>{text}</c> in the prompt is replaced by the selection,
    /// otherwise the selection is appended after a blank line.
    /// </summary>
    public static string BuildCustomPrompt(string prompt, string text)
    {
        var p = (prompt ?? string.Empty).Trim();
        return p.Contains("{text}", StringComparison.Ordinal)
            ? p.Replace("{text}", text, StringComparison.Ordinal)
            : p + "\n\n" + text;
    }

    /// <summary>Builds the UI color critique prompt (contrast + palette) for the sampled color and optional selection.</summary>
    public static string BuildColorCritiquePrompt(string? colorInfo, string text)
    {
        var sb = new System.Text.StringBuilder();
        if (string.IsNullOrWhiteSpace(colorInfo))
        {
            sb.Append("No screen color could be sampled. ");
        }
        else
        {
            sb.Append("The color sampled under the user's mouse cursor is ").Append(colorInfo.Trim()).Append(". ");
        }

        sb.Append("Act as a UI/UX designer. Briefly: 1) give its WCAG contrast ratio against white (#FFFFFF) and black (#000000) ")
          .Append("and say which text color is readable on it (AA/AAA); 2) suggest a harmonious 5-color UI palette as hex codes ")
          .Append("(primary, secondary, accent, background, text) built around it; 3) one tip for accessible use. ")
          .Append("Answer concisely in the same language as the context text (Vietnamese if unclear), no markdown headings.");

        if (!string.IsNullOrWhiteSpace(text))
        {
            sb.Append("\n\nContext (selected text):\n").Append(text);
        }

        return sb.ToString();
    }

    private string? ResolvePrompt(object? tag) => tag switch
    {
        QuickActionItem custom => BuildCustomPrompt(custom.Prompt, _selectedText),
        ColorCritiqueAction => BuildColorCritiquePrompt(_colorContext, _selectedText),
        string action => BuildPrompt(action, _selectedText),
        _ => null
    };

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
        if (sender is not System.Windows.Controls.Button button || ResolvePrompt(button.Tag) is not { } prompt)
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
            var result = await GeminiRestClient.GenerateTextAsync(_apiKey, prompt, cts.Token);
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
