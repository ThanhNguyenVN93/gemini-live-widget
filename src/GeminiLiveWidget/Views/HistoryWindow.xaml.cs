using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using GeminiLiveWidget.Services;

namespace GeminiLiveWidget.Views;

public partial class HistoryWindow : Window
{
    private const string HistoryTimestampFormat = "yyyy-MM-dd_HHmmss";
    private const string WavPrefix = "session_";

    /// <summary>Largest gap between a recording's start and the session save time still considered a match.</summary>
    public static readonly TimeSpan MaxWavMatchGap = TimeSpan.FromHours(4);

    private readonly HistoryService _historyService;
    private readonly List<string> _allFiles = new();
    private readonly Dictionary<string, string> _bodyCache = new(StringComparer.OrdinalIgnoreCase);

    private NAudio.Wave.WaveOutEvent? _wavOutput;
    private NAudio.Wave.AudioFileReader? _wavReader;

    public HistoryWindow(HistoryService historyService)
    {
        InitializeComponent();
        _historyService = historyService;

        Title = LocalizationService.Get("HistoryTitle");
        DeleteButton.Content = LocalizationService.Get("BtnDelete");
        ExportMinutesButton.Content = "📋 " + LocalizationService.Get("BtnExportMinutes");
        SearchBox.ToolTip = LocalizationService.Get("HistorySearchPlaceholder");
        UpdatePlayButton();

        LoadFiles();
    }

    private void LoadFiles()
    {
        _allFiles.Clear();
        _bodyCache.Clear();
        _allFiles.AddRange(_historyService.ListRecentFiles(100));
        ApplyFilter();
    }

    private string ReadCachedBody(string path)
    {
        if (_bodyCache.TryGetValue(path, out var cached))
        {
            return cached;
        }

        try
        {
            var text = File.ReadAllText(path, Encoding.UTF8);
            _bodyCache[path] = text;
            return text;
        }
        catch
        {
            return string.Empty;
        }
    }

    private void ApplyFilter()
    {
        var query = SearchBox.Text?.Trim() ?? string.Empty;
        FilesList.Items.Clear();

        foreach (var path in _allFiles)
        {
            var name = Path.GetFileName(path);
            if (!string.IsNullOrEmpty(query))
            {
                var matchesName = name.Contains(query, StringComparison.OrdinalIgnoreCase);
                var matchesBody = !matchesName && ReadCachedBody(path).Contains(query, StringComparison.OrdinalIgnoreCase);

                if (!matchesName && !matchesBody)
                {
                    continue;
                }
            }

            FilesList.Items.Add(new ListBoxItem { Tag = path, Content = name });
        }

        if (FilesList.Items.Count > 0)
        {
            FilesList.SelectedIndex = 0;
        }
        else
        {
            PreviewBox.Text = string.Empty;
        }
    }

    private string? SelectedHistoryPath =>
        FilesList.SelectedItem is ListBoxItem { Tag: string path } ? path : null;

    private void OnSearchChanged(object sender, TextChangedEventArgs e) => ApplyFilter();

    private void OnFileSelected(object sender, SelectionChangedEventArgs e)
    {
        if (SelectedHistoryPath is { } path && File.Exists(path))
        {
            PreviewBox.Text = ReadCachedBody(path);
        }
    }

    private void OnDeleteClick(object sender, RoutedEventArgs e)
    {
        if (SelectedHistoryPath is { } path && File.Exists(path))
        {
            try { File.Delete(path); } catch { }
            LoadFiles();
        }
    }

    private void OnCopyClick(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrEmpty(PreviewBox.Text))
        {
            System.Windows.Clipboard.SetText(PreviewBox.Text);
        }
    }

    // ---------------------------------------------------------------- WAV replay

    /// <summary>
    /// Finds the WAV recording belonging to a history file (<c>yyyy-MM-dd_HHmmss*.md</c>):
    /// first a <c>session_yyyy-MM-dd_HHmm*.wav</c> prefix match, otherwise the recording whose start time
    /// is closest to the session time within <see cref="MaxWavMatchGap"/>. Returns null when nothing matches.
    /// </summary>
    public static string? FindMatchingWav(string historyFilePath, IEnumerable<string> wavFiles)
    {
        if (!TryParseTimestamp(Path.GetFileNameWithoutExtension(historyFilePath), out var sessionTime))
        {
            return null;
        }

        var candidates = wavFiles.ToList();
        var prefix = WavPrefix + sessionTime.ToString("yyyy-MM-dd_HHmm", CultureInfo.InvariantCulture);
        var exact = candidates
            .Where(f => Path.GetFileName(f).StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault();
        if (exact is not null)
        {
            return exact;
        }

        // History files are stamped when the session ends, so a recording that started before that moment
        // is preferred over a later one (which more likely belongs to the next session).
        string? bestBefore = null;
        string? bestAny = null;
        var bestBeforeGap = TimeSpan.MaxValue;
        var bestAnyGap = TimeSpan.MaxValue;
        foreach (var file in candidates)
        {
            var name = Path.GetFileNameWithoutExtension(file);
            if (!name.StartsWith(WavPrefix, StringComparison.OrdinalIgnoreCase) ||
                !TryParseTimestamp(name[WavPrefix.Length..], out var recordedAt))
            {
                continue;
            }

            var gap = (sessionTime - recordedAt).Duration();
            if (gap > MaxWavMatchGap)
            {
                continue;
            }

            if (recordedAt <= sessionTime && gap < bestBeforeGap)
            {
                bestBefore = file;
                bestBeforeGap = gap;
            }

            if (gap < bestAnyGap)
            {
                bestAny = file;
                bestAnyGap = gap;
            }
        }

        return bestBefore ?? bestAny;
    }

    private static bool TryParseTimestamp(string name, out DateTime timestamp)
    {
        timestamp = default;
        return name.Length >= HistoryTimestampFormat.Length &&
               DateTime.TryParseExact(
                   name[..HistoryTimestampFormat.Length],
                   HistoryTimestampFormat,
                   CultureInfo.InvariantCulture,
                   DateTimeStyles.None,
                   out timestamp);
    }

    private void OnPlayWavClick(object sender, RoutedEventArgs e)
    {
        if (_wavOutput is not null)
        {
            StopWav();
            return;
        }

        var wavPath = ResolveWavForSelection();
        if (wavPath is null)
        {
            return;
        }

        NAudio.Wave.AudioFileReader? reader = null;
        NAudio.Wave.WaveOutEvent? output = null;
        try
        {
            reader = new NAudio.Wave.AudioFileReader(wavPath);
            output = new NAudio.Wave.WaveOutEvent();
            output.Init(reader);
            output.PlaybackStopped += OnWavPlaybackStopped;
            _wavReader = reader;
            _wavOutput = output;
            output.Play();
        }
        catch (Exception ex)
        {
            if (output is not null)
            {
                output.PlaybackStopped -= OnWavPlaybackStopped;
                output.Dispose();
            }

            reader?.Dispose();
            _wavOutput = null;
            _wavReader = null;
            DiagnosticsService.Log("History", $"WAV playback failed: {ex.Message}");
            ToastService.Show(LocalizationService.Get("HistoryTitle"), $"{LocalizationService.Get("StateError")}: {ex.Message}");
        }

        UpdatePlayButton();
    }

    private string? ResolveWavForSelection()
    {
        var recordingsDir = AudioService.DefaultRecordingsDirectory;
        if (SelectedHistoryPath is { } historyPath && Directory.Exists(recordingsDir))
        {
            try
            {
                var match = FindMatchingWav(historyPath, Directory.EnumerateFiles(recordingsDir, "*.wav"));
                if (match is not null)
                {
                    return match;
                }
            }
            catch (Exception ex)
            {
                DiagnosticsService.Log("History", $"WAV lookup failed: {ex.Message}");
            }
        }

        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = LocalizationService.Get("WavPickTitle"),
            Filter = "WAV (*.wav)|*.wav",
            InitialDirectory = Directory.Exists(recordingsDir) ? recordingsDir : string.Empty
        };
        return dlg.ShowDialog(this) == true ? dlg.FileName : null;
    }

    private void OnWavPlaybackStopped(object? sender, NAudio.Wave.StoppedEventArgs e)
    {
        // Raised when the file ends (or the device fails); only tear down the output that raised it.
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (ReferenceEquals(sender, _wavOutput))
            {
                StopWav();
            }
        }));
    }

    private void StopWav()
    {
        var output = _wavOutput;
        var reader = _wavReader;
        _wavOutput = null;
        _wavReader = null;

        if (output is not null)
        {
            output.PlaybackStopped -= OnWavPlaybackStopped;
            try { output.Stop(); } catch (Exception ex) { DiagnosticsService.Log("History", ex.Message); }
            output.Dispose();
        }

        reader?.Dispose();
        UpdatePlayButton();
    }

    private void UpdatePlayButton()
    {
        PlayWavButton.Content = _wavOutput is null
            ? "▶ " + LocalizationService.Get("BtnPlayWav")
            : "⏹ " + LocalizationService.Get("BtnStopWav");
    }

    // ---------------------------------------------------------------- Meeting minutes

    private void OnExportMinutesClick(object sender, RoutedEventArgs e)
    {
        var baseName = SelectedHistoryPath is { } path
            ? Path.GetFileNameWithoutExtension(path)
            : DateTime.Now.ToString(HistoryTimestampFormat, CultureInfo.InvariantCulture);

        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Filter = "Markdown (*.md)|*.md",
            DefaultExt = ".md",
            FileName = baseName + "_minutes.md"
        };
        if (dlg.ShowDialog(this) != true)
        {
            return;
        }

        try
        {
            File.WriteAllText(dlg.FileName, HistoryService.FormatMeetingMinutes(PreviewBox.Text), Encoding.UTF8);
            ToastService.Show("📋 " + LocalizationService.Get("BtnExportMinutes"),
                LocalizationService.Get("MinutesSaved", Path.GetFileName(dlg.FileName)));
        }
        catch (Exception ex)
        {
            DiagnosticsService.Log("History", $"Minutes export failed: {ex.Message}");
            ToastService.Show("📋 " + LocalizationService.Get("BtnExportMinutes"), $"{LocalizationService.Get("StateError")}: {ex.Message}");
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        StopWav();
        base.OnClosed(e);
    }
}
