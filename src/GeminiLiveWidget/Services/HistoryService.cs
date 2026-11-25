using System.IO;
using System.Text;

namespace GeminiLiveWidget.Services;

/// <summary>
/// Persists completed live session transcripts as Markdown files and exports to Obsidian Daily Notes.
/// </summary>
public sealed class HistoryService
{
    private readonly string _historyDir;
    private readonly Func<DateTime> _clock;

    public HistoryService(string? baseDirectory = null, Func<DateTime>? clock = null)
    {
        _clock = clock ?? (() => DateTime.Now);
        _historyDir = baseDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "GeminiLiveWidget",
            "history");
    }

    public string HistoryDirectory => _historyDir;

    public string? SaveSession(string transcriptContent)
    {
        if (string.IsNullOrWhiteSpace(transcriptContent))
        {
            return null;
        }

        try
        {
            Directory.CreateDirectory(_historyDir);
            var now = _clock();
            var baseName = now.ToString("yyyy-MM-dd_HHmmss");
            var path = Path.Combine(_historyDir, baseName + ".md");
            var suffix = 2;
            while (File.Exists(path))
            {
                path = Path.Combine(_historyDir, $"{baseName}_{suffix}.md");
                suffix++;
            }

            File.WriteAllText(path, transcriptContent, Encoding.UTF8);
            return path;
        }
        catch
        {
            return null;
        }
    }

    public IReadOnlyList<string> ListRecentFiles(int maxCount = 20)
    {
        if (!Directory.Exists(_historyDir) || maxCount <= 0)
        {
            return Array.Empty<string>();
        }

        try
        {
            return Directory.EnumerateFiles(_historyDir, "*.md")
                .OrderByDescending(f => f, StringComparer.OrdinalIgnoreCase)
                .Take(maxCount)
                .ToList();
        }
        catch
        {
            return Array.Empty<string>();
        }
    }

    public static string? AppendToObsidianDailyNote(string vaultPath, string transcriptContent, DateTime? date = null)
    {
        if (string.IsNullOrWhiteSpace(vaultPath) || string.IsNullOrWhiteSpace(transcriptContent))
        {
            return null;
        }

        try
        {
            var d = date ?? DateTime.Now;
            var dailyDir = Directory.Exists(Path.Combine(vaultPath, "Daily Notes"))
                ? Path.Combine(vaultPath, "Daily Notes")
                : vaultPath;
            Directory.CreateDirectory(dailyDir);

            var notePath = Path.Combine(dailyDir, d.ToString("yyyy-MM-dd") + ".md");
            var section = $"\n## Gemini Live ({d:HH:mm:ss})\n\n{transcriptContent.Trim()}\n";
            File.AppendAllText(notePath, section, Encoding.UTF8);
            return notePath;
        }
        catch
        {
            return null;
        }
    }
}
