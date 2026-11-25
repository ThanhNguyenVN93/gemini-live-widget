namespace GeminiLiveWidget.Models;

/// <summary>
/// User-configurable settings persisted locally (with DPAPI-encrypted API key).
/// </summary>
public sealed class AppSettings
{
    public string EncryptedApiKey { get; set; } = string.Empty;
    public string Model { get; set; } = "models/gemini-2.5-flash-native-audio-preview-12-2025";
    public string Voice { get; set; } = "Aoede";
    public string SystemInstruction { get; set; } =
        "Trả lời ngắn gọn, súc tích, tự nhiên bằng tiếng Việt, không đọc ký tự markdown.";

    public string Language { get; set; } = "vi";

    public int InputDeviceIndex { get; set; } = -1;
    public int OutputDeviceIndex { get; set; } = -1;

    public string ToggleHotkey { get; set; } = "Ctrl+Alt+G";
    public string MuteHotkey { get; set; } = "Alt+M";
    public string ScreenCaptureHotkey { get; set; } = "Alt+S";
    public string QuickAskHotkey { get; set; } = "Alt+Q";

    public bool AlwaysOnTop { get; set; } = true;
    public bool StartWithWindows { get; set; } = false;
    public double? WindowLeft { get; set; }
    public double? WindowTop { get; set; }

    public bool EnableGoogleSearch { get; set; } = true;
    public bool AutoReconnect { get; set; } = true;
    public int DailyTokenWarningLimit { get; set; } = 500_000;

    public bool EnableSilenceGate { get; set; } = false;
    public float SilenceGateThreshold { get; set; } = 0.02f;
    public bool EnableVolumeDucking { get; set; } = false;
    public bool EnableSoundCues { get; set; } = true;
    public bool CaptureSystemAudio { get; set; } = false;
    public bool CaptureActiveWindowOnly { get; set; } = false;
    public bool EnableLocalTools { get; set; } = false;
    public bool ShowSubtitles { get; set; } = false;
    public bool MiniOrbMode { get; set; } = false;
    public bool PushToTalk { get; set; } = false;

    // Batch 1 & 2 additions
    public bool DictationMode { get; set; } = false;
    public bool SnapToEdge { get; set; } = true;
    public bool EnableWakeWord { get; set; } = false;
    public string WakeWordPhrase { get; set; } = "Hey Gemini";
    public bool EnableCallAwareMute { get; set; } = false;
    public string Theme { get; set; } = "DarkGlass";
    public double WindowOpacity { get; set; } = 0.92;
    public string KnowledgeBaseFolder { get; set; } = string.Empty;
    public string ObsidianVaultPath { get; set; } = string.Empty;
    public string PinnedContext { get; set; } = string.Empty;
    public bool CompactPillMode { get; set; } = false;
    public bool EnableContextPersona { get; set; } = false;
    public string WebhookUrl { get; set; } = string.Empty;

    public string EncryptedBackupApiKeys { get; set; } = string.Empty;
    public bool ExcludeFromCapture { get; set; } = true;
    public bool EnableAcrylicBlur { get; set; } = true;
    public double PlaybackSpeed { get; set; } = 1.0;
    public string RewriteHotkey { get; set; } = "Alt+R";

    public double? TranscriptLeft { get; set; }
    public double? TranscriptTop { get; set; }
    public double? TranscriptWidth { get; set; }
    public double? TranscriptHeight { get; set; }
    public bool TranscriptSideBySide { get; set; }
    public string QuickActionHotkey { get; set; } = "Alt+A";
    public string QuickNoteHotkey { get; set; } = "Alt+N";

    // 15-feature pack (Pass 1)
    public bool AutoTheme { get; set; } = false;
    public bool SilentMode { get; set; } = false;
    public bool AutoDimWhenIdle { get; set; } = false;
    public string CustomVocabulary { get; set; } = string.Empty;
    public int RetentionDays { get; set; } = 30;
    public string OcrHotkey { get; set; } = "Alt+Shift+C";
    public string TranslateHotkey { get; set; } = "Alt+T";

    // Pass 1: fullscreen auto-hide, hot corner, docked transcript, custom quick actions
    public bool AutoHideFullscreen { get; set; } = false;
    public bool EnableHotCorner { get; set; } = false;
    public bool DockTranscriptToPill { get; set; } = true;
    public List<QuickActionItem> CustomQuickActions { get; set; } = new();
}

/// <summary>A user-defined Quick Action (Alt+A menu) entry.</summary>
public sealed record QuickActionItem(string Label, string Prompt);
