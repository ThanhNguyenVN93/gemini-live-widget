namespace GeminiLiveWidget.Models;

/// <summary>
/// Tracks daily and cumulative token, audio, image, and cost usage metrics.
/// </summary>
public sealed class UsageStats
{
    public string Date { get; set; } = DateTime.Now.ToString("yyyy-MM-dd");
    public int TotalSeconds { get; set; }
    public long PromptTokens { get; set; }
    public long ResponseTokens { get; set; }
    public long TotalTokens { get; set; }
    public int ImagesSent { get; set; }
    public int TextMessagesSent { get; set; }
    public long EstimatedAudioBytesSent { get; set; }
    public long EstimatedAudioBytesReceived { get; set; }

    public long CumulativeTokens { get; set; }
    public List<DailyUsageEntry> DailyHistory { get; set; } = new();
}

public sealed class DailyUsageEntry
{
    public string Date { get; set; } = string.Empty;
    public long PromptTokens { get; set; }
    public long ResponseTokens { get; set; }
    public long TotalTokens { get; set; }
    public int TotalSeconds { get; set; }
}
