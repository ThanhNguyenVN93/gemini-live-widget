using System.ComponentModel;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using GeminiLiveWidget.Models;
using GeminiLiveWidget.Services;

namespace GeminiLiveWidget.Views;

/// <summary>
/// Compact floating window that shows a live speech-to-paragraph transcript of the session.
/// Consecutive deltas from the same speaker are merged into a single paragraph.
/// </summary>
public partial class TranscriptWindow : Window
{
    private sealed class Paragraph(bool isUser, bool isBookmark = false)
    {
        public bool IsUser { get; } = isUser;

        /// <summary>Bookmarks are speaker-less markers rendered verbatim (and shown in both columns).</summary>
        public bool IsBookmark { get; } = isBookmark;
        public StringBuilder Text { get; } = new();
    }

    private readonly List<Paragraph> _paragraphs = [];
    private bool _paragraphOpen;
    private bool _allowClose;
    private bool _isClosed;

    /// <summary>Raised when the user submits text from the chat input row (Send button or Enter).</summary>
    public event Action<string>? TextSubmitted;

    /// <summary>Raised after the log has been cleared.</summary>
    public event Action? Cleared;
    public event Action? HistoryRequested;
    public event Action? RecordToggled;
    public event Action? ObsidianExportRequested;
    public event Action? SummaryRequested;

    /// <summary>Raised when the two-column layout is turned on or off.</summary>
    public event Action<bool>? SideBySideChanged;

    public TranscriptWindow()
    {
        InitializeComponent();
        RefreshLocalization();
        UpdateEmptyState();
    }

    /// <summary>Updates the compact usage label in the header.</summary>
    public void UpdateUsage(UsageStats stats, int dailyTokenWarningLimit)
    {
        UsageLabel.Text = UsageTrackerService.FormatSummary(stats);
        UsageLabel.ToolTip = UsageLabel.Text;
        var overLimit = dailyTokenWarningLimit > 0 && stats.TotalTokens >= dailyTokenWarningLimit;
        UsageLabel.Foreground = new SolidColorBrush(
            (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(
                overLimit ? "#F59E0B" : "#94A3B8"));
    }

    public void AppendUserDelta(string text) => AppendDelta(isUser: true, text);

    public void AppendGeminiDelta(string text) => AppendDelta(isUser: false, text);

    /// <summary>
    /// Closes the current paragraph so the next delta (from any speaker) starts a new one.
    /// </summary>
    public void MarkTurnComplete() => _paragraphOpen = false;

    /// <summary>Number of transcript paragraphs currently held.</summary>
    public int ParagraphCount => _paragraphs.Count;

    /// <summary>
    /// Returns the formatted transcript ("Speaker: text" paragraphs separated by blank lines),
    /// optionally starting at <paramref name="startParagraph"/> (e.g. the start of a session).
    /// </summary>
    public string GetFullText(int startParagraph = 0)
    {
        var sb = new StringBuilder();
        for (var i = Math.Max(0, startParagraph); i < _paragraphs.Count; i++)
        {
            if (sb.Length > 0)
            {
                sb.Append(Environment.NewLine).Append(Environment.NewLine);
            }

            sb.Append(FormatParagraph(_paragraphs[i]));
        }

        return sb.ToString();
    }

    public void ClearLog()
    {
        _paragraphs.Clear();
        _paragraphOpen = false;
        LogTextBox.Clear();
        RefreshColumns();
        UpdateEmptyState();
        Cleared?.Invoke();
    }

    public void RefreshLocalization()
    {
        Title = LocalizationService.Get("TranscriptTitle");
        TitleText.Text = LocalizationService.Get("TranscriptTitle");
        EmptyText.Text = LocalizationService.Get("TranscriptEmpty");
        ClearButton.Content = LocalizationService.Get("BtnClearTranscript");
        SaveTranscriptButton.Content = "💾 " + LocalizationService.Get("BtnSaveTranscript");
        HistoryButton.Content = "📚 " + LocalizationService.Get("BtnHistory");
        RecordButton.Content = "⏺ " + LocalizationService.Get("BtnRecord");
        ObsidianButton.Content = "📓 " + LocalizationService.Get("BtnObsidian");
        SummaryButton.Content = "📝 " + LocalizationService.Get("BtnMeetingSummary");
        SideBySideButton.Content = "🌐 " + LocalizationService.Get("BtnSideBySide");
        BookmarkButton.Content = "⭐ " + LocalizationService.Get("BtnBookmark");
        SendChatButton.Content = LocalizationService.Get("BtnSendText");
        ChatPlaceholder.Text = LocalizationService.Get("PlaceholderChat");
        CloseButton.ToolTip = LocalizationService.Get("TipHide");
        RebuildText();
    }

    /// <summary>
    /// Really closes the window (used when the app exits). Regular close requests just hide it.
    /// </summary>
    public void ForceClose()
    {
        if (_isClosed)
        {
            return;
        }

        _allowClose = true;
        Close();
    }

    protected override void OnClosed(EventArgs e)
    {
        _isClosed = true;
        base.OnClosed(e);
    }

    private void AppendDelta(bool isUser, string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        var last = _paragraphs.Count > 0 ? _paragraphs[^1] : null;
        if (_paragraphOpen && last is not null && last.IsUser == isUser)
        {
            last.Text.Append(text);
            LogTextBox.AppendText(text);
            if (IsSideBySide)
            {
                var colBox = isUser ? UserColBox : GeminiColBox;
                colBox.AppendText(text);
                colBox.ScrollToEnd();
            }
        }
        else
        {
            var trimmed = text.TrimStart();
            if (trimmed.Length == 0)
            {
                return;
            }

            // Close any previous trailing empty line and start a fresh paragraph cleanly.
            var paragraph = new Paragraph(isUser);
            paragraph.Text.Append(trimmed);
            _paragraphs.Add(paragraph);
            _paragraphOpen = true;

            var prefix = _paragraphs.Count > 1 ? Environment.NewLine + Environment.NewLine : string.Empty;
            LogTextBox.AppendText(prefix + FormatParagraph(paragraph));
            if (IsSideBySide)
            {
                var colBox = isUser ? UserColBox : GeminiColBox;
                var colPrefix = colBox.Text.Length > 0 ? "\n\n" : string.Empty;
                colBox.AppendText(colPrefix + trimmed);
                colBox.ScrollToEnd();
            }
        }

        UpdateEmptyState();
        LogTextBox.ScrollToEnd();
        LogScroll.ScrollToEnd();
    }

    /// <summary>Text of a bookmark marker created at <paramref name="time"/>.</summary>
    public static string FormatBookmark(DateTime time) => $"⭐ [{time:HH:mm:ss}] — Bookmark";

    /// <summary>
    /// Inserts a timestamped bookmark paragraph (<c>⭐ [HH:mm:ss] — Bookmark</c>) and closes the
    /// current paragraph so the next delta starts fresh.
    /// </summary>
    public void AddBookmark()
    {
        var text = FormatBookmark(DateTime.Now);
        var paragraph = new Paragraph(isUser: false, isBookmark: true);
        paragraph.Text.Append(text);
        _paragraphs.Add(paragraph);
        _paragraphOpen = false;

        var prefix = _paragraphs.Count > 1 ? Environment.NewLine + Environment.NewLine : string.Empty;
        LogTextBox.AppendText(prefix + FormatParagraph(paragraph));

        if (IsSideBySide)
        {
            var uPrefix = UserColBox.Text.Length > 0 ? "\n\n" : string.Empty;
            var gPrefix = GeminiColBox.Text.Length > 0 ? "\n\n" : string.Empty;
            UserColBox.AppendText(uPrefix + text);
            GeminiColBox.AppendText(gPrefix + text);
            UserColBox.ScrollToEnd();
            GeminiColBox.ScrollToEnd();
        }

        UpdateEmptyState();
        LogTextBox.ScrollToEnd();
        LogScroll.ScrollToEnd();
    }

    private static string FormatParagraph(Paragraph paragraph)
    {
        if (paragraph.IsBookmark)
        {
            return paragraph.Text.ToString();
        }

        var speaker = LocalizationService.Get(paragraph.IsUser ? "SpeakerYou" : "SpeakerGemini");
        return $"{speaker}: {paragraph.Text}";
    }

    private void RebuildText()
    {
        LogTextBox.Text = GetFullText();
        RefreshColumns();
        UpdateEmptyState();
        LogScroll.ScrollToEnd();
    }

    private void RefreshColumns()
    {
        if (SideBySideGrid.Visibility != Visibility.Visible)
        {
            return;
        }

        UserColBox.Text = string.Join("\n\n", _paragraphs.Where(p => p.IsUser || p.IsBookmark).Select(p => p.Text.ToString()));
        GeminiColBox.Text = string.Join("\n\n", _paragraphs.Where(p => !p.IsUser || p.IsBookmark).Select(p => p.Text.ToString()));
        UserColBox.ScrollToEnd();
        GeminiColBox.ScrollToEnd();
    }

    /// <summary>True when the transcript is shown as two columns (You | Gemini).</summary>
    public bool IsSideBySide => SideBySideGrid.Visibility == Visibility.Visible;

    /// <summary>Switches between the single log and the two-column (You | Gemini) layout.</summary>
    public void SetSideBySide(bool enabled)
    {
        if (enabled == IsSideBySide)
        {
            return;
        }

        SideBySideGrid.Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;
        LogScroll.Visibility = enabled ? Visibility.Collapsed : Visibility.Visible;
        RebuildText();
        SideBySideChanged?.Invoke(enabled);
    }

    private void OnSideBySideClick(object sender, RoutedEventArgs e) => SetSideBySide(!IsSideBySide);

    private void UpdateEmptyState()
    {
        EmptyText.Visibility = _paragraphs.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_allowClose)
        {
            e.Cancel = true;
            Hide();
            return;
        }

        base.OnClosing(e);
    }

    private void OnHeaderMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left)
        {
            DragMove();
        }
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Hide();

    private void OnClearClick(object sender, RoutedEventArgs e) => ClearLog();
    private void OnHistoryClick(object sender, RoutedEventArgs e) => HistoryRequested?.Invoke();
    private void OnRecordClick(object sender, RoutedEventArgs e) => RecordToggled?.Invoke();
    private void OnObsidianClick(object sender, RoutedEventArgs e) => ObsidianExportRequested?.Invoke();
    private void OnSummaryClick(object sender, RoutedEventArgs e) => SummaryRequested?.Invoke();
    private void OnBookmarkClick(object sender, RoutedEventArgs e) => AddBookmark();

    public void SetRecordingState(bool isRecording)
    {
        RecordButton.Background = new SolidColorBrush(
            (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(
                isRecording ? "#99EF4444" : "#1FFFFFFF"));
    }

    private void OnSaveTranscriptClick(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Filter = "Markdown (*.md)|*.md|Text (*.txt)|*.txt",
            DefaultExt = ".md",
            AddExtension = true,
            FileName = $"transcript-{DateTime.Now:yyyyMMdd-HHmmss}.md"
        };

        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        try
        {
            File.WriteAllText(dialog.FileName, LogTextBox.Text, Encoding.UTF8);
        }
        catch (Exception ex)
        {
            System.Windows.MessageBox.Show(
                this,
                ex.Message,
                LocalizationService.Get("AppTitle"),
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }

    private void OnSendChatClick(object sender, RoutedEventArgs e) => SubmitChatInput();

    private void OnChatInputPreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Shift) == 0)
        {
            e.Handled = true;
            SubmitChatInput();
        }
    }

    private void OnChatInputTextChanged(object sender, TextChangedEventArgs e)
    {
        ChatPlaceholder.Visibility = string.IsNullOrEmpty(ChatInputBox.Text)
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void SubmitChatInput()
    {
        var text = ChatInputBox.Text.Trim();
        if (text.Length == 0)
        {
            return;
        }

        ChatInputBox.Clear();
        TextSubmitted?.Invoke(text);
    }
}
