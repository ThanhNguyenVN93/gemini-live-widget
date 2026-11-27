using System.IO;
using System.Reflection;
using System.Text;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using GeminiLiveWidget.Models;
using GeminiLiveWidget.Services;

namespace GeminiLiveWidget.Views;

public partial class FloatingWidgetWindow : Window
{
    private AppSettings _settings;
    private readonly SettingsStore _settingsStore;
    private readonly AudioService _audioService;
    private readonly GeminiLiveClient _liveClient;
    private readonly DispatcherTimer _waveTimer;
    private readonly UpdateService _updateService = new();
    private readonly TranscriptWindow _transcriptWindow;
    private readonly SubtitleWindow _subtitleWindow;
    private readonly UsageTrackerService _usageTracker;
    private readonly HistoryService _historyService = new();
    private readonly VolumeDuckingService _volumeDucking = new();
    private readonly WakeWordService _wakeWordService = new();
    private readonly DispatcherTimer _activeTimer;
    private readonly DispatcherTimer _liveVisionTimer;
    private readonly DispatcherTimer _callCheckTimer;
    private readonly StringBuilder _dictationBuffer = new();
    private readonly DispatcherTimer _transcriptBoundsSaveTimer;
    private readonly StringBuilder _quickNoteBuffer = new();
    private readonly ClipboardHistoryService _clipboardHistory = new();
    private readonly DispatcherTimer _screenWatchTimer;
    private HistoryWindow? _historyWindow;

    // Fullscreen auto-hide: true while the pill is hidden because a fullscreen app took the foreground.
    private bool _hiddenByFullscreen;
    private bool _wasForegroundFullscreen;

    // Hot corner: consecutive watch ticks with the cursor parked in the top-right corner.
    private int _hotCornerTicks;
    private QuickActionWindow? _quickActionWindow;
    private int _activeKeyIndex;
    private System.Timers.Timer? _pomodoroTimer;

    // Region Watch: when set, Live Vision captures only this screen rectangle (physical pixels).
    private System.Drawing.Rectangle? _watchRegion;

    // Quick Note: one-shot dictation session whose user transcript is saved to history.
    private TaskCompletionSource? _quickNoteDone;
    private volatile bool _quickNoteActive;

    // Suppresses transcript bounds persistence while the window is positioned programmatically.
    private bool _positioningTranscript;

    // Auto-dim: last time (Environment.TickCount64) the mouse was over the pill or a session was active.
    private long _lastMouseMoveOrActiveTick = Environment.TickCount64;
    private bool _isDimmed;

    // Countdown badge (Pomodoro 🍅 / reminder ⏰) shown on the pill status text.
    private DateTime? _countdownEndUtc;
    private string _countdownIcon = "🍅";

    private const int MaxReconnectAttempts = 3;
    private const int QuickNoteMaxSeconds = 60;
    private const int OnboardingToastMs = 15000;
    private const int PomodoroToastMs = 10000;
    private const int ResultToastMs = 10000;
    private const int MaxToastChars = 600;
    private const int OcrMaxWidth = 2560;
    private const long OcrQuality = 90L;
    private const double DimmedOpacity = 0.35;
    private const long AutoDimDelayMs = 5000;
    private const string OcrPrompt = "Extract all visible text and tables accurately. Output ONLY the extracted text.";
    private const string TranslatePrompt =
        "Translate the following text to natural Vietnamese (or to English if it is already Vietnamese). Output ONLY the translation:";
    private const string QuickNoteInstruction =
        "You are a silent note-taking assistant. The user is dictating a short note. Do not answer it; reply only with the single word OK.";
    private const double PillWidth = 420;
    private const double PillHeight = 62;
    private const double OrbSize = 54;
    private const int MaxDroppedFiles = 5;
    private const int LiveVisionMaxWidth = 1024;
    private const long LiveVisionQuality = 60L;
    private const int ScreenWatchIntervalMs = 450;
    private const int HotCornerSizePx = 12;
    private const int HotCornerTicksRequired = 2;
    private const int ClipboardMenuMaxChars = 60;

    /// <summary>~800ms of 16kHz 16-bit silence sent after push-to-talk release so server VAD ends the turn.</summary>
    private static readonly byte[] PushToTalkSilenceTail = new byte[16000 * 2 * 8 / 10];
    private static readonly int OwnProcessId = Environment.ProcessId;
    private static readonly double[] WaveScales = [0.45, 0.75, 1.0, 0.75, 0.45];

    private static readonly SolidColorBrush WaveListeningBrush = CreateFrozenBrush("#38BDF8");
    private static readonly SolidColorBrush WaveSpeakingBrush = CreateFrozenBrush("#34D399");
    private static readonly SolidColorBrush StateHiddenBrush = CreateFrozenBrush("#475569");
    private static readonly SolidColorBrush StateIdleBrush = CreateFrozenBrush("#64748B");
    private static readonly SolidColorBrush StateConnectingBrush = CreateFrozenBrush("#F59E0B");
    private static readonly SolidColorBrush StateListeningBrush = CreateFrozenBrush("#3B82F6");
    private static readonly SolidColorBrush StateSpeakingBrush = CreateFrozenBrush("#10B981");
    private static readonly SolidColorBrush StateErrorBrush = CreateFrozenBrush("#EF4444");
    private static readonly SolidColorBrush MicActiveBrush = CreateFrozenBrush("#663B82F6");
    private static readonly SolidColorBrush MicIdleBrush = CreateFrozenBrush("#1FFFFFFF");
    private static readonly SolidColorBrush MicIdleLightBrush = CreateFrozenBrush("#220F172A");

    private static SolidColorBrush CreateFrozenBrush(string hex)
    {
        var brush = new SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(hex));
        brush.Freeze();
        return brush;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    private WidgetState _state = WidgetState.Idle;
    private float _currentLevel;
    private string? _lastError;

    // True while the user wants a live session (set on start, cleared on explicit stop).
    private bool _sessionWanted;
    // Tăng mỗi lần ToggleLiveSessionAsync bắt đầu một lượt kết nối MỚI. _sessionWanted một mình
    // không đủ: Bắt đầu→Dừng→Bắt đầu lại nhanh trong lúc lượt đầu còn đang await thì _sessionWanted
    // bị bật lại true bởi lượt thứ ba, khiến lượt đầu (đã lỗi thời) vượt qua check và tự gọi
    // ConnectAsync, phá luôn kết nối vừa mở của lượt mới. So attemptId để chỉ đúng lượt hiện hành
    // mới được tiếp tục.
    private int _connectAttemptId;
    private bool _isReconnecting;
    private int _reconnectAttempts;

    // Session bookkeeping (history auto-save, sound cues, live vision).
    private bool _sessionActive;
    private int? _sessionParagraphStart;

    private bool _isDucked;
    private bool _serverTurnDone;
    private bool _liveVisionEnabled;
    private bool _visionBusy;
    private bool _pttHeld;
    private bool _orbPeek;
    private double? _leftBeforeExpand;

    private readonly StringBuilder _subtitleBuffer = new();
    private bool? _subtitleIsUser;

    public event Action? SettingsRequested;

    public FloatingWidgetWindow(
        AppSettings settings,
        SettingsStore settingsStore,
        AudioService audioService,
        GeminiLiveClient liveClient,
        UsageTrackerService usageTracker)
    {
        InitializeComponent();

        _settings = settings;
        _settingsStore = settingsStore;
        _audioService = audioService;
        _liveClient = liveClient;
        _usageTracker = usageTracker;

        // Created after this window so the widget stays Application.MainWindow; hidden by default.
        _transcriptWindow = new TranscriptWindow();
        _transcriptWindow.TextSubmitted += OnTranscriptTextSubmitted;
        _transcriptWindow.HistoryRequested += OpenHistory;
        _transcriptWindow.RecordToggled += OnRecordToggled;
        _transcriptWindow.ObsidianExportRequested += OnObsidianExportRequested;
        _transcriptWindow.SummaryRequested += OnMeetingSummaryRequested;
        _transcriptWindow.Cleared += () =>
        {
            if (_sessionParagraphStart.HasValue)
            {
                _sessionParagraphStart = 0;
            }
        };
        _transcriptWindow.UpdateUsage(_usageTracker.GetSnapshot(), _settings.DailyTokenWarningLimit);
        _usageTracker.UsageUpdated += stats => Dispatcher.BeginInvoke(() =>
            _transcriptWindow.UpdateUsage(stats, _settings.DailyTokenWarningLimit));

        _transcriptBoundsSaveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _transcriptBoundsSaveTimer.Tick += (_, _) => SaveTranscriptBounds();
        RestoreTranscriptLayout();
        _transcriptWindow.SideBySideChanged += enabled =>
        {
            _settings.TranscriptSideBySide = enabled;
            _settingsStore.Save(_settings);
        };
        _transcriptWindow.LocationChanged += (_, _) => OnTranscriptBoundsChanged();
        _transcriptWindow.SizeChanged += (_, e) =>
        {
            // Ignore the initial layout pass (0x0 -> actual size) when the window is first shown.
            if (e.PreviousSize.Width > 0 && e.PreviousSize.Height > 0)
            {
                OnTranscriptBoundsChanged();
            }
        };

        _subtitleWindow = new SubtitleWindow();

        ApplyLayoutMode();
        ApplyTheme();
        ApplyWindowEffects();
        LocalToolsService.ConfiguredWebhookUrl = _settings.WebhookUrl;
        RestorePosition();
        Topmost = _settings.AlwaysOnTop;
        ApplyAudioOptions();
        RefreshTooltips();
        SetState(WidgetState.Idle);

        _wakeWordService.WakeTriggered += () => Dispatcher.BeginInvoke(new Action(async () =>
        {
            _wakeWordService.Stop();
            if (!_liveClient.IsConnected && _state == WidgetState.Idle)
            {
                await ToggleLiveSessionAsync();
            }
        }));
        if (_settings.EnableWakeWord)
        {
            _wakeWordService.Start(_settings.InputDeviceIndex);
        }

        LocalToolsService.ReminderScheduled += OnReminderScheduled;
        LocalToolsService.ReminderFired += msg => Dispatcher.BeginInvoke(() =>
        {
            if (_countdownIcon == "⏰" && _countdownEndUtc is { } end && end <= DateTime.UtcNow.AddSeconds(1))
            {
                _countdownEndUtc = null;
            }

            SoundCueService.PlayCue(CueType.Connected, _settings.EnableSoundCues);
            StatusText.Text = LocalizationService.Get("ReminderFired", msg);
            ToastService.Show("⏰ " + LocalizationService.Get("AppTitle"), LocalizationService.Get("ReminderFired", msg), PomodoroToastMs);
        });

        _callCheckTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _callCheckTimer.Tick += (_, _) =>
        {
            if (_settings.EnableCallAwareMute && _liveClient.IsConnected && !_audioService.IsMuted && CallDetectorService.IsCallAppRunning())
            {
                _audioService.IsMuted = true;
                UpdateMuteVisual();
                StatusText.Text = LocalizationService.Get("Muted");
            }
        };
        _callCheckTimer.Start();

        Microsoft.Win32.SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
        Microsoft.Win32.SystemEvents.SessionSwitch += OnSessionSwitch;
        Microsoft.Win32.SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;

        Loaded += (_, _) => ApplyWindowEffects();
        _transcriptWindow.Loaded += (_, _) => ApplyWindowEffects();
        _subtitleWindow.Loaded += (_, _) => ApplyWindowEffects();

        if (string.IsNullOrWhiteSpace(SettingsStore.DecryptApiKey(_settings.EncryptedApiKey)))
        {
            ToastService.Show(
                "👋 " + LocalizationService.Get("AppTitle"),
                LocalizationService.Get("OnboardingWelcome"),
                OnboardingToastMs);
        }

        _audioService.MicDataAvailable += OnMicDataAvailable;
        _audioService.MicLevelChanged += level =>
        {
            if (_state == WidgetState.Listening)
            {
                _currentLevel = Math.Max(_currentLevel * 0.6f, level);
            }
        };
        _audioService.SpeakerLevelChanged += level =>
        {
            _currentLevel = Math.Max(_currentLevel * 0.6f, level);
        };

        _liveClient.SetupCompleted += () => Dispatcher.BeginInvoke(() =>
        {
            if (!_liveClient.IsConnected)
            {
                return;
            }

            ApplyAudioOptions();
            try
            {
                _audioService.Start(_settings.InputDeviceIndex, _settings.OutputDeviceIndex, _settings.CaptureSystemAudio);
            }
            catch (Exception ex)
            {
                // Mic bị khóa/rút khiến Start ném lỗi. Phải tắt ý định phiên TRƯỚC khi Disconnect,
                // nếu không receive-loop phát Disconnected → ShouldAutoReconnect() vẫn true (vì
                // _sessionWanted còn true) → reconnect vô hạn, và _reconnectAttempts bị reset mỗi
                // vòng nên không bao giờ chạm MaxReconnectAttempts.
                _sessionWanted = false;
                _lastError = ex.Message;
                DiagnosticsService.Log("Audio", $"Failed to start audio device: {ex.Message}");
                _ = _liveClient.DisconnectAsync();
                SetState(WidgetState.Error);
                return;
            }

            // Chỉ reset bộ đếm reconnect SAU khi audio đã khởi động thành công — đây mới là
            // dấu hiệu phiên thực sự hoạt động.
            _reconnectAttempts = 0;

            if (_quickNoteActive)
            {
                // Quick notes are always hands-free, regardless of push-to-talk.
                _audioService.IsMuted = false;
                UpdateMuteVisual();
            }
            else if (_settings.PushToTalk)
            {
                _audioService.IsMuted = !_pttHeld;
                UpdateMuteVisual();
            }
            else
            {
                _audioService.IsMuted = false;
                UpdateMuteVisual();
            }

            SoundCueService.PlayCue(CueType.Connected, _settings.EnableSoundCues);
            DiagnosticsService.Log("Live", $"Connected ({_settings.Model}, {_settings.Voice})");
            SetState(WidgetState.Listening);
        });

        _liveClient.UsageMetadataReceived += (prompt, response, total) =>
            _usageTracker.RecordUsageMetadata(prompt, response, total);

        _liveClient.GoAwayReceived += () => Dispatcher.BeginInvoke(new Action(async () =>
        {
            // Server is about to terminate the connection: resume proactively with the latest handle.
            if (_sessionWanted && _settings.AutoReconnect)
            {
                _reconnectAttempts = 0;
                await TryReconnectAsync();
            }
        }));

        _liveClient.AudioReceived += chunk =>
        {
            _usageTracker.RecordAudioReceived(chunk.Length);
            if (_quickNoteActive)
            {
                // The model's acknowledgement is not played back during a quick note.
                return;
            }

            _serverTurnDone = false;
            _audioService.EnqueuePlaybackAudio(chunk);
            Dispatcher.BeginInvoke(() =>
            {
                if (_state is WidgetState.Listening or WidgetState.Connecting)
                {
                    SetState(WidgetState.Speaking);
                }
            });
        };

        _liveClient.Interrupted += () =>
        {
            _audioService.ClearPlaybackBuffer();
            Dispatcher.BeginInvoke(() =>
            {
                if (_state == WidgetState.Speaking)
                {
                    SetState(WidgetState.Listening);
                }
            });
        };

        _liveClient.TurnCompleted += () => Dispatcher.BeginInvoke(() =>
        {
            if (_quickNoteActive)
            {
                // The user's turn has ended (server VAD) once the model completes its reply.
                if (_quickNoteBuffer.Length > 0)
                {
                    _quickNoteDone?.TrySetResult();
                }

                return;
            }

            _transcriptWindow.MarkTurnComplete();
            _subtitleIsUser = null;
            if (_settings.DictationMode && _dictationBuffer.Length > 0)
            {
                var toType = _dictationBuffer.ToString().Trim();
                _dictationBuffer.Clear();
                if (!string.IsNullOrEmpty(toType))
                {
                    _ = Task.Run(() => DictationService.TypeText(toType));
                }
            }
            _serverTurnDone = true;
            if (_state == WidgetState.Speaking && !_audioService.HasBufferedPlaybackAudio)
            {
                SetState(WidgetState.Listening);
            }
        });

        _liveClient.InputTranscriptReceived += text => Dispatcher.BeginInvoke(() =>
        {
            if (_quickNoteActive)
            {
                _quickNoteBuffer.Append(text);
                StatusText.Text = "📝 " + _quickNoteBuffer.ToString().Trim();
                return;
            }

            _transcriptWindow.AppendUserDelta(text);
            FeedSubtitle(isUser: true, text);
        });

        _liveClient.OutputTranscriptReceived += text => Dispatcher.BeginInvoke(() =>
        {
            if (_quickNoteActive)
            {
                return;
            }

            _transcriptWindow.AppendGeminiDelta(text);
            FeedSubtitle(isUser: false, text);
            if (_settings.DictationMode)
            {
                _dictationBuffer.Append(text);
            }
        });

        _liveClient.ToolCallsReceived += calls => _ = HandleToolCallsAsync(calls);

        _liveClient.ErrorOccurred += err => Dispatcher.BeginInvoke(new Action(async () =>
        {
            _lastError = err;
            if (_quickNoteActive)
            {
                _quickNoteDone?.TrySetResult();
                return;
            }

            if (_isReconnecting)
            {
                // Errors from the socket being replaced must not tear down the new session.
                return;
            }

            var pool = GetApiKeyPool();
            if (pool.Count > 1 &&
                (err.Contains("quota", StringComparison.OrdinalIgnoreCase) ||
                 err.Contains("429", StringComparison.OrdinalIgnoreCase) ||
                 err.Contains("RESOURCE_EXHAUSTED", StringComparison.OrdinalIgnoreCase)))
            {
                _activeKeyIndex = (_activeKeyIndex + 1) % pool.Count;
                DiagnosticsService.Log("Live", $"Quota error, rotating to backup API key #{_activeKeyIndex + 1}");
                await TryReconnectAsync();
                return;
            }

            _audioService.Stop();
            SetState(WidgetState.Error);
        }));

        _liveClient.Disconnected += () => Dispatcher.BeginInvoke(new Action(async () =>
        {
            if (_quickNoteActive)
            {
                // StartQuickNoteAsync owns cleanup for quick-note sessions.
                _quickNoteDone?.TrySetResult();
                return;
            }

            // Stale event from a socket that has already been replaced by a (re)connect.
            if (_isReconnecting || _liveClient.IsConnected)
            {
                return;
            }

            _audioService.Stop();

            if (ShouldAutoReconnect())
            {
                await TryReconnectAsync();
                return;
            }

            _sessionWanted = false;
            var wasError = _state == WidgetState.Error;
            if (!wasError)
            {
                SetState(WidgetState.Idle);
            }

            EndSessionHousekeeping(playDisconnectCue: !wasError);
        }));

        _waveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
        _waveTimer.Tick += (_, _) => UpdateWaveformBars();
        _waveTimer.Start();

        _activeTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _activeTimer.Tick += (_, _) =>
        {
            if (_liveClient.IsConnected)
            {
                _usageTracker.AddActiveSeconds(1);
            }

            UpdateAutoDim();
            UpdateCountdownBadge();
        };
        _activeTimer.Start();

        _liveVisionTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _liveVisionTimer.Tick += async (_, _) => await LiveVisionTickAsync();

        _screenWatchTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ScreenWatchIntervalMs) };
        _screenWatchTimer.Tick += (_, _) => OnScreenWatchTick();
        _screenWatchTimer.Start();

        LocationChanged += (_, _) => OnWidgetLocationChanged();
    }

    /// <summary>Keeps the transcript window docked to the pill while it moves (when enabled).</summary>
    private void OnWidgetLocationChanged()
    {
        if (_settings.DockTranscriptToPill && _transcriptWindow.IsVisible)
        {
            PositionTranscriptWindow();
        }
    }

    /// <summary>
    /// 450ms watcher for Fullscreen Auto-Hide (hide while a fullscreen app is in front, restore afterwards)
    /// and the top-right Hot Corner (reveal the hidden widget after the cursor rests there for 2 ticks).
    /// </summary>
    private void OnScreenWatchTick()
    {
        if (_settings.AutoHideFullscreen && !_liveClient.IsConnected)
        {
            UpdateFullscreenAutoHide();
        }
        else if (_hiddenByFullscreen)
        {
            // Feature turned off or a session started while hidden: bring the widget back.
            RestoreFromFullscreenHide();
        }

        if (_settings.EnableHotCorner && !IsVisible)
        {
            UpdateHotCorner();
        }
        else
        {
            _hotCornerTicks = 0;
        }
    }

    private void UpdateFullscreenAutoHide()
    {
        var isFullscreen = FullscreenDetectorService.IsForegroundFullscreen() && !IsOwnProcessForeground();

        // Hide only when a fullscreen app *appears*, so the user can still reveal the widget on purpose.
        if (isFullscreen && !_wasForegroundFullscreen && IsVisible)
        {
            _hiddenByFullscreen = true;
            Hide();
        }
        else if (!isFullscreen && _hiddenByFullscreen)
        {
            RestoreFromFullscreenHide();
        }

        _wasForegroundFullscreen = isFullscreen;
    }

    private void RestoreFromFullscreenHide()
    {
        _hiddenByFullscreen = false;
        _wasForegroundFullscreen = false;
        if (!IsVisible)
        {
            Show();
        }
    }

    private static bool IsOwnProcessForeground()
    {
        var hwnd = GetForegroundWindow();
        if (hwnd == IntPtr.Zero)
        {
            return false;
        }

        _ = GetWindowThreadProcessId(hwnd, out var pid);
        return pid == (uint)OwnProcessId;
    }

    private void UpdateHotCorner()
    {
        var cursorPos = System.Windows.Forms.Cursor.Position;
        var screen = System.Windows.Forms.Screen.FromPoint(cursorPos);

        if (!IsInTopRightHotCorner(cursorPos, screen.Bounds, HotCornerSizePx))
        {
            _hotCornerTicks = 0;
            return;
        }

        if (++_hotCornerTicks < HotCornerTicksRequired)
        {
            return;
        }

        _hotCornerTicks = 0;
        _hiddenByFullscreen = false;
        Show();
        Activate();
        SetState(_liveClient.IsConnected ? (_audioService.HasBufferedPlaybackAudio ? WidgetState.Speaking : WidgetState.Listening) : WidgetState.Idle);
    }

    /// <summary>
    /// True when <paramref name="cursor"/> lies within the <paramref name="size"/>×<paramref name="size"/> px square
    /// at the top-right corner of <paramref name="bounds"/> (Right/Bottom are exclusive, as in <see cref="System.Drawing.Rectangle"/>).
    /// </summary>
    public static bool IsInTopRightHotCorner(System.Drawing.Point cursor, System.Drawing.Rectangle bounds, int size) =>
        size > 0 &&
        cursor.X >= bounds.Right - size && cursor.X < bounds.Right &&
        cursor.Y >= bounds.Top && cursor.Y < bounds.Top + size;

    private bool ShouldAutoReconnect() =>
        _sessionWanted && _settings.AutoReconnect && _reconnectAttempts < MaxReconnectAttempts;

    /// <summary>
    /// Re-establishes the live session after an unexpected disconnect or a goAway, resuming
    /// the previous conversation via the latest session resumption handle when available.
    /// </summary>
    private async Task TryReconnectAsync()
    {
        if (_isReconnecting)
        {
            return;
        }

        var apiKey = GetCurrentApiKey();
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            _sessionWanted = false;
            return;
        }

        _isReconnecting = true;
        try
        {
            while (_sessionWanted && _reconnectAttempts < MaxReconnectAttempts)
            {
                _reconnectAttempts++;
                SetState(WidgetState.Connecting);
                StatusText.Text = LocalizationService.Get("StateReconnecting");

                if (_reconnectAttempts > 1)
                {
                    await Task.Delay(TimeSpan.FromSeconds(_reconnectAttempts));
                    if (!_sessionWanted)
                    {
                        break;
                    }
                }

                // Last attempt starts a fresh session in case the handle itself was rejected.
                var handle = _reconnectAttempts < MaxReconnectAttempts ? _liveClient.LatestResumptionHandle : null;
                try
                {
                    var sysPrompt = await Task.Run(BuildEffectiveSystemInstruction);
                    await _liveClient.ConnectAsync(
                        apiKey,
                        _settings.Model,
                        _settings.Voice,
                        sysPrompt,
                        enableGoogleSearch: _settings.EnableGoogleSearch,
                        resumptionHandle: handle,
                        enableLocalTools: _settings.EnableLocalTools);

                    if (!_sessionWanted)
                    {
                        // User stopped the session while we were reconnecting.
                        await _liveClient.DisconnectAsync();
                    }

                    return;
                }
                catch (Exception ex)
                {
                    _lastError = ex.Message;
                }
            }
        }
        finally
        {
            _isReconnecting = false;
        }

        // All attempts failed (or the session was abandoned).
        if (!_liveClient.IsConnected)
        {
            _audioService.Stop();
            if (_sessionWanted)
            {
                _sessionWanted = false;
                SetState(WidgetState.Error);
            }
            else
            {
                SetState(WidgetState.Idle);
            }

            EndSessionHousekeeping(playDisconnectCue: false);
        }
    }

    /// <summary>
    /// Runs once when a live session ends for good: stops Live Vision, restores ducked audio,
    /// auto-saves the session transcript to history and plays the disconnect cue.
    /// </summary>
    private void EndSessionHousekeeping(bool playDisconnectCue)
    {
        if (!_sessionActive)
        {
            return;
        }

        _sessionActive = false;
        _dictationBuffer.Clear();
        SetLiveVision(false);
        ReleaseDucking();
        _subtitleIsUser = null;
        _subtitleBuffer.Clear();
        _transcriptWindow.SetRecordingState(false);
        SaveSessionHistory();

        if (_settings.EnableWakeWord)
        {
            _wakeWordService.Start(_settings.InputDeviceIndex);
        }

        if (playDisconnectCue)
        {
            SoundCueService.PlayCue(CueType.Disconnected, _settings.EnableSoundCues);
        }
    }

    private void SaveSessionHistory()
    {
        if (_sessionParagraphStart is not int start)
        {
            return;
        }

        _sessionParagraphStart = null;
        var text = _transcriptWindow.GetFullText(start);
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        var header = $"# {LocalizationService.Get("AppTitle")} — {DateTime.Now:yyyy-MM-dd HH:mm}{Environment.NewLine}{Environment.NewLine}";
        _historyService.SaveSession(header + text + Environment.NewLine);
    }

    private async void OnTranscriptTextSubmitted(string text)
    {
        if (!await EnsureConnectedAsync())
        {
            return;
        }

        await _liveClient.SendTextPromptAsync(text);
        _transcriptWindow.MarkTurnComplete();
        _transcriptWindow.AppendUserDelta(text);
        _transcriptWindow.MarkTurnComplete();
        _usageTracker.RecordTextSent();
    }

    private async Task<bool> EnsureConnectedAsync()
    {
        if (!_liveClient.IsConnected)
        {
            await ToggleLiveSessionAsync();
        }

        return _liveClient.IsConnected;
    }

    private void RestorePosition()
    {
        var (left, top) = CaptureService.EnsureVisibleOnAnyScreen(_settings.WindowLeft, _settings.WindowTop, Width, Height);
        Left = left;
        Top = top;
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        Dispatcher.BeginInvoke(RestorePosition);
    }

    private string BuildEffectiveSystemInstruction()
    {
        // {date} {time} {app} {lang} are expanded in the user-authored parts (prompt + pinned context).
        var activeProc = CaptureService.GetActiveProcessName();
        string Expand(string text) => PromptTemplateService.Expand(text, activeProc, _settings.Language);

        var sb = new System.Text.StringBuilder(Expand(_settings.SystemInstruction ?? string.Empty));
        if (_settings.EnableContextPersona && !string.IsNullOrWhiteSpace(activeProc))
        {
            sb.Append($"\n(Ứng dụng đang mở trên màn hình: {activeProc})");
        }
        if (!string.IsNullOrWhiteSpace(_settings.PinnedContext))
        {
            sb.Append($"\n[Ngữ cảnh ghim]\n{Expand(_settings.PinnedContext.Trim())}");
        }
        if (!string.IsNullOrWhiteSpace(_settings.CustomVocabulary))
        {
            sb.Append($"\n[Từ vựng / Tên riêng: {_settings.CustomVocabulary.Trim()}]");
        }
        if (!string.IsNullOrWhiteSpace(_settings.KnowledgeBaseFolder))
        {
            var kb = KnowledgeBaseService.BuildContextSnippet(_settings.KnowledgeBaseFolder, _settings.PinnedContext);
            if (!string.IsNullOrWhiteSpace(kb))
            {
                sb.Append($"\n[Tài liệu tham khảo]\n{kb}");
            }
        }
        return sb.ToString().Trim();
    }

    public void OpenHistory()
    {
        if (_historyWindow is { IsLoaded: true })
        {
            _historyWindow.Activate();
            return;
        }

        _historyWindow = new HistoryWindow(_historyService);
        _historyWindow.Show();
    }

    private void OnRecordToggled()
    {
        if (_audioService.IsRecording)
        {
            var saved = _audioService.StopRecording();
            _transcriptWindow.SetRecordingState(false);
            if (!string.IsNullOrEmpty(saved))
            {
                StatusText.Text = LocalizationService.Get("RecordingSaved", Path.GetFileName(saved));
            }
        }
        else
        {
            _audioService.StartRecording();
            _transcriptWindow.SetRecordingState(true);
        }
    }

    private void OnObsidianExportRequested()
    {
        if (string.IsNullOrWhiteSpace(_settings.ObsidianVaultPath))
        {
            StatusText.Text = LocalizationService.Get("ObsidianNoVault");
            return;
        }

        var text = _transcriptWindow.GetFullText();
        var path = HistoryService.AppendToObsidianDailyNote(_settings.ObsidianVaultPath, text);
        if (!string.IsNullOrEmpty(path))
        {
            StatusText.Text = LocalizationService.Get("ObsidianSaved");
        }
    }

    private async void OnMeetingSummaryRequested()
    {
        var text = _transcriptWindow.GetFullText();
        if (string.IsNullOrWhiteSpace(text) || !await EnsureConnectedAsync())
        {
            return;
        }

        var prompt = LocalizationService.Get("MeetingSummaryPrompt") + "\n\n" + text;
        await _liveClient.SendTextPromptAsync(prompt);
        _usageTracker.RecordTextSent();
    }

    private async void OnSessionSwitch(object sender, Microsoft.Win32.SessionSwitchEventArgs e)
    {
        if (e.Reason == Microsoft.Win32.SessionSwitchReason.SessionLock)
        {
            await Dispatcher.InvokeAsync(async () =>
            {
                if (_liveClient.IsConnected)
                {
                    _sessionWanted = false;
                    await _liveClient.DisconnectAsync();
                    _audioService.Stop();
                    SetState(WidgetState.Idle);
                    EndSessionHousekeeping(playDisconnectCue: false);
                }
            });
        }
    }

    public async Task QuickAskSelectedTextAsync()
    {
        DictationService.SendCtrlC();
        await Task.Delay(120);
        var text = ReadClipboardText();
        if (string.IsNullOrWhiteSpace(text))
        {
            StatusText.Text = LocalizationService.Get("QuickAskEmpty");
            return;
        }

        if (!await EnsureConnectedAsync())
        {
            return;
        }

        await _liveClient.SendTextPromptAsync(text);
        _transcriptWindow.MarkTurnComplete();
        _transcriptWindow.AppendUserDelta(text);
        _transcriptWindow.MarkTurnComplete();
        _usageTracker.RecordTextSent();
    }

    public async Task CaptureAndSendWebcamAsync()
    {
        if (!await EnsureConnectedAsync())
        {
            return;
        }

        var jpeg = await Task.Run(() => CaptureService.CaptureWebcamJpeg());
        if (jpeg is null || jpeg.Length == 0)
        {
            StatusText.Text = LocalizationService.Get("StateError");
            return;
        }

        await _liveClient.SendImageAsync(jpeg);
        _usageTracker.RecordImageSent();
        StatusText.Text = LocalizationService.Get("BtnWebcam");
    }

    /// <summary>Theme actually applied: follows Windows light/dark when Auto-Theme is on.</summary>
    private string ResolveTheme() =>
        _settings.AutoTheme
            ? (WindowEffectsService.IsWindowsLightTheme() ? "MinimalLight" : "DarkGlass")
            : _settings.Theme;

    private void OnUserPreferenceChanged(object sender, Microsoft.Win32.UserPreferenceChangedEventArgs e)
    {
        // Light/dark switches arrive as General (and sometimes Color/VisualStyle) preference changes.
        if (e.Category is Microsoft.Win32.UserPreferenceCategory.General
            or Microsoft.Win32.UserPreferenceCategory.Color
            or Microsoft.Win32.UserPreferenceCategory.VisualStyle)
        {
            Dispatcher.BeginInvoke(() =>
            {
                if (_settings.AutoTheme)
                {
                    ApplyTheme();
                }
            });
        }
    }

    private void ApplyTheme()
    {
        RestoreOpacity();
        var (bgHex, borderHex, fgHex, btnBgHex, btnFgHex) = ResolveTheme() switch
        {
            "MidnightBlue" => ("#E60F172A", "#4438BDF8", "#F1F5F9", "#1FFFFFFF", "#E2E8F0"),
            "MinimalLight" => ("#EBDFE6EE", "#44334155", "#0F172A", "#220F172A", "#0F172A"),
            "Neon" => ("#E6090D16", "#88A855F7", "#F0FDFA", "#1FFFFFFF", "#E2E8F0"),
            _ => ("#E6111827", "#33FFFFFF", "#E2E8F0", "#1FFFFFFF", "#E2E8F0")
        };

        PillBorder.Background = new SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(bgHex));
        PillBorder.BorderBrush = new SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(borderHex));
        StatusText.Foreground = new SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(fgHex));

        var btnBg = new SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(btnBgHex));
        var btnFg = new SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(btnFgHex));
        foreach (var btn in new[] { MicButton, MuteButton, ScreenButton, SnipButton, LiveVisionButton, ClipboardButton, SubtitleButton, TranscriptButton, PinButton, OrbButton, SettingsButton, HideButton })
        {
            btn.Background = btnBg;
            btn.Foreground = btnFg;
        }
    }

    public void ApplySettings(AppSettings updated)
    {
        var wasPushToTalk = _settings.PushToTalk;
        _settings = updated;
        Topmost = _settings.AlwaysOnTop;
        ApplyAudioOptions();

        if (_settings.PushToTalk && _liveClient.IsConnected)
        {
            _audioService.IsMuted = !_pttHeld;
            UpdateMuteVisual();
        }
        else if (!_settings.PushToTalk && wasPushToTalk)
        {
            _audioService.IsMuted = false;
            UpdateMuteVisual();
        }

        if (!_settings.EnableVolumeDucking)
        {
            ReleaseDucking();
        }

        if (!_settings.ShowSubtitles)
        {
            _subtitleWindow.Clear();
        }

        _orbPeek = false;
        ApplyLayoutMode();
        ApplyTheme();
        ApplyWindowEffects();
        LocalToolsService.ConfiguredWebhookUrl = _settings.WebhookUrl;
        if (_settings.EnableWakeWord && !_liveClient.IsConnected)
        {
            _wakeWordService.Start(_settings.InputDeviceIndex);
        }
        else if (!_settings.EnableWakeWord)
        {
            _wakeWordService.Stop();
        }
        RefreshTooltips();
        _transcriptWindow.RefreshLocalization();
        _transcriptWindow.UpdateUsage(_usageTracker.GetSnapshot(), _settings.DailyTokenWarningLimit);
        SetState(_state);
    }

    private void ApplyWindowEffects()
    {
        WindowEffectsService.ApplyDisplayAffinity(this, _settings.ExcludeFromCapture);
        WindowEffectsService.ApplyDisplayAffinity(_transcriptWindow, _settings.ExcludeFromCapture);
        WindowEffectsService.ApplyDisplayAffinity(_subtitleWindow, _settings.ExcludeFromCapture);
        WindowEffectsService.ApplyAcrylicBackdrop(_transcriptWindow, _settings.EnableAcrylicBlur);
    }

    private List<string> GetApiKeyPool()
    {
        var keys = new List<string>();
        var primary = SettingsStore.DecryptApiKey(_settings.EncryptedApiKey);
        if (!string.IsNullOrWhiteSpace(primary)) keys.Add(primary.Trim());

        var backups = SettingsStore.DecryptApiKey(_settings.EncryptedBackupApiKeys);
        if (!string.IsNullOrWhiteSpace(backups))
        {
            foreach (var line in backups.Split(['\r', '\n', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (!string.IsNullOrWhiteSpace(line) && !keys.Contains(line, StringComparer.Ordinal))
                {
                    keys.Add(line);
                }
            }
        }
        return keys;
    }

    private string GetCurrentApiKey()
    {
        var pool = GetApiKeyPool();
        if (pool.Count == 0) return string.Empty;
        return pool[_activeKeyIndex % pool.Count];
    }

    public void StartPomodoro(int minutes = 25)
    {
        _pomodoroTimer?.Dispose();
        _pomodoroTimer = new System.Timers.Timer(minutes * 60_000) { AutoReset = false };
        _pomodoroTimer.Elapsed += (_, _) => Dispatcher.BeginInvoke(() =>
        {
            if (_countdownIcon == "🍅")
            {
                ClearCountdown();
            }

            SoundCueService.PlayCue(CueType.Connected, _settings.EnableSoundCues);
            ToastService.Show("🍅 " + LocalizationService.Get("AppTitle"), LocalizationService.Get("PomodoroDone"), PomodoroToastMs);
        });
        _pomodoroTimer.Start();
        StartCountdown(TimeSpan.FromMinutes(minutes), "🍅");
    }

    private void OnReminderScheduled(TimeSpan delay, string message) => Dispatcher.BeginInvoke(() =>
    {
        // Keep showing whichever countdown ends first.
        var end = DateTime.UtcNow + delay;
        if (_countdownEndUtc is not { } current || end < current)
        {
            StartCountdown(delay, "⏰");
        }
    });

    private void StartCountdown(TimeSpan duration, string icon)
    {
        _countdownEndUtc = DateTime.UtcNow + duration;
        _countdownIcon = icon;
        UpdateCountdownBadge();
    }

    private void ClearCountdown()
    {
        if (_countdownEndUtc is null)
        {
            return;
        }

        _countdownEndUtc = null;
        if (_state is WidgetState.Idle or WidgetState.Listening or WidgetState.Speaking)
        {
            SetState(_state);
        }
    }

    /// <summary>Formats the remaining time of a countdown badge (mm:ss, or h:mm:ss for an hour or more).</summary>
    public static string FormatCountdown(string icon, TimeSpan remaining)
    {
        if (remaining < TimeSpan.Zero)
        {
            remaining = TimeSpan.Zero;
        }

        // Round up so the badge never shows 00:00 while time is still left.
        remaining = TimeSpan.FromSeconds(Math.Ceiling(remaining.TotalSeconds));
        return remaining.TotalHours >= 1
            ? $"{icon} {(int)remaining.TotalHours}:{remaining:mm\\:ss}"
            : $"{icon} {remaining:mm\\:ss}";
    }

    /// <summary>Shows the active Pomodoro / reminder countdown on the pill while idle, listening or speaking.</summary>
    private void UpdateCountdownBadge()
    {
        if (_countdownEndUtc is not { } end)
        {
            return;
        }

        var remaining = end - DateTime.UtcNow;
        if (remaining <= TimeSpan.Zero)
        {
            ClearCountdown();
            return;
        }

        if (_state is WidgetState.Idle or WidgetState.Listening or WidgetState.Speaking)
        {
            StatusText.Text = FormatCountdown(_countdownIcon, remaining);
        }
    }

    // ---------------------------------------------------------------- Auto-dim

    private void RestoreOpacity()
    {
        _isDimmed = false;
        _lastMouseMoveOrActiveTick = Environment.TickCount64;
        Opacity = Math.Clamp(_settings.WindowOpacity, 0.5, 1.0);
    }

    /// <summary>Dims the pill after 5s idle without the mouse over it (when Auto-Dim is enabled).</summary>
    private void UpdateAutoDim()
    {
        var idle = _settings.AutoDimWhenIdle && _state == WidgetState.Idle && !IsMouseOver;
        if (!idle)
        {
            if (_isDimmed)
            {
                RestoreOpacity();
            }
            else
            {
                _lastMouseMoveOrActiveTick = Environment.TickCount64;
            }

            return;
        }

        if (!_isDimmed && Environment.TickCount64 - _lastMouseMoveOrActiveTick >= AutoDimDelayMs)
        {
            _isDimmed = true;
            Opacity = DimmedOpacity;
        }
    }

    // ---------------------------------------------------------------- OCR / Translate / Macros

    /// <summary>Lets the user snip a region, extracts its text with Gemini and copies it to the clipboard.</summary>
    public async Task CaptureAndOcrRegionAsync()
    {
        var apiKey = GetCurrentApiKey();
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            ToastService.Show(LocalizationService.Get("AppTitle"), LocalizationService.Get("NoApiKey"));
            SettingsRequested?.Invoke();
            return;
        }

        var snip = new RegionSnipWindow();
        if (snip.ShowDialog() != true || snip.SelectedRegion is not { } region)
        {
            return;
        }

        StatusText.Text = "🔍 …";
        try
        {
            // Let the desktop repaint after the overlay closes before grabbing pixels.
            await Task.Delay(150);
            var jpeg = await Task.Run(() => CaptureService.CaptureRegionJpeg(region, OcrMaxWidth, OcrQuality));
            var text = await GeminiRestClient.GenerateTextWithImageAsync(apiKey, jpeg, OcrPrompt);
            if (!TrySetClipboardText(text))
            {
                ToastService.Show("🔍 " + LocalizationService.Get("AppTitle"), TruncateForToast(text), ResultToastMs);
                return;
            }

            DiagnosticsService.Log("OCR", $"Extracted {text.Length} chars");
            ToastService.Show("🔍 " + LocalizationService.Get("OcrCopied"), TruncateForToast(text), ResultToastMs);
        }
        catch (Exception ex)
        {
            DiagnosticsService.Log("OCR", ex.Message);
            ToastService.Show("🔍 " + LocalizationService.Get("AppTitle"), $"{LocalizationService.Get("StateError")}: {ex.Message}");
        }
        finally
        {
            SetState(_state);
        }
    }

    /// <summary>Copies the current selection and shows its VI⇄EN translation in a toast.</summary>
    public async Task TranslateClipboardAsync()
    {
        DictationService.SendCtrlC();
        await Task.Delay(120);
        var text = ReadClipboardText();
        if (string.IsNullOrWhiteSpace(text))
        {
            ToastService.Show("🌐 " + LocalizationService.Get("QaTranslate"), LocalizationService.Get("ClipboardEmpty"));
            return;
        }

        var apiKey = GetCurrentApiKey();
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            ToastService.Show(LocalizationService.Get("AppTitle"), LocalizationService.Get("NoApiKey"));
            SettingsRequested?.Invoke();
            return;
        }

        StatusText.Text = "🌐 …";
        try
        {
            var translated = await GeminiRestClient.GenerateTextAsync(apiKey, TranslatePrompt + "\n\n" + text);
            ToastService.Show("🌐 " + LocalizationService.Get("QaTranslate"), TruncateForToast(translated), ResultToastMs);
        }
        catch (Exception ex)
        {
            DiagnosticsService.Log("Translate", ex.Message);
            ToastService.Show("🌐 " + LocalizationService.Get("QaTranslate"), $"{LocalizationService.Get("StateError")}: {ex.Message}");
        }
        finally
        {
            SetState(_state);
        }
    }

    /// <summary>
    /// Applies a preset bundle of settings: "meeting" (system audio + silence gate + 2-column transcript)
    /// or "coding" (context persona + active-window capture + Dev persona prompt). Saves and re-applies settings.
    /// Returns false for unknown macros.
    /// </summary>
    public bool ApplyMacro(string macro)
    {
        if (!ApplyMacroToSettings(_settings, macro))
        {
            return false;
        }

        _settingsStore.Save(_settings);
        ApplySettings(_settings);
        if (_settings.TranscriptSideBySide)
        {
            _transcriptWindow.SetSideBySide(true);
        }

        var labelKey = macro == TrayService.MacroMeeting ? "MacroMeeting" : "MacroCoding";
        DiagnosticsService.Log("Macro", $"Applied {macro}");
        ToastService.Show(LocalizationService.Get("TrayMacros"), "✅ " + LocalizationService.Get(labelKey));
        return true;
    }

    /// <summary>Pure settings mutation behind <see cref="ApplyMacro"/> (testable without a window).</summary>
    public static bool ApplyMacroToSettings(AppSettings settings, string macro)
    {
        switch (macro)
        {
            case TrayService.MacroMeeting:
                settings.CaptureSystemAudio = true;
                settings.EnableSilenceGate = true;
                settings.TranscriptSideBySide = true;
                return true;
            case TrayService.MacroCoding:
                settings.EnableContextPersona = true;
                settings.CaptureActiveWindowOnly = true;
                settings.SystemInstruction = SettingsWindow.BuiltInPresets
                    .First(p => p.Name == "Dev Helper").Prompt;
                return true;
            default:
                return false;
        }
    }

    private static string TruncateForToast(string text) =>
        text.Length > MaxToastChars ? text[..MaxToastChars] + "…" : text;

    private static bool TrySetClipboardText(string text)
    {
        try
        {
            System.Windows.Clipboard.SetText(text);
            return true;
        }
        catch (System.Runtime.InteropServices.ExternalException ex)
        {
            // Clipboard temporarily locked by another process.
            DiagnosticsService.Log("Clipboard", ex.Message);
            return false;
        }
    }

    public async Task SmartRewriteSelectedTextAsync()
    {
        DictationService.SendCtrlC();
        await Task.Delay(120);
        var text = ReadClipboardText();
        var apiKey = GetCurrentApiKey();
        if (string.IsNullOrWhiteSpace(text) || string.IsNullOrWhiteSpace(apiKey))
        {
            return;
        }

        StatusText.Text = LocalizationService.Get("RewritingText");
        try
        {
            var rewritten = await GeminiRestClient.GenerateTextAsync(
                apiKey,
                "Rewrite the following text to be clearer, natural, and professional in the same language. Output ONLY the rewritten text without quotes or explanations:\n\n" + text);
            await Task.Run(() => DictationService.TypeText(rewritten));
        }
        catch (Exception ex)
        {
            DiagnosticsService.Log("Rewrite", ex.Message);
        }
        finally
        {
            SetState(_state);
        }
    }

    /// <summary>Copies the current selection and opens the Quick Action popup next to the mouse cursor.</summary>
    public async Task OpenQuickActionAtCursorAsync()
    {
        DictationService.SendCtrlC();
        await Task.Delay(120);
        var text = ReadClipboardText();
        if (string.IsNullOrWhiteSpace(text))
        {
            StatusText.Text = LocalizationService.Get("ClipboardEmpty");
            return;
        }

        var apiKey = GetCurrentApiKey();
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            ToastService.Show(LocalizationService.Get("AppTitle"), LocalizationService.Get("NoApiKey"));
            SettingsRequested?.Invoke();
            return;
        }

        _quickActionWindow?.Close();
        var window = new QuickActionWindow(
            apiKey,
            text,
            _settings.CustomQuickActions,
            CaptureService.GetPixelHexAtCursor());
        window.Closed += (_, _) =>
        {
            if (_quickActionWindow == window)
            {
                _quickActionWindow = null;
            }
        };
        window.SourceInitialized += (_, _) => WindowEffectsService.ApplyDisplayAffinity(window, _settings.ExcludeFromCapture);
        _quickActionWindow = window;
        window.Show();
    }

    /// <summary>
    /// One-shot voice note: connects in quick-note mode, records the user's spoken turn (input
    /// transcription), saves it to history, shows a toast and disconnects. Pressing the hotkey
    /// again while recording finishes the note immediately.
    /// </summary>
    public async Task StartQuickNoteAsync()
    {
        if (_quickNoteActive)
        {
            _quickNoteDone?.TrySetResult();
            return;
        }

        if (_liveClient.IsConnected || _state == WidgetState.Connecting)
        {
            // A regular live session is running; don't hijack it.
            return;
        }

        var apiKey = GetCurrentApiKey();
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            ToastService.Show(LocalizationService.Get("AppTitle"), LocalizationService.Get("NoApiKey"));
            SettingsRequested?.Invoke();
            return;
        }

        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _quickNoteDone = done;
        _quickNoteBuffer.Clear();
        _quickNoteActive = true;
        _wakeWordService.Stop();
        SetState(WidgetState.Connecting);

        var failed = false;
        try
        {
            await _liveClient.ConnectAsync(apiKey, _settings.Model, _settings.Voice, QuickNoteInstruction);
            await done.Task.WaitAsync(TimeSpan.FromSeconds(QuickNoteMaxSeconds));
        }
        catch (TimeoutException)
        {
            // Save whatever was captured so far.
        }
        catch (Exception ex)
        {
            failed = true;
            _lastError = ex.Message;
        }
        finally
        {
            try { await _liveClient.DisconnectAsync(); } catch (Exception ex) { DiagnosticsService.Log("QuickNote", ex.Message); }
            _audioService.Stop();
            _quickNoteActive = false;
            _quickNoteDone = null;
            SetState(failed ? WidgetState.Error : WidgetState.Idle);
            if (_settings.EnableWakeWord)
            {
                _wakeWordService.Start(_settings.InputDeviceIndex);
            }
        }

        var note = _quickNoteBuffer.ToString().Trim();
        _quickNoteBuffer.Clear();
        if (note.Length == 0)
        {
            return;
        }

        var header = $"# 📝 Quick Note — {DateTime.Now:yyyy-MM-dd HH:mm}{Environment.NewLine}{Environment.NewLine}";
        _historyService.SaveSession(header + note + Environment.NewLine);
        DiagnosticsService.Log("QuickNote", $"Saved {note.Length} chars");
        ToastService.Show("📝 " + LocalizationService.Get("QuickNoteSaved"), note);
    }

    private void ApplyAudioOptions()
    {
        _audioService.EnableSilenceGate = _settings.EnableSilenceGate;
        _audioService.SilenceGateThreshold = _settings.SilenceGateThreshold;
        _audioService.PlaybackSpeed = _settings.PlaybackSpeed;
        _audioService.SuppressPlayback = _settings.SilentMode;
    }

    private void RefreshTooltips()
    {
        MicButton.ToolTip = LocalizationService.Get("TipMic");
        UpdateMuteVisual();
        ScreenButton.ToolTip = LocalizationService.Get("TipScreen");
        SnipButton.ToolTip = LocalizationService.Get("TipSnip");
        LiveVisionButton.ToolTip = LocalizationService.Get(_watchRegion.HasValue ? "RegionWatchActive" : "TipLiveVision");
        ClipboardButton.ToolTip = LocalizationService.Get("TipClipboard");
        SubtitleButton.ToolTip = LocalizationService.Get("TipSubtitles");
        PinButton.ToolTip = LocalizationService.Get("TipPin");
        TranscriptButton.ToolTip = LocalizationService.Get("TipTranscript");
        OrbButton.ToolTip = LocalizationService.Get("TipOrb");
        SettingsButton.ToolTip = LocalizationService.Get("TipSettings");
        HideButton.ToolTip = LocalizationService.Get("TipHide");
        PinButton.Opacity = Topmost ? 1.0 : 0.45;
        SubtitleButton.Opacity = _settings.ShowSubtitles ? 1.0 : 0.55;
        LiveVisionButton.Opacity = _liveVisionEnabled ? 1.0 : 0.55;
    }

    public void ToggleVisibility()
    {
        if (IsVisible)
        {
            Hide();
            SetState(WidgetState.Hidden);
        }
        else
        {
            Show();
            Activate();
            SetState(_liveClient.IsConnected ? (_audioService.HasBufferedPlaybackAudio ? WidgetState.Speaking : WidgetState.Listening) : WidgetState.Idle);
        }
    }

    public async void HandleToggleHotkeyAsync()
    {
        if (!IsVisible)
        {
            Show();
            Activate();
        }

        await ToggleLiveSessionAsync();
    }

    public async Task ToggleLiveSessionAsync()
    {
        if (_quickNoteActive)
        {
            // Finish the running quick note instead of toggling a regular session.
            _quickNoteDone?.TrySetResult();
            return;
        }

        if (_liveClient.IsConnected || _state == WidgetState.Connecting)
        {
            _sessionWanted = false;
            _connectAttemptId++; // vô hiệu hoá mọi lượt ConnectAsync đang treo (xem ghi chú ở try/catch bên dưới).
            await _liveClient.DisconnectAsync();
            _audioService.Stop();
            SetState(WidgetState.Idle);
            EndSessionHousekeeping(playDisconnectCue: true);
            return;
        }

        var apiKey = GetCurrentApiKey();
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            _lastError = LocalizationService.Get("NoApiKey");
            SetState(WidgetState.Error);
            SettingsRequested?.Invoke();
            return;
        }

        SetState(WidgetState.Connecting);
        _sessionWanted = true;
        _reconnectAttempts = 0;
        var attemptId = ++_connectAttemptId; // chốt "lượt" của chính lần gọi này.
        if (!_sessionActive)
        {
            _sessionActive = true;
            _sessionParagraphStart = _transcriptWindow.ParagraphCount;
        }

        try
        {
            var sysPrompt = await Task.Run(BuildEffectiveSystemInstruction);
            if (!_sessionWanted || attemptId != _connectAttemptId)
            {
                // Người dùng đã dừng (_sessionWanted=false), hoặc dừng rồi bắt đầu lại nhanh trong
                // lúc lượt này còn đang quét KnowledgeBaseFolder ở trên (attemptId lệch — ABA: một
                // bool _sessionWanted một mình không phân biệt được "lượt cũ" với "lượt mới vừa bật
                // lại true"). Bỏ ngay, đừng để lượt đã lỗi thời mở kết nối chồng lên lượt mới.
                return;
            }

            await _liveClient.ConnectAsync(
                apiKey,
                _settings.Model,
                _settings.Voice,
                sysPrompt,
                enableGoogleSearch: _settings.EnableGoogleSearch,
                enableLocalTools: _settings.EnableLocalTools);

            if (!_sessionWanted || attemptId != _connectAttemptId)
            {
                // Lại bị dừng (hoặc vượt mặt bởi lượt mới) trong lúc ConnectAsync đang chạy — đóng
                // kết nối vừa mở thay vì để treo. Không đụng _connectAttemptId / state nếu một lượt
                // mới hơn đã bắt đầu — DisconnectAsync ở đây chỉ dọn kết nối CỦA LƯỢT NÀY.
                await _liveClient.DisconnectAsync();
                _audioService.Stop();
                if (attemptId == _connectAttemptId)
                {
                    SetState(WidgetState.Idle);
                    EndSessionHousekeeping(playDisconnectCue: false);
                }
            }
        }
        catch (Exception ex)
        {
            if (!_sessionWanted || attemptId != _connectAttemptId)
            {
                // Lỗi/huỷ xảy ra vì CHÍNH NGƯỜI DÙNG đã bấm dừng (DisconnectAsync hủy _cts bên trong
                // ConnectAsync, ném OperationCanceledException/ObjectDisposedException) — không phải
                // lỗi thật, đừng ghi đè trạng thái Idle vừa đặt bằng Error kèm âm báo lỗi.
                return;
            }
            _sessionWanted = false;
            _lastError = ex.Message;
            SetState(WidgetState.Error);
            EndSessionHousekeeping(playDisconnectCue: false);
        }
    }

    public void ToggleMute()
    {
        _audioService.IsMuted = !_audioService.IsMuted;
        UpdateMuteVisual();
        StatusText.Text = _audioService.IsMuted
            ? LocalizationService.Get("Muted")
            : (_liveClient.IsConnected ? LocalizationService.Get("StateListening") : LocalizationService.Get("StateIdle"));
    }

    private void UpdateMuteVisual()
    {
        var muted = _audioService.IsMuted;
        MuteButton.Content = muted ? "🔇" : "🔊";
        MuteButton.Opacity = muted ? 1.0 : 0.75;
        MuteButton.ToolTip = LocalizationService.Get(muted ? "TipMuteMuted" : "TipMuteActive");
    }

    private byte[] CaptureCurrentJpeg(int maxWidth = 1280, long quality = 78L) =>
        _settings.CaptureActiveWindowOnly
            ? CaptureService.CaptureActiveWindowJpeg(maxWidth, quality)
            : CaptureService.CaptureActiveScreenJpeg(maxWidth, quality);

    public async Task CaptureAndSendScreenAsync()
    {
        if (!await EnsureConnectedAsync())
        {
            return;
        }

        var jpeg = await Task.Run(() => CaptureCurrentJpeg());
        await _liveClient.SendImageAsync(jpeg);
        _usageTracker.RecordImageSent();
        StatusText.Text = LocalizationService.Get("ScreenSent");
    }

    public async Task CheckForUpdatesAsync()
    {
        try
        {
            StatusText.Text = LocalizationService.Get("UpdateChecking");
            var currentVersion = Assembly.GetExecutingAssembly().GetName().Version ?? new Version(1, 0, 0);
            var release = await _updateService.CheckLatestAsync(currentVersion);
            if (release is null)
            {
                System.Windows.MessageBox.Show(
                    LocalizationService.Get("UpdateUpToDate", currentVersion.ToString(3)),
                    LocalizationService.Get("AppTitle"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }
            else
            {
                var choice = System.Windows.MessageBox.Show(
                    LocalizationService.Get("UpdateAvailable", release.Version.ToString(3)),
                    LocalizationService.Get("AppTitle"),
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Question);
                if (choice == MessageBoxResult.Yes)
                {
                    StatusText.Text = LocalizationService.Get("UpdateChecking");
                    if (await _updateService.DownloadAndApplyAsync(release))
                    {
                        // Thoát sạch (nhả mutex single-instance + dispose tray/audio) để instance mới
                        // vừa khởi động giành được mutex. Bare Shutdown() không nhả mutex → bản mới treo.
                        (System.Windows.Application.Current as App)?.BeginCleanExit();
                        return;
                    }
                }
            }
        }
        catch (Exception ex)
        {
            System.Windows.MessageBox.Show(
                LocalizationService.Get("UpdateFailed", ex.Message),
                LocalizationService.Get("AppTitle"),
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
        finally
        {
            SetState(_state);
        }
    }

    private void OnMicDataAvailable(byte[] buffer, int length)
    {
        if (_liveClient.IsConnected)
        {
            _usageTracker.RecordAudioSent(length);
            _ = _liveClient.SendAudioChunkAsync(buffer, length);
        }
    }

    // ---------------------------------------------------------------- Local tools

    private async Task HandleToolCallsAsync(IReadOnlyList<GeminiLiveProtocol.ToolCallRequest> calls)
    {
        foreach (var call in calls)
        {
            try
            {
                var result = _settings.EnableLocalTools
                    ? await LocalToolsService.ExecuteToolAsync(call.Name, call.Args).ConfigureAwait(false)
                    : new { ok = false, error = "Local tools are disabled." };

                await _liveClient.SendToolResponseAsync(call.Id, call.Name, result).ConfigureAwait(false);
                _ = Dispatcher.BeginInvoke(() => StatusText.Text = $"🛠 {call.Name}");
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[Widget] Tool call {call.Name} failed: {ex.Message}");
            }
        }
    }

    // ---------------------------------------------------------------- Subtitles

    private void FeedSubtitle(bool isUser, string text)
    {
        if (!_settings.ShowSubtitles || string.IsNullOrEmpty(text))
        {
            return;
        }

        if (_subtitleIsUser != isUser)
        {
            _subtitleBuffer.Clear();
            _subtitleIsUser = isUser;
        }

        _subtitleBuffer.Append(text);
        if (_subtitleBuffer.Length > 600)
        {
            _subtitleBuffer.Remove(0, _subtitleBuffer.Length - 300);
        }

        _subtitleWindow.ShowText(_subtitleBuffer.ToString());
    }

    private void OnSubtitleClick(object sender, RoutedEventArgs e)
    {
        _settings.ShowSubtitles = !_settings.ShowSubtitles;
        if (!_settings.ShowSubtitles)
        {
            _subtitleWindow.Clear();
        }

        SubtitleButton.Opacity = _settings.ShowSubtitles ? 1.0 : 0.55;
        _settingsStore.Save(_settings);
    }

    // ---------------------------------------------------------------- Live Vision

    private async void OnLiveVisionClick(object sender, RoutedEventArgs e)
    {
        if (_liveVisionEnabled)
        {
            SetLiveVision(false);
            return;
        }

        if (!await EnsureConnectedAsync())
        {
            return;
        }

        SetLiveVision(true);
    }

    /// <summary>Right-click 👁: pick a screen region and start Live Vision on that region only (Region Watch).</summary>
    private async void OnLiveVisionRightClick(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;

        var snip = new RegionSnipWindow();
        if (snip.ShowDialog() != true || snip.SelectedRegion is not { } region)
        {
            return;
        }

        if (!await EnsureConnectedAsync())
        {
            return;
        }

        SetLiveVision(true);
        _watchRegion = region;
        LiveVisionButton.ToolTip = LocalizationService.Get("RegionWatchActive");
        StatusText.Text = "👁 " + LocalizationService.Get("RegionWatchActive");
    }

    private void SetLiveVision(bool enabled)
    {
        _liveVisionEnabled = enabled;
        if (enabled)
        {
            _liveVisionTimer.Start();
        }
        else
        {
            _liveVisionTimer.Stop();
            _watchRegion = null;
            LiveVisionButton.ToolTip = LocalizationService.Get("TipLiveVision");
        }

        LiveVisionButton.Opacity = enabled ? 1.0 : 0.55;
        LiveVisionButton.Background = new SolidColorBrush(
            (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(
                enabled ? "#6610B981" : "#1FFFFFFF"));
    }

    private async Task LiveVisionTickAsync()
    {
        if (!_liveVisionEnabled || _visionBusy || !_liveClient.IsConnected)
        {
            return;
        }

        _visionBusy = true;
        try
        {
            var region = _watchRegion;
            var jpeg = await Task.Run(() => region is { } r
                ? CaptureService.CaptureRegionJpeg(r, LiveVisionMaxWidth, LiveVisionQuality)
                : CaptureCurrentJpeg(LiveVisionMaxWidth, LiveVisionQuality));
            if (_liveVisionEnabled && _liveClient.IsConnected)
            {
                await _liveClient.SendImageAsync(jpeg);
                _usageTracker.RecordImageSent();
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[Widget] Live Vision frame failed: {ex.Message}");
        }
        finally
        {
            _visionBusy = false;
        }
    }

    // ---------------------------------------------------------------- Region snip

    private async void OnSnipClick(object sender, RoutedEventArgs e)
    {
        var snip = new RegionSnipWindow();
        if (snip.ShowDialog() != true || snip.SelectedRegion is not { } region)
        {
            return;
        }

        try
        {
            // Let the desktop repaint after the overlay closes before grabbing pixels.
            await Task.Delay(150);
            var strokes = snip.AnnotationStrokes
                .Select(s => (IReadOnlyList<System.Drawing.Point>)s)
                .ToList();
            var jpeg = await Task.Run(() => CaptureService.CaptureRegionJpeg(region, annotationStrokes: strokes));

            if (!await EnsureConnectedAsync())
            {
                return;
            }

            await _liveClient.SendImageAsync(jpeg);
            _usageTracker.RecordImageSent();
            StatusText.Text = LocalizationService.Get("ScreenSent");
        }
        catch (Exception ex)
        {
            _lastError = ex.Message;
            StatusText.Text = ex.Message;
        }
    }

    // ---------------------------------------------------------------- Drag & drop

    private void OnWindowDragOver(object sender, System.Windows.DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(System.Windows.DataFormats.FileDrop)
            ? System.Windows.DragDropEffects.Copy
            : System.Windows.DragDropEffects.None;
        e.Handled = true;
    }

    private async void OnWindowDrop(object sender, System.Windows.DragEventArgs e)
    {
        if (e.Data.GetData(System.Windows.DataFormats.FileDrop) is not string[] { Length: > 0 } files)
        {
            return;
        }

        e.Handled = true;

        // Classify / decode off the UI thread.
        var items = await Task.Run(() =>
        {
            var list = new List<(string Name, byte[]? Jpeg, string? Text)>();
            foreach (var path in files.Take(MaxDroppedFiles))
            {
                var (isImage, isText, content) = CaptureService.ClassifyDroppedFile(path);
                var name = Path.GetFileName(path);
                if (isImage)
                {
                    try
                    {
                        list.Add((name, CaptureService.LoadImageFileAsJpeg(path), null));
                    }
                    catch (Exception ex)
                    {
                        System.Diagnostics.Debug.WriteLine($"[Widget] Could not decode {name}: {ex.Message}");
                    }
                }
                else if (isText && !string.IsNullOrWhiteSpace(content))
                {
                    list.Add((name, null, content));
                }
            }

            return list;
        });

        if (items.Count == 0)
        {
            StatusText.Text = LocalizationService.Get("DropUnsupported");
            return;
        }

        if (!await EnsureConnectedAsync())
        {
            return;
        }

        foreach (var (name, jpeg, text) in items)
        {
            if (jpeg is not null)
            {
                await _liveClient.SendImageAsync(jpeg);
                _usageTracker.RecordImageSent();
            }
            else if (text is not null)
            {
                await _liveClient.SendTextPromptAsync($"{name}:{Environment.NewLine}{Environment.NewLine}{text}");
                _usageTracker.RecordTextSent();
            }

            _transcriptWindow.MarkTurnComplete();
            _transcriptWindow.AppendUserDelta($"📎 {name}");
            _transcriptWindow.MarkTurnComplete();
        }

        StatusText.Text = LocalizationService.Get("DropSent", string.Join(", ", items.Select(i => i.Name)));
    }

    // ---------------------------------------------------------------- Push-to-talk

    private async void OnMicPreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (!_settings.PushToTalk)
        {
            return;
        }

        // Suppress the normal Click (start/stop) while push-to-talk is enabled.
        e.Handled = true;
        _pttHeld = true;
        MicButton.CaptureMouse();

        if (!_liveClient.IsConnected && _state != WidgetState.Connecting)
        {
            // Mic starts muted at setup unless the button is still held.
            await ToggleLiveSessionAsync();
            return;
        }

        _audioService.IsMuted = false;
        UpdateMuteVisual();
    }

    private void OnMicPreviewMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_settings.PushToTalk || !_pttHeld)
        {
            return;
        }

        e.Handled = true;
        ReleasePushToTalk();
    }

    private void OnMicLostMouseCapture(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (_pttHeld)
        {
            ReleasePushToTalk();
        }
    }

    private void ReleasePushToTalk()
    {
        _pttHeld = false;
        if (MicButton.IsMouseCaptured)
        {
            MicButton.ReleaseMouseCapture();
        }

        _audioService.IsMuted = true;
        UpdateMuteVisual();

        // Trailing silence lets the server's voice activity detection close the user's turn.
        if (_liveClient.IsConnected)
        {
            _ = _liveClient.SendAudioChunkAsync(PushToTalkSilenceTail, PushToTalkSilenceTail.Length);
        }
    }

    // ---------------------------------------------------------------- Mini Orb

    private void ApplyLayoutMode()
    {
        var orb = _settings.MiniOrbMode && !_orbPeek;
        var workArea = SystemParameters.WorkArea;

        if (orb)
        {
            PillContent.Visibility = Visibility.Collapsed;
            OrbContent.Visibility = Visibility.Visible;
            PillBorder.CornerRadius = new CornerRadius((OrbSize - 8) / 2);
            PillBorder.Padding = new Thickness(0);
            Width = OrbSize;
            Height = OrbSize;

            if (_leftBeforeExpand is double previousLeft)
            {
                Left = previousLeft;
                _leftBeforeExpand = null;
            }
        }
        else
        {
            OrbContent.Visibility = Visibility.Collapsed;
            PillContent.Visibility = Visibility.Visible;
            PillBorder.CornerRadius = new CornerRadius(28);
            PillBorder.Padding = new Thickness(8, 0, 8, 0);

            var targetWidth = _settings.CompactPillMode ? 310.0 : PillWidth;
            var secondaryVis = _settings.CompactPillMode ? Visibility.Collapsed : Visibility.Visible;
            SnipButton.Visibility = secondaryVis;
            LiveVisionButton.Visibility = secondaryVis;
            SubtitleButton.Visibility = secondaryVis;
            OrbButton.Visibility = secondaryVis;

            var wasOrb = Width < targetWidth;
            Width = targetWidth;
            Height = PillHeight;

            // Keep the expanded pill on-screen; remember where the orb was to restore it later.
            if (wasOrb && IsLoaded && Left + targetWidth > workArea.Right)
            {
                _leftBeforeExpand = Left;
                Left = Math.Max(workArea.Left, workArea.Right - targetWidth);
            }
        }
    }

    private void ToggleMiniOrb()
    {
        _settings.MiniOrbMode = !_settings.MiniOrbMode;
        _orbPeek = false;
        if (!_settings.MiniOrbMode)
        {
            _leftBeforeExpand = null;
        }

        ApplyLayoutMode();
        _settingsStore.Save(_settings);
    }

    private void OnOrbClick(object sender, RoutedEventArgs e) => ToggleMiniOrb();

    private void OnWindowMouseEnter(object sender, System.Windows.Input.MouseEventArgs e)
    {
        RestoreOpacity();
        if (_settings.MiniOrbMode && !_orbPeek)
        {
            _orbPeek = true;
            ApplyLayoutMode();
        }
    }

    private void OnWindowMouseLeave(object sender, System.Windows.Input.MouseEventArgs e)
    {
        // The 5s auto-dim delay starts when the mouse leaves the pill.
        _lastMouseMoveOrActiveTick = Environment.TickCount64;
        if (_orbPeek)
        {
            _orbPeek = false;
            ApplyLayoutMode();
        }
    }

    // ---------------------------------------------------------------- State & visuals

    private void SetState(WidgetState state)
    {
        _state = state;
        var (stateBrush, text) = state switch
        {
            WidgetState.Hidden => (StateHiddenBrush, LocalizationService.Get("StateHidden")),
            WidgetState.Idle => (StateIdleBrush, LocalizationService.Get("StateIdle")),
            WidgetState.Connecting => (StateConnectingBrush, LocalizationService.Get("StateConnecting")),
            WidgetState.Listening => (StateListeningBrush, LocalizationService.Get("StateListening")),
            WidgetState.Speaking => (StateSpeakingBrush, LocalizationService.Get("StateSpeaking")),
            WidgetState.Error => (StateErrorBrush, _lastError ?? LocalizationService.Get("StateError")),
            _ => (StateIdleBrush, LocalizationService.Get("StateIdle"))
        };

        StatusDot.Fill = stateBrush;
        OrbDot.Fill = stateBrush;
        OrbContent.ToolTip = text;
        StatusText.Text = text;
        StatusText.ToolTip = state == WidgetState.Error ? _lastError : text;
        MicButton.Background = state is WidgetState.Listening or WidgetState.Speaking
            ? MicActiveBrush
            : (ResolveTheme() == "MinimalLight" ? MicIdleLightBrush : MicIdleBrush);

        if (state == WidgetState.Speaking)
        {
            // Nothing is played in Silent mode, so there is no reason to lower other apps.
            if (_settings.EnableVolumeDucking && !_settings.SilentMode && !_isDucked)
            {
                _volumeDucking.DuckOtherSessions();
                _isDucked = true;
            }
        }
        else if (state is WidgetState.Idle or WidgetState.Error or WidgetState.Hidden)
        {
            ReleaseDucking();
        }

        if (state == WidgetState.Error)
        {
            DiagnosticsService.Log("Error", _lastError ?? "Unknown error");
            SoundCueService.PlayCue(CueType.Error, _settings.EnableSoundCues);
        }

        if (state != WidgetState.Idle && _isDimmed)
        {
            RestoreOpacity();
        }

        UpdateCountdownBadge();
    }

    private void ReleaseDucking()
    {
        if (_isDucked)
        {
            _volumeDucking.RestoreAll();
            _isDucked = false;
        }
    }

    private void UpdateWaveformBars()
    {
        _currentLevel *= 0.78f;
        var isActive = _state is WidgetState.Listening or WidgetState.Speaking;
        var baseAmp = isActive
            ? Math.Max(0.15f, _currentLevel)
            : 0.05f;

        var brush = _state == WidgetState.Speaking ? WaveSpeakingBrush : WaveListeningBrush;

        WaveBar1.Height = 4 + (18 * baseAmp * WaveScales[0]);
        WaveBar1.Background = brush;
        WaveBar2.Height = 4 + (18 * baseAmp * WaveScales[1]);
        WaveBar2.Background = brush;
        WaveBar3.Height = 4 + (18 * baseAmp * WaveScales[2]);
        WaveBar3.Background = brush;
        WaveBar4.Height = 4 + (18 * baseAmp * WaveScales[3]);
        WaveBar4.Background = brush;
        WaveBar5.Height = 4 + (18 * baseAmp * WaveScales[4]);
        WaveBar5.Background = brush;

        if (OrbContent.Visibility == Visibility.Visible)
        {
            var glow = 18 + (22 * baseAmp);
            OrbGlow.Width = glow;
            OrbGlow.Height = glow;
            OrbGlow.Fill = brush;
        }

        if (_state == WidgetState.Speaking && _serverTurnDone && !_audioService.HasBufferedPlaybackAudio)
        {
            SetState(WidgetState.Listening);
        }

        // Restore ducked apps once Gemini has finished speaking and buffered audio has drained.
        if (_isDucked && _state != WidgetState.Speaking && !_audioService.HasBufferedPlaybackAudio)
        {
            ReleaseDucking();
        }
    }

    // ---------------------------------------------------------------- Window events

    private void OnWindowMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left)
        {
            return;
        }

        if (e.ClickCount == 2)
        {
            ToggleMiniOrb();
            return;
        }

        DragMove();

        if (_settings.SnapToEdge)
        {
            var wa = SystemParameters.WorkArea;
            const double snapDist = 18;
            if (Math.Abs(Left - wa.Left) <= snapDist) Left = wa.Left;
            else if (Math.Abs((Left + Width) - wa.Right) <= snapDist) Left = wa.Right - Width;
            if (Math.Abs(Top - wa.Top) <= snapDist) Top = wa.Top;
        }

        // A user drag defines the new anchor; don't snap back to the pre-expand orb position.
        _leftBeforeExpand = null;
        _settings.WindowLeft = Left;
        _settings.WindowTop = Top;
        _settingsStore.Save(_settings);
    }

    private async void OnWindowKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            _sessionWanted = false;
            await _liveClient.DisconnectAsync();
            _audioService.Stop();
            Hide();
            SetState(WidgetState.Hidden);
            EndSessionHousekeeping(playDisconnectCue: true);
        }
    }

    private async void OnMicClick(object sender, RoutedEventArgs e) => await ToggleLiveSessionAsync();
    private void OnMuteClick(object sender, RoutedEventArgs e) => ToggleMute();
    private async void OnScreenClick(object sender, RoutedEventArgs e) => await CaptureAndSendScreenAsync();
    private async void OnScreenRightClick(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        await CaptureAndSendWebcamAsync();
    }

    private async void OnClipboardClick(object sender, RoutedEventArgs e)
    {
        var imgBytes = CaptureService.GetClipboardImageJpeg();
        if (imgBytes is not null && imgBytes.Length > 0)
        {
            if (!await EnsureConnectedAsync())
            {
                return;
            }
            await _liveClient.SendImageAsync(imgBytes);
            _usageTracker.RecordImageSent();
            StatusText.Text = LocalizationService.Get("ClipboardImageSent");
            return;
        }

        var text = ReadClipboardText();
        if (string.IsNullOrWhiteSpace(text))
        {
            StatusText.Text = LocalizationService.Get("ClipboardEmpty");
            return;
        }

        if (!await EnsureConnectedAsync())
        {
            return;
        }

        await _liveClient.SendTextPromptAsync(text);
        _transcriptWindow.MarkTurnComplete();
        _transcriptWindow.AppendUserDelta(text);
        _transcriptWindow.MarkTurnComplete();
        _usageTracker.RecordTextSent();
        StatusText.Text = LocalizationService.Get("ClipboardSent");
    }

    /// <summary>Reads clipboard text and records it in the in-memory clipboard mini-history.</summary>
    private string ReadClipboardText()
    {
        var text = CaptureService.GetClipboardText();
        _clipboardHistory.Add(text);
        return text;
    }

    /// <summary>Right-click on 📋: lists up to 5 recent clipboard texts; picking one sends it to Gemini Live.</summary>
    private void OnClipboardRightClick(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;

        // Lightweight refresh: include whatever is on the clipboard right now (read only on demand, never polled).
        _ = ReadClipboardText();

        var menu = new System.Windows.Controls.ContextMenu
        {
            PlacementTarget = ClipboardButton,
            Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom
        };

        var items = _clipboardHistory.GetItems();
        if (items.Count == 0)
        {
            menu.Items.Add(new System.Windows.Controls.MenuItem
            {
                Header = LocalizationService.Get("ClipboardHistoryEmpty"),
                IsEnabled = false
            });
        }
        else
        {
            foreach (var item in items)
            {
                var entry = new System.Windows.Controls.MenuItem
                {
                    // Plain TextBlock so '_' is not treated as an access key.
                    Header = new System.Windows.Controls.TextBlock { Text = FormatClipboardMenuLabel(item, ClipboardMenuMaxChars) },
                    ToolTip = item.Length > 1000 ? item[..1000] + "…" : item
                };
                var captured = item;
                entry.Click += async (_, _) => await SendClipboardHistoryItemAsync(captured);
                menu.Items.Add(entry);
            }

            menu.Items.Add(new System.Windows.Controls.Separator());
            var clear = new System.Windows.Controls.MenuItem { Header = "🗑 " + LocalizationService.Get("BtnClearTranscript") };
            clear.Click += (_, _) => _clipboardHistory.Clear();
            menu.Items.Add(clear);
        }

        menu.IsOpen = true;
    }

    /// <summary>Single-line, length-capped label for a clipboard history menu entry.</summary>
    public static string FormatClipboardMenuLabel(string text, int maxChars)
    {
        var oneLine = string.Join(' ', (text ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return maxChars > 0 && oneLine.Length > maxChars ? oneLine[..maxChars] + "…" : oneLine;
    }

    private async Task SendClipboardHistoryItemAsync(string text)
    {
        if (string.IsNullOrWhiteSpace(text) || !await EnsureConnectedAsync())
        {
            return;
        }

        _clipboardHistory.Add(text);
        await _liveClient.SendTextPromptAsync(text);
        _transcriptWindow.MarkTurnComplete();
        _transcriptWindow.AppendUserDelta(text);
        _transcriptWindow.MarkTurnComplete();
        _usageTracker.RecordTextSent();
        StatusText.Text = LocalizationService.Get("ClipboardSent");
    }

    private void OnPinClick(object sender, RoutedEventArgs e)
    {
        _settings.AlwaysOnTop = !_settings.AlwaysOnTop;
        Topmost = _settings.AlwaysOnTop;
        PinButton.Opacity = Topmost ? 1.0 : 0.45;
        _settingsStore.Save(_settings);
    }

    private void OnTranscriptClick(object sender, RoutedEventArgs e)
    {
        if (_transcriptWindow.IsVisible)
        {
            _transcriptWindow.Hide();
            return;
        }

        _positioningTranscript = true;
        try
        {
            if (!_settings.DockTranscriptToPill && _settings.TranscriptLeft.HasValue && _settings.TranscriptTop.HasValue)
            {
                var (left, top) = CaptureService.EnsureVisibleOnAnyScreen(
                    _settings.TranscriptLeft, _settings.TranscriptTop, _transcriptWindow.Width, _transcriptWindow.Height);
                _transcriptWindow.Left = left;
                _transcriptWindow.Top = top;
            }
            else
            {
                PositionTranscriptWindow();
            }

            _transcriptWindow.Show();
        }
        finally
        {
            _positioningTranscript = false;
        }
    }

    /// <summary>Applies the persisted transcript size and two-column layout (position is applied on show).</summary>
    private void RestoreTranscriptLayout()
    {
        if (_settings.TranscriptWidth is double width && width > 0)
        {
            _transcriptWindow.Width = Math.Max(_transcriptWindow.MinWidth, width);
        }

        if (_settings.TranscriptHeight is double height && height > 0)
        {
            _transcriptWindow.Height = Math.Max(_transcriptWindow.MinHeight, height);
        }

        _transcriptWindow.SetSideBySide(_settings.TranscriptSideBySide);
    }

    private void OnTranscriptBoundsChanged()
    {
        if (_positioningTranscript || !_transcriptWindow.IsVisible || _transcriptWindow.WindowState != WindowState.Normal)
        {
            return;
        }

        // Debounce: drags and resizes raise many events.
        _transcriptBoundsSaveTimer.Stop();
        _transcriptBoundsSaveTimer.Start();
    }

    private void SaveTranscriptBounds()
    {
        _transcriptBoundsSaveTimer.Stop();
        _settings.TranscriptLeft = _transcriptWindow.Left;
        _settings.TranscriptTop = _transcriptWindow.Top;
        _settings.TranscriptWidth = _transcriptWindow.ActualWidth;
        _settings.TranscriptHeight = _transcriptWindow.ActualHeight;
        _settingsStore.Save(_settings);
    }

    private void PositionTranscriptWindow()
    {
        var workArea = SystemParameters.WorkArea;
        var left = Left + (Width - _transcriptWindow.Width) / 2.0;
        var top = Top + Height + 4;

        // Flip above the pill if there is no room below.
        if (top + _transcriptWindow.Height > workArea.Bottom)
        {
            top = Top - _transcriptWindow.Height - 4;
        }

        left = Math.Max(workArea.Left, Math.Min(left, workArea.Right - _transcriptWindow.Width));
        top = Math.Max(workArea.Top, top);

        // Programmatic (docked) moves must not be persisted as the user's free-floating transcript position.
        var wasPositioning = _positioningTranscript;
        _positioningTranscript = true;
        try
        {
            _transcriptWindow.Left = left;
            _transcriptWindow.Top = top;
        }
        finally
        {
            _positioningTranscript = wasPositioning;
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        Microsoft.Win32.SystemEvents.SessionSwitch -= OnSessionSwitch;
        Microsoft.Win32.SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
        LocalToolsService.ReminderScheduled -= OnReminderScheduled;
        _waveTimer.Stop();
        _activeTimer.Stop();
        _liveVisionTimer.Stop();
        _callCheckTimer.Stop();
        _screenWatchTimer.Stop();
        if (_transcriptBoundsSaveTimer.IsEnabled)
        {
            SaveTranscriptBounds();
        }

        _quickNoteDone?.TrySetResult();
        _quickActionWindow?.Close();
        _pomodoroTimer?.Dispose();
        _wakeWordService.Dispose();
        EndSessionHousekeeping(playDisconnectCue: false);
        _volumeDucking.Dispose();
        _usageTracker.Flush();
        _subtitleWindow.Close();
        _transcriptWindow.ForceClose();
        base.OnClosed(e);
    }

    private void OnSettingsClick(object sender, RoutedEventArgs e) => SettingsRequested?.Invoke();

    private void OnHideClick(object sender, RoutedEventArgs e)
    {
        Hide();
        SetState(WidgetState.Hidden);
    }
}
