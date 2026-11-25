using System.IO;
using System.Text;
using System.Text.Json;
using GeminiLiveWidget.Models;

namespace GeminiLiveWidget.Services;

/// <summary>
/// Tracks daily and cumulative Gemini Live usage, persisting to %LocalAppData%\GeminiLiveWidget\usage.json.
/// </summary>
public sealed class UsageTrackerService
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private readonly object _lock = new();
    private readonly string _usagePath;
    private readonly Func<DateTime> _clock;
    private UsageStats _stats;
    private DateTime _lastDiskWrite = DateTime.MinValue;

    public event Action<UsageStats>? UsageUpdated;

    public UsageTrackerService(string? baseDirectory = null, Func<DateTime>? clock = null)
    {
        _clock = clock ?? (() => DateTime.Now);
        var dir = baseDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "GeminiLiveWidget");
        Directory.CreateDirectory(dir);
        _usagePath = Path.Combine(dir, "usage.json");
        _stats = Load();
        EnsureToday();
    }

    public UsageStats GetSnapshot()
    {
        lock (_lock)
        {
            EnsureToday();
            return new UsageStats
            {
                Date = _stats.Date,
                TotalSeconds = _stats.TotalSeconds,
                PromptTokens = _stats.PromptTokens,
                ResponseTokens = _stats.ResponseTokens,
                TotalTokens = _stats.TotalTokens,
                ImagesSent = _stats.ImagesSent,
                TextMessagesSent = _stats.TextMessagesSent,
                EstimatedAudioBytesSent = _stats.EstimatedAudioBytesSent,
                EstimatedAudioBytesReceived = _stats.EstimatedAudioBytesReceived,
                CumulativeTokens = _stats.CumulativeTokens,
                DailyHistory = _stats.DailyHistory.Select(d => new DailyUsageEntry
                {
                    Date = d.Date,
                    PromptTokens = d.PromptTokens,
                    ResponseTokens = d.ResponseTokens,
                    TotalTokens = d.TotalTokens,
                    TotalSeconds = d.TotalSeconds
                }).ToList()
            };
        }
    }

    public void RecordUsageMetadata(int promptTokens, int responseTokens, int totalTokens)
    {
        lock (_lock)
        {
            EnsureToday();
            var pt = Math.Max(0, promptTokens);
            var rt = Math.Max(0, responseTokens);
            var tt = totalTokens > 0 ? totalTokens : pt + rt;

            _stats.PromptTokens += pt;
            _stats.ResponseTokens += rt;
            _stats.TotalTokens += tt;
            _stats.CumulativeTokens += tt;
            SaveLocked(force: true);
        }
        UsageUpdated?.Invoke(GetSnapshot());
    }

    public void RecordAudioSent(int bytes)
    {
        if (bytes <= 0) return;
        lock (_lock)
        {
            EnsureToday();
            _stats.EstimatedAudioBytesSent += bytes;
            SaveLocked(force: false);
        }
    }

    public void RecordAudioReceived(int bytes)
    {
        if (bytes <= 0) return;
        lock (_lock)
        {
            EnsureToday();
            _stats.EstimatedAudioBytesReceived += bytes;
            SaveLocked(force: false);
        }
    }

    public void RecordImageSent()
    {
        lock (_lock)
        {
            EnsureToday();
            _stats.ImagesSent++;
            SaveLocked(force: true);
        }
        UsageUpdated?.Invoke(GetSnapshot());
    }

    public void RecordTextSent()
    {
        lock (_lock)
        {
            EnsureToday();
            _stats.TextMessagesSent++;
            SaveLocked(force: true);
        }
        UsageUpdated?.Invoke(GetSnapshot());
    }

    public void AddActiveSeconds(int seconds)
    {
        if (seconds <= 0) return;
        lock (_lock)
        {
            EnsureToday();
            _stats.TotalSeconds += seconds;
            SaveLocked(force: false);
        }
        UsageUpdated?.Invoke(GetSnapshot());
    }

    public void ResetToday()
    {
        lock (_lock)
        {
            var today = _clock().ToString("yyyy-MM-dd");
            _stats = new UsageStats
            {
                Date = today,
                CumulativeTokens = _stats.CumulativeTokens,
                DailyHistory = _stats.DailyHistory
            };
            SaveLocked(force: true);
        }
        UsageUpdated?.Invoke(GetSnapshot());
    }

    public void Flush()
    {
        lock (_lock)
        {
            SaveLocked(force: true);
        }
    }

    public string FormatSummary() => FormatSummary(GetSnapshot());

    public static string FormatSummary(UsageStats snap)
    {
        var minutes = snap.TotalSeconds / 60;
        return LocalizationService.Get("UsageFormat", snap.TotalTokens.ToString("N0"), minutes, snap.ImagesSent);
    }

    public static decimal EstimateCostUsd(long promptTokens, long responseTokens)
    {
        // Approximate Gemini Flash Live blended reference rates ($0.35 / 1M input, $1.50 / 1M output)
        return (promptTokens * 0.00000035m) + (responseTokens * 0.00000150m);
    }

    private void EnsureToday()
    {
        var today = _clock().ToString("yyyy-MM-dd");
        if (!string.Equals(_stats.Date, today, StringComparison.Ordinal))
        {
            if (_stats.TotalTokens > 0 || _stats.TotalSeconds > 0)
            {
                _stats.DailyHistory.Add(new DailyUsageEntry
                {
                    Date = _stats.Date,
                    PromptTokens = _stats.PromptTokens,
                    ResponseTokens = _stats.ResponseTokens,
                    TotalTokens = _stats.TotalTokens,
                    TotalSeconds = _stats.TotalSeconds
                });
                if (_stats.DailyHistory.Count > 14)
                {
                    _stats.DailyHistory.RemoveRange(0, _stats.DailyHistory.Count - 14);
                }
            }

            _stats.Date = today;
            _stats.TotalSeconds = 0;
            _stats.PromptTokens = 0;
            _stats.ResponseTokens = 0;
            _stats.TotalTokens = 0;
            _stats.ImagesSent = 0;
            _stats.TextMessagesSent = 0;
            _stats.EstimatedAudioBytesSent = 0;
            _stats.EstimatedAudioBytesReceived = 0;
            SaveLocked(force: true);
        }
    }

    private UsageStats Load()
    {
        if (!File.Exists(_usagePath)) return new UsageStats();
        try
        {
            var json = File.ReadAllText(_usagePath, Encoding.UTF8);
            return JsonSerializer.Deserialize<UsageStats>(json, JsonOptions) ?? new UsageStats();
        }
        catch
        {
            return new UsageStats();
        }
    }

    private void SaveLocked(bool force)
    {
        var now = _clock();
        if (!force && (now - _lastDiskWrite).TotalSeconds < 10)
        {
            return;
        }

        _lastDiskWrite = now;
        try
        {
            var json = JsonSerializer.Serialize(_stats, JsonOptions);
            File.WriteAllText(_usagePath, json, Encoding.UTF8);
        }
        catch
        {
            // Ignore disk write errors
        }
    }
}
