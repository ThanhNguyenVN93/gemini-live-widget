using System.Windows;
using GeminiLiveWidget.Models;
using GeminiLiveWidget.Services;
using GeminiLiveWidget.Views;

namespace GeminiLiveWidget;

public partial class App : System.Windows.Application
{
    private Mutex? _singleInstanceMutex;
    private EventWaitHandle? _showEvent;
    private CancellationTokenSource? _wakeupCts;
    private SettingsStore? _settingsStore;
    private AppSettings _settings = new();
    private TrayService? _trayService;
    private HotkeyService? _hotkeyService;
    private AudioService? _audioService;
    private GeminiLiveClient? _liveClient;
    private UsageTrackerService? _usageTracker;
    private FloatingWidgetWindow? _widgetWindow;
    private SettingsWindow? _settingsWindow;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        DispatcherUnhandledException += (_, exArgs) =>
        {
            LogCrash(exArgs.Exception);
            System.Windows.MessageBox.Show(exArgs.Exception.Message, "Gemini Live Widget", MessageBoxButton.OK, MessageBoxImage.Error);
            exArgs.Handled = true;
        };

        _singleInstanceMutex = new Mutex(true, "GeminiLiveWidget_SingleInstance_Mutex", out var createdNew);
        if (!createdNew)
        {
            // Nếu được khởi động lại bởi auto-update (--updated-from <pid>), process cũ đang thoát:
            // chờ nó nhả mutex thay vì tự thoát ngay (nếu thoát ngay thì sau update không có bản nào chạy).
            if (TryTakeOverFromUpdater(e.Args))
            {
                createdNew = true;
            }
            else
            {
                try
                {
                    using var existingEvent = EventWaitHandle.OpenExisting("GeminiLiveWidget_Show_Event");
                    existingEvent.Set();
                }
                catch { }
                Shutdown();
                return;
            }
        }

        _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, "GeminiLiveWidget_Show_Event");
        _wakeupCts = new CancellationTokenSource();
        var wakeToken = _wakeupCts.Token;
        _ = Task.Run(() =>
        {
            while (!wakeToken.IsCancellationRequested)
            {
                if (_showEvent.WaitOne(500) && !wakeToken.IsCancellationRequested)
                {
                    Dispatcher.BeginInvoke(() =>
                    {
                        if (_widgetWindow is not null)
                        {
                            _widgetWindow.Show();
                            _widgetWindow.Activate();
                        }
                    });
                }
            }
        }, wakeToken);

        _settingsStore = new SettingsStore();
        _settings = _settingsStore.Load();
        LocalizationService.CurrentLanguage = _settings.Language;

        _audioService = new AudioService();
        _liveClient = new GeminiLiveClient();
        _hotkeyService = new HotkeyService();
        _usageTracker = new UsageTrackerService();

        _trayService = new TrayService();
        _trayService.SetStartupChecked(_settings.StartWithWindows);
        _trayService.ExitRequested += () => Dispatcher.Invoke(ExitApplication);

        try
        {
            _widgetWindow = new FloatingWidgetWindow(
                _settings,
                _settingsStore,
                _audioService,
                _liveClient,
                _usageTracker);
        }
        catch (Exception ex)
        {
            LogCrash(ex);
            System.Windows.MessageBox.Show(ex.Message, "Gemini Live Widget — Startup Error", MessageBoxButton.OK, MessageBoxImage.Error);
            ExitApplication();
            return;
        }

        _widgetWindow.SettingsRequested += OpenSettings;

        _trayService.ShowHideRequested += () => Dispatcher.BeginInvoke(() => _widgetWindow.ToggleVisibility());
        _trayService.StartStopLiveRequested += () => Dispatcher.BeginInvoke(() => FireAndForget(_widgetWindow.ToggleLiveSessionAsync(), nameof(_widgetWindow.ToggleLiveSessionAsync)));
        _trayService.PersonaSelected += prompt => Dispatcher.BeginInvoke(() =>
        {
            _settings.SystemInstruction = prompt;
            _settingsStore.Save(_settings);
            _widgetWindow.ApplySettings(_settings);
        });
        _trayService.HistoryRequested += () => Dispatcher.BeginInvoke(() => _widgetWindow.OpenHistory());
        _trayService.PomodoroRequested += () => Dispatcher.BeginInvoke(() => _widgetWindow.StartPomodoro(25));
        _trayService.SettingsRequested += () => Dispatcher.BeginInvoke(OpenSettings);
        _usageTracker.UsageUpdated += stats => Dispatcher.BeginInvoke(() => _trayService?.UpdateUsageTooltip(stats));
        _trayService.CheckUpdatesRequested += () => Dispatcher.BeginInvoke(() => FireAndForget(_widgetWindow.CheckForUpdatesAsync(), nameof(_widgetWindow.CheckForUpdatesAsync)));
        _trayService.StartupToggled += enabled => Dispatcher.BeginInvoke(() =>
        {
            _settings.StartWithWindows = enabled;
            TrayService.ApplyStartWithWindows(enabled);
            _settingsStore.Save(_settings);
        });
        _trayService.SyncQuickToggles(_settings);
        _trayService.QuickToggleChanged += (setting, enabled) => Dispatcher.BeginInvoke(() =>
        {
            if (!TrayService.TrySetQuickToggle(_settings, setting, enabled))
            {
                return;
            }

            _settingsStore.Save(_settings);
            _widgetWindow.ApplySettings(_settings);
        });
        _trayService.MacroSelected += macro => Dispatcher.BeginInvoke(() =>
        {
            _widgetWindow.ApplyMacro(macro);
            _trayService.SyncQuickToggles(_settings);
        });

        _hotkeyService.Attach(_widgetWindow);
        RegisterConfiguredHotkeys();

        _widgetWindow.Show();

        RunStartupMaintenance();
    }

    /// <summary>
    /// Background startup tasks: auto-clean old history/recordings (per RetentionDays) and run the
    /// health check, surfacing a toast only when something needs attention.
    /// </summary>
    private void RunStartupMaintenance()
    {
        var apiKey = SettingsStore.DecryptApiKey(_settings.EncryptedApiKey);
        var retentionDays = _settings.RetentionDays;
        var historyDir = new HistoryService().HistoryDirectory;
        var recordingsDir = AudioService.DefaultRecordingsDirectory;

        _ = Task.Run(async () =>
        {
            try
            {
                var deleted = HistoryService.CleanupOldFiles(historyDir, retentionDays, "*.md") +
                              HistoryService.CleanupOldFiles(recordingsDir, retentionDays, "*.wav");
                if (deleted > 0)
                {
                    DiagnosticsService.Log("Cleanup", $"Removed {deleted} file(s) older than {retentionDays} days");
                }

                var result = await HealthCheckService.RunAsync(apiKey).ConfigureAwait(false);
                if (!result.AllOk)
                {
                    ToastService.Show(LocalizationService.Get("HealthCheckTitle"), result.Summary, 6000);
                }
            }
            catch (Exception ex)
            {
                DiagnosticsService.Log("Health", $"Startup check failed: {ex.GetType().Name}");
            }
        });
    }

    private void RegisterConfiguredHotkeys()
    {
        if (_hotkeyService is null || _widgetWindow is null)
        {
            return;
        }

        _hotkeyService.RegisterAll(
            _settings.ToggleHotkey,
            // HandleToggleHotkeyAsync là "async void" (không phải async Task): exception của nó
            // không thể bọc bằng FireAndForget(Task) — nhưng đã an toàn vì async void post exception
            // lên SynchronizationContext của UI thread, nơi DispatcherUnhandledException (đăng ký ở
            // OnStartup) bắt được, không bay mất như Task thường.
            () => Dispatcher.BeginInvoke(() => _widgetWindow.HandleToggleHotkeyAsync()),
            _settings.MuteHotkey,
            () => Dispatcher.BeginInvoke(() => _widgetWindow.ToggleMute()),
            _settings.ScreenCaptureHotkey,
            () => Dispatcher.BeginInvoke(() => FireAndForget(_widgetWindow.CaptureAndSendScreenAsync(), nameof(_widgetWindow.CaptureAndSendScreenAsync))),
            _settings.QuickAskHotkey,
            () => Dispatcher.BeginInvoke(() => FireAndForget(_widgetWindow.QuickAskSelectedTextAsync(), nameof(_widgetWindow.QuickAskSelectedTextAsync))),
            _settings.RewriteHotkey,
            () => Dispatcher.BeginInvoke(() => FireAndForget(_widgetWindow.SmartRewriteSelectedTextAsync(), nameof(_widgetWindow.SmartRewriteSelectedTextAsync))),
            _settings.QuickActionHotkey,
            () => Dispatcher.BeginInvoke(() => FireAndForget(_widgetWindow.OpenQuickActionAtCursorAsync(), nameof(_widgetWindow.OpenQuickActionAtCursorAsync))),
            _settings.QuickNoteHotkey,
            () => Dispatcher.BeginInvoke(() => FireAndForget(_widgetWindow.StartQuickNoteAsync(), nameof(_widgetWindow.StartQuickNoteAsync))),
            _settings.OcrHotkey,
            () => Dispatcher.BeginInvoke(() => FireAndForget(_widgetWindow.CaptureAndOcrRegionAsync(), nameof(_widgetWindow.CaptureAndOcrRegionAsync))),
            _settings.TranslateHotkey,
            () => Dispatcher.BeginInvoke(() => FireAndForget(_widgetWindow.TranslateClipboardAsync(), nameof(_widgetWindow.TranslateClipboardAsync))));
    }

    // Hotkey callback đăng ký qua Dispatcher.BeginInvoke(() => _ = SomeAsyncMethod()) ném exception
    // thì không ai quan sát Task đó — tùy cấu hình runtime có thể làm sập cả app (unobserved task
    // exception) và luôn luôn nuốt lỗi im lặng, người dùng bấm hotkey không thấy phản hồi gì cả mà
    // cũng không biết vì sao. Quan sát lỗi bằng ContinueWith và ghi log thay vì để bay mất.
    private static void FireAndForget(Task task, string actionName)
    {
        task.ContinueWith(t =>
        {
            var ex = t.Exception?.GetBaseException();
            DiagnosticsService.Log("Hotkey", $"{actionName} failed: {ex?.Message}");
        }, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously);
    }

    private void OpenSettings()
    {
        if (_settingsWindow is { IsLoaded: true })
        {
            _settingsWindow.Activate();
            return;
        }

        _settingsWindow = new SettingsWindow(_settings, _settingsStore!, _usageTracker);
        _settingsWindow.SettingsSaved += updated =>
        {
            _settings = updated;
            LocalizationService.CurrentLanguage = _settings.Language;
            TrayService.ApplyStartWithWindows(_settings.StartWithWindows);
            _trayService?.SetStartupChecked(_settings.StartWithWindows);
            _trayService?.RefreshLocalization();
            _trayService?.SyncQuickToggles(_settings);
            _widgetWindow?.ApplySettings(_settings);
            RegisterConfiguredHotkeys();
        };
        _settingsWindow.Show();
    }

    // Instance mới sau auto-update: chờ process cũ (PID trong --updated-from) thoát & nhả mutex,
    // rồi giành mutex để trở thành instance chính. Trả true nếu đã giành được.
    private bool TryTakeOverFromUpdater(string[] args)
    {
        int idx = Array.IndexOf(args, "--updated-from");
        if (idx < 0 || idx + 1 >= args.Length) return false;
        if (!int.TryParse(args[idx + 1], out int oldPid)) return false;

        try
        {
            using var old = System.Diagnostics.Process.GetProcessById(oldPid);
            old.WaitForExit(10000); // tối đa 10s chờ process cũ thoát hẳn
        }
        catch { /* process cũ đã thoát rồi → đi tiếp giành mutex */ }

        try
        {
            // Mutex đang tồn tại nhưng ta chưa sở hữu; WaitOne để giành sau khi process cũ nhả.
            return _singleInstanceMutex!.WaitOne(TimeSpan.FromSeconds(5));
        }
        catch (AbandonedMutexException)
        {
            // Process cũ bị kill mà chưa nhả → mutex "abandoned" nhưng ta vẫn sở hữu được.
            return true;
        }
        catch { return false; }
    }

    /// <summary>Thoát sạch (nhả mutex, dispose tray/audio...) — dùng cho luồng restart sau update.</summary>
    public void BeginCleanExit() => ExitApplication();

    private void ExitApplication()
    {
        try { _wakeupCts?.Cancel(); } catch { }
        try { _widgetWindow?.Close(); } catch { }
        try { _settingsWindow?.Close(); } catch { }
        _showEvent?.Dispose();
        _hotkeyService?.Dispose();
        _usageTracker?.Flush();
        _audioService?.Dispose();
        _liveClient?.Dispose();
        _trayService?.Dispose();
        try { _singleInstanceMutex?.ReleaseMutex(); } catch { }
        _singleInstanceMutex?.Dispose();
        _wakeupCts?.Dispose();
        Shutdown();
    }

    private static void LogCrash(Exception ex)
    {
        try
        {
            var dir = System.IO.Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "GeminiLiveWidget");
            System.IO.Directory.CreateDirectory(dir);
            System.IO.File.AppendAllText(
                System.IO.Path.Combine(dir, "crash.log"),
                $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {ex}\n\n");
        }
        catch { }
    }
}
