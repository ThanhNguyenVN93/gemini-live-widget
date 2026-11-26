using System.Net.Http;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using GeminiLiveWidget.Models;
using GeminiLiveWidget.Services;

namespace GeminiLiveWidget.Views;

public partial class SettingsWindow : Window
{
    private const string DefaultModel = "models/gemini-2.5-flash-native-audio-preview-12-2025";
    public const int MaxRetentionDays = 3650;
    private static readonly TimeSpan PreviewTimeout = TimeSpan.FromSeconds(8);
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };

    /// <summary>Built-in system-instruction presets (display name, prompt).</summary>
    internal static readonly IReadOnlyList<(string Name, string Prompt)> BuiltInPresets =
    [
        ("Mặc định Tiếng Việt",
            "Trả lời ngắn gọn, súc tích, tự nhiên bằng tiếng Việt, không đọc ký tự markdown."),
        ("Tự động theo ngôn ngữ nói",
            "Luôn trả lời bằng chính ngôn ngữ mà người dùng vừa nói (Việt hoặc Anh). Ngắn gọn, tự nhiên, không đọc ký tự markdown."),
        ("Dev Helper",
            "Bạn là trợ lý lập trình senior. Giải thích ngắn gọn, đi thẳng vào vấn đề, nêu nguyên nhân và cách sửa cụ thể. Khi nói về code, đọc tên hàm/biến rõ ràng, không đọc ký tự markdown."),
        ("Luyện nói Tiếng Anh",
            "You are a friendly English speaking coach. Reply in simple, natural English, keep answers short, gently correct the user's grammar and pronunciation mistakes, then ask a follow-up question to keep the conversation going."),
        ("Phiên dịch song ngữ",
            "Bạn là phiên dịch viên song ngữ Việt - Anh. Nếu người dùng nói tiếng Việt, hãy dịch sang tiếng Anh; nếu nói tiếng Anh, hãy dịch sang tiếng Việt. Chỉ đọc bản dịch, không giải thích thêm.")
    ];

    private readonly AppSettings _settings;
    private readonly SettingsStore _store;
    private readonly UsageTrackerService? _usageTracker;
    private bool _isPreviewing;
    private bool _isLoadingValues;
    private AudioService? _micTestAudio;
    private AudioService? _speakerTestAudio;

    public event Action<AppSettings>? SettingsSaved;

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    public SettingsWindow(AppSettings settings, SettingsStore store, UsageTrackerService? usageTracker = null)
    {
        InitializeComponent();
        _settings = settings;
        _store = store;
        _usageTracker = usageTracker;

        ApplyLabels();
        PopulateOptions();
        LoadValues();
        RefreshUsageSummary();

        if (usageTracker is not null)
        {
            usageTracker.UsageUpdated += OnUsageUpdated;
            Closed += (_, _) => usageTracker.UsageUpdated -= OnUsageUpdated;
        }
        else
        {
            ResetUsageButton.IsEnabled = false;
            UsageDashboardButton.IsEnabled = false;
        }

        Loaded += OnWindowLoaded;
    }

    private void OnUsageUpdated(UsageStats stats) =>
        Dispatcher.BeginInvoke(RefreshUsageSummary);

    private void RefreshUsageSummary()
    {
        if (_usageTracker is null)
        {
            UsageSummaryText.Text = string.Empty;
            return;
        }

        var snap = _usageTracker.GetSnapshot();
        var cost = UsageTrackerService.EstimateCostUsd(snap.PromptTokens, snap.ResponseTokens);
        UsageSummaryText.Text = UsageTrackerService.FormatSummary(snap) +
            "\n" + LocalizationService.Get("CostEstimateFormat",
                snap.PromptTokens.ToString("N0"),
                snap.ResponseTokens.ToString("N0"),
                cost);
    }

    private void OnResetUsageClick(object sender, RoutedEventArgs e)
    {
        _usageTracker?.ResetToday();
        RefreshUsageSummary();
    }

    private void OnUsageDashboardClick(object sender, RoutedEventArgs e)
    {
        if (_usageTracker is null)
        {
            return;
        }

        new UsageDashboardWindow(_usageTracker) { Owner = this }.Show();
    }

    /// <summary>
    /// Parses the Custom Quick Actions box: one <c>Label | Prompt</c> per line (split on the first '|').
    /// Blank lines and lines missing a label or prompt are skipped.
    /// </summary>
    public static List<QuickActionItem> ParseCustomQuickActions(string? text)
    {
        var result = new List<QuickActionItem>();
        if (string.IsNullOrWhiteSpace(text))
        {
            return result;
        }

        foreach (var rawLine in text.ReplaceLineEndings("\n").Split('\n'))
        {
            var sep = rawLine.IndexOf('|', StringComparison.Ordinal);
            if (sep <= 0)
            {
                continue;
            }

            var label = rawLine[..sep].Trim();
            var prompt = rawLine[(sep + 1)..].Trim();
            if (label.Length > 0 && prompt.Length > 0)
            {
                result.Add(new QuickActionItem(label, prompt));
            }
        }

        return result;
    }

    /// <summary>Serializes custom quick actions back to the <c>Label | Prompt</c> per-line text format.</summary>
    public static string FormatCustomQuickActions(IEnumerable<QuickActionItem>? actions) =>
        string.Join(Environment.NewLine, (actions ?? Enumerable.Empty<QuickActionItem>())
            .Where(a => a is not null && !string.IsNullOrWhiteSpace(a.Label) && !string.IsNullOrWhiteSpace(a.Prompt))
            .Select(a => $"{a.Label.Trim()} | {a.Prompt.Trim()}"));

    private void OnPresetSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isLoadingValues)
        {
            return;
        }

        if (PresetBox.SelectedItem is ComboBoxItem { Tag: string prompt })
        {
            SystemPromptBox.Text = prompt;
        }
    }

    private void OnWindowLoaded(object sender, RoutedEventArgs e)
    {
        // When opened from the system tray the window may not get real foreground activation,
        // which prevents Vietnamese IMEs (UniKey/EVKey) from attaching to text inputs.
        Activate();
        WindowEffectsService.ApplyAcrylicBackdrop(this, _settings.EnableAcrylicBlur);
        var handle = new WindowInteropHelper(this).Handle;
        if (handle != IntPtr.Zero)
        {
            SetForegroundWindow(handle);
        }
    }

    private void SetStatus(string text) => StatusText.Text = text;

    private void ApplyLabels()
    {
        Title = LocalizationService.Get("SettingsTitle");
        LblApiKey.Text = LocalizationService.Get("LblApiKey");
        LblModel.Text = LocalizationService.Get("LblModel");
        LblVoice.Text = LocalizationService.Get("LblVoice");
        LblSystemPrompt.Text = LocalizationService.Get("LblSystemPrompt");
        LblInputDevice.Text = LocalizationService.Get("LblInputDevice");
        LblOutputDevice.Text = LocalizationService.Get("LblOutputDevice");
        LblToggleHotkey.Text = LocalizationService.Get("LblToggleHotkey");
        LblMuteHotkey.Text = LocalizationService.Get("LblMuteHotkey");
        LblScreenHotkey.Text = LocalizationService.Get("LblScreenHotkey");
        LblLanguage.Text = LocalizationService.Get("LblLanguage");
        LblPresets.Text = LocalizationService.Get("LblPresets");
        LblUsageStats.Text = LocalizationService.Get("LblUsageStats");
        ResetUsageButton.Content = LocalizationService.Get("BtnResetUsage");
        UsageDashboardButton.Content = "📊 " + LocalizationService.Get("BtnUsageDashboard");
        SetWrappedLabel(AutoHideFullscreenBox, "LblAutoHideFullscreen");
        SetWrappedLabel(HotCornerBox, "LblHotCorner");
        SetWrappedLabel(DockTranscriptBox, "LblDockTranscript");
        LblCustomQuickActions.Text = LocalizationService.Get("LblCustomQuickActions");
        GoogleSearchBox.Content = LocalizationService.Get("LblGoogleSearch");
        GoogleSearchBox.ToolTip = LocalizationService.Get("TipGoogleSearch");
        AutoReconnectBox.Content = LocalizationService.Get("LblAutoReconnect");
        AutoReconnectBox.ToolTip = LocalizationService.Get("TipAutoReconnect");
        StartWithWindowsBox.Content = LocalizationService.Get("LblStartWithWindows");
        StartWithWindowsBox.ToolTip = LocalizationService.Get("TipStartWithWindows");
        SetWrappedLabel(SilenceGateBox, "LblSilenceGate");
        SilenceGateBox.ToolTip = LocalizationService.Get("TipSilenceGate");
        SetWrappedLabel(VolumeDuckingBox, "LblVolumeDucking");
        VolumeDuckingBox.ToolTip = LocalizationService.Get("TipVolumeDucking");
        SetWrappedLabel(SoundCuesBox, "LblSoundCues");
        SoundCuesBox.ToolTip = LocalizationService.Get("TipSoundCues");
        SetWrappedLabel(SystemAudioBox, "LblCaptureSystemAudio");
        SystemAudioBox.ToolTip = LocalizationService.Get("TipCaptureSystemAudio");
        SetWrappedLabel(ActiveWindowBox, "LblCaptureActiveWindow");
        ActiveWindowBox.ToolTip = LocalizationService.Get("TipCaptureActiveWindow");
        SetWrappedLabel(LocalToolsBox, "LblEnableLocalTools");
        LocalToolsBox.ToolTip = LocalizationService.Get("TipEnableLocalTools");
        SetWrappedLabel(SubtitlesBox, "LblShowSubtitles");
        SubtitlesBox.ToolTip = LocalizationService.Get("TipShowSubtitles");
        SetWrappedLabel(MiniOrbBox, "LblMiniOrb");
        MiniOrbBox.ToolTip = LocalizationService.Get("TipMiniOrb");
        SetWrappedLabel(PushToTalkBox, "LblPushToTalk");
        PushToTalkBox.ToolTip = LocalizationService.Get("TipPushToTalk");
        SetWrappedLabel(DictationModeBox, "LblDictationMode");
        DictationModeBox.ToolTip = LocalizationService.Get("TipDictationMode");
        SetWrappedLabel(SnapToEdgeBox, "LblSnapToEdge");
        SnapToEdgeBox.ToolTip = LocalizationService.Get("TipSnapToEdge");
        SetWrappedLabel(WakeWordBox, "LblWakeWord");
        WakeWordBox.ToolTip = LocalizationService.Get("TipWakeWord");
        SetWrappedLabel(CallAwareMuteBox, "LblCallAwareMute");
        CallAwareMuteBox.ToolTip = LocalizationService.Get("TipCallAwareMute");
        LblQuickAskHotkey.Text = LocalizationService.Get("LblQuickAskHotkey");
        LblTheme.Text = LocalizationService.Get("LblTheme");
        LblOpacity.Text = LocalizationService.Get("LblOpacity");
        LblKnowledgeFolder.Text = LocalizationService.Get("LblKnowledgeFolder");
        LblObsidianVault.Text = LocalizationService.Get("LblObsidianVault");
        LblPinnedContext.Text = LocalizationService.Get("LblPinnedContext");
        SetWrappedLabel(CompactPillBox, "LblCompactPill");
        CompactPillBox.ToolTip = LocalizationService.Get("TipCompactPill");
        SetWrappedLabel(ContextPersonaBox, "LblContextPersona");
        ContextPersonaBox.ToolTip = LocalizationService.Get("TipContextPersona");
        LblWebhookUrl.Text = LocalizationService.Get("LblWebhookUrl");
        LblSilenceThreshold.Text = LocalizationService.Get("LblSilenceThreshold");
        LblBackupKeys.Text = LocalizationService.Get("LblBackupKeys");
        SetWrappedLabel(ExcludeCaptureBox, "LblExcludeCapture");
        ExcludeCaptureBox.ToolTip = LocalizationService.Get("TipExcludeCapture");
        SetWrappedLabel(AcrylicBlurBox, "LblAcrylicBlur");
        AcrylicBlurBox.ToolTip = LocalizationService.Get("TipAcrylicBlur");
        LblPlaybackSpeed.Text = LocalizationService.Get("LblPlaybackSpeed");
        LblRewriteHotkey.Text = LocalizationService.Get("LblRewriteHotkey");
        LblQuickActionHotkey.Text = LocalizationService.Get("LblQuickActionHotkey");
        LblQuickNoteHotkey.Text = LocalizationService.Get("LblQuickNoteHotkey");
        SetWrappedLabel(AutoThemeBox, "LblAutoTheme");
        SetWrappedLabel(SilentModeBox, "LblSilentMode");
        SetWrappedLabel(AutoDimBox, "LblAutoDim");
        LblVocabulary.Text = LocalizationService.Get("LblVocabulary");
        LblRetentionDays.Text = LocalizationService.Get("LblRetentionDays");
        LblOcrHotkey.Text = LocalizationService.Get("LblOcrHotkey");
        LblTranslateHotkey.Text = LocalizationService.Get("LblTranslateHotkey");
        ResetPromptButton.ToolTip = LocalizationService.Get("BtnResetPrompt");
        TestMicButton.Content = "🎙 " + LocalizationService.Get("BtnTestMic");
        TestSpeakerButton.Content = "🔊 " + LocalizationService.Get("BtnTestSpeaker");
        BrowseKnowledgeButton.Content = LocalizationService.Get("BtnBrowse");
        BrowseObsidianButton.Content = LocalizationService.Get("BtnBrowse");
        ExportConfigButton.Content = LocalizationService.Get("BtnExportConfig");
        ImportConfigButton.Content = LocalizationService.Get("BtnImportConfig");
        DiagnosticsButton.Content = "🩺 " + LocalizationService.Get("BtnDiagnostics");
        SaveButton.Content = LocalizationService.Get("BtnSave");
        CancelButton.Content = LocalizationService.Get("BtnCancel");
        FetchModelsButton.ToolTip = LocalizationService.Get("BtnFetchModels");
        PreviewVoiceButton.Content = "🔊 " + LocalizationService.Get("BtnPreviewVoice");
    }

    private static void SetWrappedLabel(System.Windows.Controls.CheckBox box, string key)
    {
        var text = LocalizationService.Get(key);
        box.Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap };
        box.ToolTip = text;
    }

    private void PopulateOptions()
    {
        ModelBox.Items.Add(DefaultModel);
        ModelBox.Items.Add("models/gemini-2.5-flash-native-audio-preview-09-2025");

        foreach (var voice in new[] { "Aoede", "Kore", "Puck", "Charon", "Fenrir", "Leda", "Orus", "Zephyr" })
        {
            VoiceBox.Items.Add(voice);
        }

        foreach (var (name, prompt) in BuiltInPresets)
        {
            PresetBox.Items.Add(new ComboBoxItem { Tag = prompt, Content = name, ToolTip = prompt });
        }

        InputDeviceBox.Items.Add(new ComboBoxItem { Tag = -1, Content = LocalizationService.Get("DefaultDevice") });
        foreach (var dev in AudioService.GetInputDevices())
        {
            InputDeviceBox.Items.Add(new ComboBoxItem { Tag = dev.Index, Content = dev.Name });
        }

        OutputDeviceBox.Items.Add(new ComboBoxItem { Tag = -1, Content = LocalizationService.Get("DefaultDevice") });
        foreach (var dev in AudioService.GetOutputDevices())
        {
            OutputDeviceBox.Items.Add(new ComboBoxItem { Tag = dev.Index, Content = dev.Name });
        }
    }

    private void LoadValues()
    {
        _isLoadingValues = true;
        try
        {
            LoadValuesCore();
        }
        finally
        {
            _isLoadingValues = false;
        }
    }

    private void LoadValuesCore()
    {
        ApiKeyBox.Password = SettingsStore.DecryptApiKey(_settings.EncryptedApiKey);
        BackupKeysBox.Text = SettingsStore.DecryptApiKey(_settings.EncryptedBackupApiKeys);
        ModelBox.Text = _settings.Model;
        VoiceBox.SelectedItem = _settings.Voice;
        if (VoiceBox.SelectedIndex < 0)
        {
            VoiceBox.SelectedIndex = 0;
        }

        SystemPromptBox.Text = _settings.SystemInstruction;
        ToggleHotkeyBox.Text = _settings.ToggleHotkey;
        MuteHotkeyBox.Text = _settings.MuteHotkey;
        ScreenHotkeyBox.Text = _settings.ScreenCaptureHotkey;
        StartWithWindowsBox.IsChecked = _settings.StartWithWindows;
        GoogleSearchBox.IsChecked = _settings.EnableGoogleSearch;
        AutoReconnectBox.IsChecked = _settings.AutoReconnect;
        SilenceGateBox.IsChecked = _settings.EnableSilenceGate;
        VolumeDuckingBox.IsChecked = _settings.EnableVolumeDucking;
        SoundCuesBox.IsChecked = _settings.EnableSoundCues;
        SystemAudioBox.IsChecked = _settings.CaptureSystemAudio;
        ActiveWindowBox.IsChecked = _settings.CaptureActiveWindowOnly;
        LocalToolsBox.IsChecked = _settings.EnableLocalTools;
        SubtitlesBox.IsChecked = _settings.ShowSubtitles;
        MiniOrbBox.IsChecked = _settings.MiniOrbMode;
        PushToTalkBox.IsChecked = _settings.PushToTalk;
        DictationModeBox.IsChecked = _settings.DictationMode;
        SnapToEdgeBox.IsChecked = _settings.SnapToEdge;
        WakeWordBox.IsChecked = _settings.EnableWakeWord;
        CallAwareMuteBox.IsChecked = _settings.EnableCallAwareMute;
        QuickAskHotkeyBox.Text = _settings.QuickAskHotkey;
        OpacitySlider.Value = Math.Clamp(_settings.WindowOpacity, 0.5, 1.0);
        KnowledgeFolderBox.Text = _settings.KnowledgeBaseFolder;
        ObsidianVaultBox.Text = _settings.ObsidianVaultPath;
        PinnedContextBox.Text = _settings.PinnedContext;
        CompactPillBox.IsChecked = _settings.CompactPillMode;
        ContextPersonaBox.IsChecked = _settings.EnableContextPersona;
        SilenceThresholdSlider.Value = Math.Clamp(_settings.SilenceGateThreshold, 0.005f, 0.10f);
        WebhookUrlBox.Text = _settings.WebhookUrl;
        ExcludeCaptureBox.IsChecked = _settings.ExcludeFromCapture;
        AcrylicBlurBox.IsChecked = _settings.EnableAcrylicBlur;
        RewriteHotkeyBox.Text = _settings.RewriteHotkey;
        QuickActionHotkeyBox.Text = _settings.QuickActionHotkey;
        QuickNoteHotkeyBox.Text = _settings.QuickNoteHotkey;
        AutoThemeBox.IsChecked = _settings.AutoTheme;
        SilentModeBox.IsChecked = _settings.SilentMode;
        AutoDimBox.IsChecked = _settings.AutoDimWhenIdle;
        VocabularyBox.Text = _settings.CustomVocabulary;
        RetentionDaysBox.Text = Math.Clamp(_settings.RetentionDays, 0, MaxRetentionDays).ToString(System.Globalization.CultureInfo.InvariantCulture);
        OcrHotkeyBox.Text = _settings.OcrHotkey;
        TranslateHotkeyBox.Text = _settings.TranslateHotkey;
        AutoHideFullscreenBox.IsChecked = _settings.AutoHideFullscreen;
        HotCornerBox.IsChecked = _settings.EnableHotCorner;
        DockTranscriptBox.IsChecked = _settings.DockTranscriptToPill;
        CustomQuickActionsBox.Text = FormatCustomQuickActions(_settings.CustomQuickActions);
        SelectByTag(PlaybackSpeedBox, _settings.PlaybackSpeed.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture));
        SelectByTag(ThemeBox, _settings.Theme);

        // Highlight the preset matching the current prompt (if any) without overwriting it.
        PresetBox.SelectedItem = PresetBox.Items.OfType<ComboBoxItem>()
            .FirstOrDefault(i => i.Tag is string p && string.Equals(p, _settings.SystemInstruction, StringComparison.Ordinal));

        SelectByTag(InputDeviceBox, _settings.InputDeviceIndex);
        SelectByTag(OutputDeviceBox, _settings.OutputDeviceIndex);
        SelectByTag(LanguageBox, _settings.Language);
    }

    private static void SelectByTag<T>(System.Windows.Controls.ComboBox box, T tagValue)
    {
        foreach (var item in box.Items.OfType<ComboBoxItem>())
        {
            if (item.Tag is T typed && EqualityComparer<T>.Default.Equals(typed, tagValue))
            {
                box.SelectedItem = item;
                return;
            }
        }

        if (box.Items.Count > 0)
        {
            box.SelectedIndex = 0;
        }
    }

    private void OnSaveClick(object sender, RoutedEventArgs e)
    {
        _settings.EncryptedApiKey = SettingsStore.EncryptApiKey(ApiKeyBox.Password);
        _settings.EncryptedBackupApiKeys = SettingsStore.EncryptApiKey(BackupKeysBox.Text);
        _settings.Model = string.IsNullOrWhiteSpace(ModelBox.Text)
            ? DefaultModel
            : ModelBox.Text.Trim();
        _settings.Voice = VoiceBox.SelectedItem?.ToString() ?? "Aoede";
        _settings.SystemInstruction = SystemPromptBox.Text.Trim();
        _settings.ToggleHotkey = ToggleHotkeyBox.Text.Trim();
        _settings.MuteHotkey = MuteHotkeyBox.Text.Trim();
        _settings.ScreenCaptureHotkey = ScreenHotkeyBox.Text.Trim();
        _settings.StartWithWindows = StartWithWindowsBox.IsChecked == true;
        _settings.EnableGoogleSearch = GoogleSearchBox.IsChecked == true;
        _settings.AutoReconnect = AutoReconnectBox.IsChecked == true;
        _settings.EnableSilenceGate = SilenceGateBox.IsChecked == true;
        _settings.EnableVolumeDucking = VolumeDuckingBox.IsChecked == true;
        _settings.EnableSoundCues = SoundCuesBox.IsChecked == true;
        _settings.CaptureSystemAudio = SystemAudioBox.IsChecked == true;
        _settings.CaptureActiveWindowOnly = ActiveWindowBox.IsChecked == true;
        _settings.EnableLocalTools = LocalToolsBox.IsChecked == true;
        _settings.ShowSubtitles = SubtitlesBox.IsChecked == true;
        _settings.MiniOrbMode = MiniOrbBox.IsChecked == true;
        _settings.PushToTalk = PushToTalkBox.IsChecked == true;
        _settings.DictationMode = DictationModeBox.IsChecked == true;
        _settings.SnapToEdge = SnapToEdgeBox.IsChecked == true;
        _settings.EnableWakeWord = WakeWordBox.IsChecked == true;
        _settings.EnableCallAwareMute = CallAwareMuteBox.IsChecked == true;
        _settings.QuickAskHotkey = QuickAskHotkeyBox.Text.Trim();
        _settings.WindowOpacity = Math.Clamp(OpacitySlider.Value, 0.5, 1.0);
        _settings.KnowledgeBaseFolder = KnowledgeFolderBox.Text.Trim();
        _settings.ObsidianVaultPath = ObsidianVaultBox.Text.Trim();
        _settings.PinnedContext = PinnedContextBox.Text.Trim();
        _settings.CompactPillMode = CompactPillBox.IsChecked == true;
        _settings.EnableContextPersona = ContextPersonaBox.IsChecked == true;
        _settings.SilenceGateThreshold = (float)Math.Clamp(SilenceThresholdSlider.Value, 0.005, 0.10);
        _settings.WebhookUrl = WebhookUrlBox.Text.Trim();
        _settings.ExcludeFromCapture = ExcludeCaptureBox.IsChecked == true;
        _settings.EnableAcrylicBlur = AcrylicBlurBox.IsChecked == true;
        _settings.RewriteHotkey = RewriteHotkeyBox.Text.Trim();
        _settings.QuickActionHotkey = QuickActionHotkeyBox.Text.Trim();
        _settings.QuickNoteHotkey = QuickNoteHotkeyBox.Text.Trim();
        _settings.AutoTheme = AutoThemeBox.IsChecked == true;
        _settings.SilentMode = SilentModeBox.IsChecked == true;
        _settings.AutoDimWhenIdle = AutoDimBox.IsChecked == true;
        _settings.CustomVocabulary = VocabularyBox.Text.Trim();
        _settings.RetentionDays = ParseRetentionDays(RetentionDaysBox.Text, _settings.RetentionDays);
        _settings.OcrHotkey = OcrHotkeyBox.Text.Trim();
        _settings.TranslateHotkey = TranslateHotkeyBox.Text.Trim();
        _settings.AutoHideFullscreen = AutoHideFullscreenBox.IsChecked == true;
        _settings.EnableHotCorner = HotCornerBox.IsChecked == true;
        _settings.DockTranscriptToPill = DockTranscriptBox.IsChecked == true;
        _settings.CustomQuickActions = ParseCustomQuickActions(CustomQuickActionsBox.Text);
        if (PlaybackSpeedBox.SelectedItem is ComboBoxItem speedItem && speedItem.Tag is string speedStr &&
            double.TryParse(speedStr, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var speed))
        {
            _settings.PlaybackSpeed = speed;
        }
        if (ThemeBox.SelectedItem is ComboBoxItem themeItem && themeItem.Tag is string theme)
        {
            _settings.Theme = theme;
        }

        if (InputDeviceBox.SelectedItem is ComboBoxItem inItem && inItem.Tag is int inIdx)
        {
            _settings.InputDeviceIndex = inIdx;
        }

        if (OutputDeviceBox.SelectedItem is ComboBoxItem outItem && outItem.Tag is int outIdx)
        {
            _settings.OutputDeviceIndex = outIdx;
        }

        if (LanguageBox.SelectedItem is ComboBoxItem langItem && langItem.Tag is string lang)
        {
            _settings.Language = lang;
        }

        _store.Save(_settings);
        SettingsSaved?.Invoke(_settings);
        Close();
    }

    private void OnCancelClick(object sender, RoutedEventArgs e) => Close();

    /// <summary>Parses the retention-days box; 0 disables auto-clean. Invalid input keeps <paramref name="fallback"/>.</summary>
    public static int ParseRetentionDays(string? text, int fallback) =>
        int.TryParse(text?.Trim(), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var days)
            ? Math.Clamp(days, 0, MaxRetentionDays)
            : fallback;

    private void OnRetentionDaysPreviewTextInput(object sender, System.Windows.Input.TextCompositionEventArgs e)
    {
        e.Handled = !e.Text.All(char.IsAsciiDigit);
    }

    /// <summary>Restores the built-in default Vietnamese system instruction.</summary>
    private void OnResetPromptClick(object sender, RoutedEventArgs e)
    {
        SystemPromptBox.Text = new AppSettings().SystemInstruction;
        PresetBox.SelectedItem = PresetBox.Items.OfType<ComboBoxItem>()
            .FirstOrDefault(i => i.Tag is string p && string.Equals(p, SystemPromptBox.Text, StringComparison.Ordinal));
    }

    private async void OnFetchModelsClick(object sender, RoutedEventArgs e)
    {
        var apiKey = ApiKeyBox.Password.Trim();
        if (string.IsNullOrEmpty(apiKey))
        {
            SetStatus(LocalizationService.Get("NoApiKey"));
            return;
        }

        FetchModelsButton.IsEnabled = false;
        try
        {
            var json = await Http.GetStringAsync(GeminiLiveProtocol.BuildModelsListUri(apiKey));
            var models = GeminiLiveProtocol.ParseLiveModels(json);

            var currentText = ModelBox.Text;
            ModelBox.Items.Clear();
            foreach (var model in models)
            {
                ModelBox.Items.Add(model);
            }

            if (ModelBox.Items.Count == 0)
            {
                ModelBox.Items.Add(DefaultModel);
            }

            ModelBox.Text = string.IsNullOrWhiteSpace(currentText) ? ModelBox.Items[0]?.ToString() ?? DefaultModel : currentText;
            SetStatus(LocalizationService.Get("ModelsLoaded", models.Count));
        }
        catch (Exception ex)
        {
            // Never surface the request URI (it contains the API key).
            var message = ex is HttpRequestException { StatusCode: { } status }
                ? $"HTTP {(int)status}"
                : ex.GetType().Name;
            SetStatus(LocalizationService.Get("ModelsLoadFailed", message));
        }
        finally
        {
            FetchModelsButton.IsEnabled = true;
        }
    }

    private async void OnPreviewVoiceClick(object sender, RoutedEventArgs e)
    {
        if (_isPreviewing)
        {
            return;
        }

        var apiKey = ApiKeyBox.Password.Trim();
        if (string.IsNullOrEmpty(apiKey))
        {
            SetStatus(LocalizationService.Get("NoApiKey"));
            return;
        }

        var model = string.IsNullOrWhiteSpace(ModelBox.Text) ? DefaultModel : ModelBox.Text.Trim();
        var voice = VoiceBox.SelectedItem?.ToString() ?? "Aoede";
        var outputIndex = OutputDeviceBox.SelectedItem is ComboBoxItem { Tag: int outIdx } ? outIdx : _settings.OutputDeviceIndex;

        _isPreviewing = true;
        PreviewVoiceButton.IsEnabled = false;
        SetStatus(LocalizationService.Get("PreviewingVoice"));

        using var timeoutCts = new CancellationTokenSource(PreviewTimeout);
        var turnDone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        string? error = null;

        var client = new GeminiLiveClient();
        var audio = new AudioService { IsMuted = true };
        client.AudioReceived += audio.EnqueuePlaybackAudio;
        client.TurnCompleted += () => turnDone.TrySetResult();
        client.ErrorOccurred += msg =>
        {
            error ??= msg;
            turnDone.TrySetResult();
        };
        client.Disconnected += () => turnDone.TrySetResult();

        try
        {
            // Playback only: preview must work even when no microphone is available.
            audio.StartPlaybackOnly(outputIndex);
            await client.ConnectAsync(apiKey, model, voice, string.Empty, timeoutCts.Token);
            await client.SendTextPromptAsync(LocalizationService.Get("PreviewVoicePrompt"));

            await turnDone.Task.WaitAsync(timeoutCts.Token);

            // Let buffered audio finish playing, still bounded by the overall timeout.
            while (audio.HasBufferedPlaybackAudio && !timeoutCts.IsCancellationRequested)
            {
                await Task.Delay(100, CancellationToken.None);
            }
        }
        catch (OperationCanceledException)
        {
            // 8s timeout reached: stop playback.
        }
        catch (Exception ex)
        {
            error ??= ex.Message;
        }
        finally
        {
            client.AudioReceived -= audio.EnqueuePlaybackAudio;
            try { await client.DisconnectAsync(); } catch { }
            client.Dispose();
            audio.Dispose();

            _isPreviewing = false;
            PreviewVoiceButton.IsEnabled = true;
            SetStatus(error is null ? string.Empty : $"{LocalizationService.Get("StateError")}: {error}");
        }
    }

    private int SelectedInputDeviceIndex =>
        InputDeviceBox.SelectedItem is ComboBoxItem { Tag: int idx } ? idx : _settings.InputDeviceIndex;

    private int SelectedOutputDeviceIndex =>
        OutputDeviceBox.SelectedItem is ComboBoxItem { Tag: int idx } ? idx : _settings.OutputDeviceIndex;

    /// <summary>Toggles a live microphone level meter for the currently selected input device.</summary>
    private void OnTestMicClick(object sender, RoutedEventArgs e)
    {
        if (_micTestAudio is not null)
        {
            StopMicTest();
            return;
        }

        var audio = new AudioService();
        audio.MicLevelChanged += OnMicTestLevel;
        try
        {
            audio.Start(SelectedInputDeviceIndex, SelectedOutputDeviceIndex);
            _micTestAudio = audio;
            TestMicButton.Content = "⏹ " + LocalizationService.Get("BtnTestMic");
            SetStatus(string.Empty);
        }
        catch (Exception ex)
        {
            audio.MicLevelChanged -= OnMicTestLevel;
            audio.Dispose();
            SetStatus($"{LocalizationService.Get("StateError")}: {ex.Message}");
        }
    }

    private void OnMicTestLevel(float level) =>
        Dispatcher.BeginInvoke(() =>
        {
            if (_micTestAudio is not null)
            {
                MicTestMeter.Value = Math.Clamp(level * 100.0, 0, 100);
            }
        });

    private void StopMicTest()
    {
        var audio = _micTestAudio;
        _micTestAudio = null;
        if (audio is not null)
        {
            audio.MicLevelChanged -= OnMicTestLevel;
            audio.Dispose();
        }

        MicTestMeter.Value = 0;
        TestMicButton.Content = "🎙 " + LocalizationService.Get("BtnTestMic");
    }

    /// <summary>Plays a short three-note chime on the currently selected output device.</summary>
    private async void OnTestSpeakerClick(object sender, RoutedEventArgs e)
    {
        if (_speakerTestAudio is not null)
        {
            return;
        }

        var audio = new AudioService();
        _speakerTestAudio = audio;
        TestSpeakerButton.IsEnabled = false;
        try
        {
            audio.StartPlaybackOnly(SelectedOutputDeviceIndex);
            foreach (var freq in new[] { 523.25, 659.25, 783.99 })
            {
                audio.EnqueuePlaybackAudio(AudioService.GenerateTestTonePcm24k(freq, 220));
            }

            var deadline = DateTime.UtcNow.AddSeconds(3);
            while (_speakerTestAudio == audio && audio.HasBufferedPlaybackAudio && DateTime.UtcNow < deadline)
            {
                await Task.Delay(100);
            }

            // Let the output device's latency buffer drain.
            await Task.Delay(150);
        }
        catch (Exception ex)
        {
            SetStatus($"{LocalizationService.Get("StateError")}: {ex.Message}");
        }
        finally
        {
            if (_speakerTestAudio == audio)
            {
                _speakerTestAudio = null;
            }

            audio.Dispose();
            TestSpeakerButton.IsEnabled = true;
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        StopMicTest();
        _speakerTestAudio?.Dispose();
        _speakerTestAudio = null;
        base.OnClosed(e);
    }

    private void OnBrowseKnowledgeClick(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFolderDialog();
        if (dlg.ShowDialog(this) == true)
        {
            KnowledgeFolderBox.Text = dlg.FolderName;
        }
    }

    private void OnBrowseObsidianClick(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFolderDialog();
        if (dlg.ShowDialog(this) == true)
        {
            ObsidianVaultBox.Text = dlg.FolderName;
        }
    }

    private void OnHotkeyPreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (sender is not System.Windows.Controls.TextBox box) return;
        e.Handled = true;

        var key = e.Key == System.Windows.Input.Key.System ? e.SystemKey : e.Key;
        if (key is System.Windows.Input.Key.LeftAlt or System.Windows.Input.Key.RightAlt
            or System.Windows.Input.Key.LeftCtrl or System.Windows.Input.Key.RightCtrl
            or System.Windows.Input.Key.LeftShift or System.Windows.Input.Key.RightShift
            or System.Windows.Input.Key.LWin or System.Windows.Input.Key.RWin)
        {
            return;
        }

        var mods = System.Windows.Input.Keyboard.Modifiers;
        var parts = new List<string>();
        if (mods.HasFlag(System.Windows.Input.ModifierKeys.Control)) parts.Add("Ctrl");
        if (mods.HasFlag(System.Windows.Input.ModifierKeys.Alt)) parts.Add("Alt");
        if (mods.HasFlag(System.Windows.Input.ModifierKeys.Shift)) parts.Add("Shift");
        if (mods.HasFlag(System.Windows.Input.ModifierKeys.Windows)) parts.Add("Win");
        parts.Add(key.ToString());
        box.Text = string.Join("+", parts);
    }

    private void OnExportConfigClick(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Filter = "JSON (*.json)|*.json",
            FileName = "gemini-live-widget-config.json"
        };
        if (dlg.ShowDialog(this) != true) return;

        var json = System.Text.Json.JsonSerializer.Serialize(_settings, new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
        var node = System.Text.Json.Nodes.JsonNode.Parse(json);
        if (node is System.Text.Json.Nodes.JsonObject obj)
        {
            obj["EncryptedApiKey"] = "";
            obj["EncryptedBackupApiKeys"] = "";
        }
        System.IO.File.WriteAllText(dlg.FileName, node?.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }) ?? json);
    }

    private void OnImportConfigClick(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog { Filter = "JSON (*.json)|*.json" };
        if (dlg.ShowDialog(this) != true) return;

        try
        {
            var json = System.IO.File.ReadAllText(dlg.FileName);
            var imported = System.Text.Json.JsonSerializer.Deserialize<AppSettings>(json);
            if (imported is null) return;
            _settings.Model = imported.Model;
            _settings.Voice = imported.Voice;
            _settings.SystemInstruction = imported.SystemInstruction;
            _settings.Language = imported.Language;
            _settings.ToggleHotkey = imported.ToggleHotkey;
            _settings.MuteHotkey = imported.MuteHotkey;
            _settings.ScreenCaptureHotkey = imported.ScreenCaptureHotkey;
            _settings.QuickAskHotkey = imported.QuickAskHotkey;
            _settings.RewriteHotkey = imported.RewriteHotkey;
            _settings.QuickActionHotkey = imported.QuickActionHotkey;
            _settings.QuickNoteHotkey = imported.QuickNoteHotkey;
            _settings.OcrHotkey = imported.OcrHotkey;
            _settings.TranslateHotkey = imported.TranslateHotkey;
            _settings.AlwaysOnTop = imported.AlwaysOnTop;
            _settings.StartWithWindows = imported.StartWithWindows;
            _settings.EnableGoogleSearch = imported.EnableGoogleSearch;
            _settings.AutoReconnect = imported.AutoReconnect;
            _settings.EnableSilenceGate = imported.EnableSilenceGate;
            _settings.SilenceGateThreshold = imported.SilenceGateThreshold;
            _settings.EnableVolumeDucking = imported.EnableVolumeDucking;
            _settings.EnableSoundCues = imported.EnableSoundCues;
            _settings.CaptureSystemAudio = imported.CaptureSystemAudio;
            _settings.CaptureActiveWindowOnly = imported.CaptureActiveWindowOnly;
            _settings.EnableLocalTools = imported.EnableLocalTools;
            _settings.ShowSubtitles = imported.ShowSubtitles;
            _settings.MiniOrbMode = imported.MiniOrbMode;
            _settings.PushToTalk = imported.PushToTalk;
            _settings.DictationMode = imported.DictationMode;
            _settings.SnapToEdge = imported.SnapToEdge;
            _settings.EnableWakeWord = imported.EnableWakeWord;
            _settings.EnableCallAwareMute = imported.EnableCallAwareMute;
            _settings.Theme = imported.Theme;
            _settings.WindowOpacity = imported.WindowOpacity;
            _settings.KnowledgeBaseFolder = imported.KnowledgeBaseFolder;
            _settings.ObsidianVaultPath = imported.ObsidianVaultPath;
            _settings.PinnedContext = imported.PinnedContext;
            _settings.CompactPillMode = imported.CompactPillMode;
            _settings.EnableContextPersona = imported.EnableContextPersona;
            _settings.WebhookUrl = imported.WebhookUrl;
            _settings.ExcludeFromCapture = imported.ExcludeFromCapture;
            _settings.EnableAcrylicBlur = imported.EnableAcrylicBlur;
            _settings.PlaybackSpeed = imported.PlaybackSpeed;
            _settings.TranscriptSideBySide = imported.TranscriptSideBySide;
            _settings.AutoTheme = imported.AutoTheme;
            _settings.SilentMode = imported.SilentMode;
            _settings.AutoDimWhenIdle = imported.AutoDimWhenIdle;
            _settings.CustomVocabulary = imported.CustomVocabulary;
            _settings.RetentionDays = imported.RetentionDays;
            _settings.AutoHideFullscreen = imported.AutoHideFullscreen;
            _settings.EnableHotCorner = imported.EnableHotCorner;
            _settings.DockTranscriptToPill = imported.DockTranscriptToPill;
            _settings.CustomQuickActions = imported.CustomQuickActions ?? new();
            LoadValues();
        }
        catch (Exception ex)
        {
            SetStatus(ex.Message);
        }
    }

    private void OnDiagnosticsClick(object sender, RoutedEventArgs e)
    {
        new DiagnosticsWindow().Show();
    }
}
