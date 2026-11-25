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

    /// <summary>
    /// Deletes files in <paramref name="directory"/> (top level only) whose last write time is older than
    /// <paramref name="retentionDays"/> days. Returns the number of files deleted. No-op when
    /// <paramref name="retentionDays"/> &lt;= 0 or the directory does not exist. Per-file failures are skipped.
    /// </summary>
    public static int CleanupOldFiles(string directory, int retentionDays, string searchPattern = "*.*")
    {
        if (retentionDays <= 0 || string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
        {
            return 0;
        }

        var cutoff = DateTime.Now.AddDays(-retentionDays);
        var deleted = 0;
        try
        {
            foreach (var file in Directory.EnumerateFiles(directory, searchPattern, SearchOption.TopDirectoryOnly))
            {
                try
                {
                    if (File.GetLastWriteTime(file) < cutoff)
                    {
                        File.Delete(file);
                        deleted++;
                    }
                }
                catch
                {
                    // Locked / in-use / permission denied: skip this file.
                }
            }
        }
        catch
        {
            // Enumeration failed (e.g. directory removed mid-scan): return what we managed.
        }

        return deleted;
    }

    /// <summary>
    /// Wraps a transcript in a structured Meeting Minutes Markdown template
    /// (Date, Summary &amp; Decisions, Action Items, Full Transcript).
    /// </summary>
    public static string FormatMeetingMinutes(string transcript, DateTime? timestamp = null)
    {
        var t = timestamp ?? DateTime.Now;
        var body = string.IsNullOrWhiteSpace(transcript) ? "_(empty)_" : transcript.Trim();

        var sb = new StringBuilder();
        sb.AppendLine("# Meeting Minutes");
        sb.AppendLine();
        sb.Append("**Date:** ").AppendLine(t.ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture));
        sb.AppendLine();
        sb.AppendLine("## Summary & Decisions");
        sb.AppendLine();
        sb.AppendLine("- ");
        sb.AppendLine();
        sb.AppendLine("## Action Items");
        sb.AppendLine();
        sb.AppendLine("- [ ] ");
        sb.AppendLine();
        sb.AppendLine("## Full Transcript");
        sb.AppendLine();
        sb.AppendLine(body);
        return sb.ToString();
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
