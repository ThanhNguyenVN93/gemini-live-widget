using System.Windows;
using GeminiLiveWidget.Models;
using GeminiLiveWidget.Services;
using GeminiLiveWidget.Views;

namespace GeminiLiveWidget;

public partial class App : System.Windows.Application
{
    private Mutex? _singleInstanceMutex;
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

        _singleInstanceMutex = new Mutex(true, "GeminiLiveWidget_SingleInstance_Mutex", out var createdNew);
        if (!createdNew)
        {
            Shutdown();
            return;
        }

        _settingsStore = new SettingsStore();
        _settings = _settingsStore.Load();
        LocalizationService.CurrentLanguage = _settings.Language;

        _audioService = new AudioService();
        _liveClient = new GeminiLiveClient();
        _hotkeyService = new HotkeyService();
        _usageTracker = new UsageTrackerService();

        _trayService = new TrayService();
        _trayService.SetStartupChecked(_settings.StartWithWindows);

        _widgetWindow = new FloatingWidgetWindow(
            _settings,
            _settingsStore,
            _audioService,
            _liveClient,
            _usageTracker);

        _widgetWindow.SettingsRequested += OpenSettings;

        _trayService.ShowHideRequested += () => Dispatcher.Invoke(() => _widgetWindow.ToggleVisibility());
        _trayService.StartStopLiveRequested += () => Dispatcher.Invoke(() => _widgetWindow.ToggleLiveSessionAsync());
        _trayService.PersonaSelected += prompt => Dispatcher.Invoke(() =>
        {
            _settings.SystemInstruction = prompt;
            _settingsStore.Save(_settings);
            _widgetWindow.ApplySettings(_settings);
        });
        _trayService.HistoryRequested += () => Dispatcher.Invoke(() => _widgetWindow.OpenHistory());
        _trayService.PomodoroRequested += () => Dispatcher.Invoke(() => _widgetWindow.StartPomodoro(25));
        _trayService.SettingsRequested += () => Dispatcher.Invoke(OpenSettings);
        _usageTracker.UsageUpdated += stats => Dispatcher.BeginInvoke(() => _trayService?.UpdateUsageTooltip(stats));
        _trayService.CheckUpdatesRequested += () => Dispatcher.Invoke(() => _widgetWindow.CheckForUpdatesAsync());
        _trayService.StartupToggled += enabled => Dispatcher.Invoke(() =>
        {
            _settings.StartWithWindows = enabled;
            TrayService.ApplyStartWithWindows(enabled);
            _settingsStore.Save(_settings);
        });
        _trayService.ExitRequested += () => Dispatcher.Invoke(ExitApplication);

        _hotkeyService.Attach(_widgetWindow);
        RegisterConfiguredHotkeys();

        _widgetWindow.Show();
    }

    private void RegisterConfiguredHotkeys()
    {
        if (_hotkeyService is null || _widgetWindow is null)
        {
            return;
        }

        _hotkeyService.RegisterAll(
            _settings.ToggleHotkey,
            () => Dispatcher.Invoke(() => _widgetWindow.HandleToggleHotkeyAsync()),
            _settings.MuteHotkey,
            () => Dispatcher.Invoke(() => _widgetWindow.ToggleMute()),
            _settings.ScreenCaptureHotkey,
            () => Dispatcher.Invoke(() => _widgetWindow.CaptureAndSendScreenAsync()),
            _settings.QuickAskHotkey,
            () => Dispatcher.Invoke(() => _widgetWindow.QuickAskSelectedTextAsync()),
            _settings.RewriteHotkey,
            () => Dispatcher.Invoke(() => _widgetWindow.SmartRewriteSelectedTextAsync()),
            _settings.QuickActionHotkey,
            () => Dispatcher.Invoke(() => _widgetWindow.OpenQuickActionAtCursorAsync()),
            _settings.QuickNoteHotkey,
            () => Dispatcher.Invoke(() => _widgetWindow.StartQuickNoteAsync()));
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
            _widgetWindow?.ApplySettings(_settings);
            RegisterConfiguredHotkeys();
        };
        _settingsWindow.Show();
    }

    private void ExitApplication()
    {
        _hotkeyService?.Dispose();
        _usageTracker?.Flush();
        _audioService?.Dispose();
        _liveClient?.Dispose();
        _trayService?.Dispose();
        _singleInstanceMutex?.ReleaseMutex();
        _singleInstanceMutex?.Dispose();
        Shutdown();
    }
}
