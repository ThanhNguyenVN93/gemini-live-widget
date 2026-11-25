using System.Text;
using System.Text.RegularExpressions;

namespace GeminiLiveWidget.Services;

/// <summary>
/// In-memory ring-buffer diagnostics logger with automatic API-key redaction.
/// </summary>
public static partial class DiagnosticsService
{
    private const int MaxEntries = 300;
    private static readonly object LockObj = new();
    private static readonly Queue<string> Entries = new();

    public static event Action? LogUpdated;

    [GeneratedRegex(@"key=[^&\s]+", RegexOptions.IgnoreCase)]
    private static partial Regex ApiKeyQueryRegex();

    [GeneratedRegex(@"AIza[0-9A-Za-z\-_]{20,}")]
    private static partial Regex ApiKeyLiteralRegex();

    public static void Log(string category, string message)
    {
        var sanitized = Redact(message);
        var line = $"[{DateTime.Now:HH:mm:ss}] [{category}] {sanitized}";
        lock (LockObj)
        {
            Entries.Enqueue(line);
            while (Entries.Count > MaxEntries)
            {
                Entries.Dequeue();
            }
        }
        LogUpdated?.Invoke();
    }

    public static string Redact(string text)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        var s = ApiKeyQueryRegex().Replace(text, "key=***");
        return ApiKeyLiteralRegex().Replace(s, "AIza***");
    }

    public static string GetAllText()
    {
        lock (LockObj)
        {
            var sb = new StringBuilder();
            foreach (var entry in Entries)
            {
                sb.AppendLine(entry);
            }
            return sb.ToString();
        }
    }

    public static void Clear()
    {
        lock (LockObj)
        {
            Entries.Clear();
        }
        LogUpdated?.Invoke();
    }
}
