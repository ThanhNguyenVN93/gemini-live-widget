using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using Microsoft.Win32;

namespace GeminiLiveWidget.Services;

/// <summary>
/// Manages the Windows System Tray icon, context menu, and Windows startup registration.
/// </summary>
public sealed class TrayService : IDisposable
{
    private const string RunRegistryPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string AppRegistryName = "GeminiLiveWidget";

    [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true)]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    private readonly NotifyIcon _notifyIcon;
    private readonly ToolStripMenuItem _showHideItem;
    private readonly ToolStripMenuItem _startStopItem;
    private readonly ToolStripMenuItem _personaMenu;
    private readonly ToolStripMenuItem _historyItem;
    private readonly ToolStripMenuItem _pomodoroItem;
    private readonly ToolStripMenuItem _settingsItem;
    private readonly ToolStripMenuItem _updateItem;
    private readonly ToolStripMenuItem _startupItem;
    private readonly ToolStripMenuItem _exitItem;
    private readonly ToolStripMenuItem _quickTogglesMenu;
    private readonly ToolStripMenuItem _macrosMenu;
    private readonly ToolStripMenuItem _macroMeetingItem;
    private readonly ToolStripMenuItem _macroCodingItem;
    private readonly Dictionary<string, ToolStripMenuItem> _quickToggleItems = new(StringComparer.Ordinal);
    private readonly Icon _trayIcon;

    /// <summary>Setting names exposed as tray Quick Toggles, with their localization label keys.</summary>
    public static readonly IReadOnlyList<(string Setting, string LabelKey)> QuickToggleDefinitions =
    [
        (nameof(Models.AppSettings.DictationMode), "LblDictationMode"),
        (nameof(Models.AppSettings.SilentMode), "LblSilentMode"),
        (nameof(Models.AppSettings.EnableSilenceGate), "LblSilenceGate"),
        (nameof(Models.AppSettings.AutoTheme), "LblAutoTheme")
    ];

    public const string MacroMeeting = "meeting";
    public const string MacroCoding = "coding";

    public event Action? ShowHideRequested;
    public event Action? StartStopLiveRequested;
    public event Action<string>? PersonaSelected;
    public event Action? HistoryRequested;
    public event Action? PomodoroRequested;
    public event Action? SettingsRequested;
    public event Action? CheckUpdatesRequested;
    public event Action<bool>? StartupToggled;
    public event Action? ExitRequested;

    /// <summary>Raised when a Quick Toggle is clicked: (setting name, new checked state).</summary>
    public event Action<string, bool>? QuickToggleChanged;

    /// <summary>Raised when a Mode Macro is chosen ("meeting" / "coding").</summary>
    public event Action<string>? MacroSelected;

    public TrayService()
    {
        _trayIcon = CreateDefaultIcon();

        _showHideItem = new ToolStripMenuItem();
        _showHideItem.Click += (_, _) => ShowHideRequested?.Invoke();

        _startStopItem = new ToolStripMenuItem();
        _startStopItem.Click += (_, _) => StartStopLiveRequested?.Invoke();

        _personaMenu = new ToolStripMenuItem();
        foreach (var (label, prompt) in new (string, string)[]
        {
            ("Mặc định (Tiếng Việt)", "Trả lời ngắn gọn, súc tích, tự nhiên bằng tiếng Việt, không đọc ký tự markdown."),
            ("Tự động theo ngôn ngữ nói", "Trả lời ngắn gọn, súc tích, tự nhiên theo đúng ngôn ngữ người dùng đang nói, không đọc ký tự markdown."),
            ("Trợ lý Lập trình (Dev)", "Bạn là kỹ sư phần mềm senior. Trả lời ngắn gọn, đi thẳng vào nguyên nhân và giải pháp kỹ thuật bằng tiếng Việt, không đọc ký tự markdown."),
            ("Luyện nói Tiếng Anh", "You are a friendly English speaking coach. Reply naturally in concise English, gently correct grammar mistakes, and ask a follow-up question."),
            ("Phiên dịch song ngữ", "Bạn là phiên dịch viên chuyên nghiệp. Nếu người dùng nói tiếng Việt hãy dịch sang tiếng Anh tự nhiên; nếu nói tiếng Anh hoặc ngôn ngữ khác hãy dịch sang tiếng Việt.")
        })
        {
            var item = new ToolStripMenuItem(label);
            item.Click += (_, _) => PersonaSelected?.Invoke(prompt);
            _personaMenu.DropDownItems.Add(item);
        }

        _historyItem = new ToolStripMenuItem();
        _historyItem.Click += (_, _) => HistoryRequested?.Invoke();

        _pomodoroItem = new ToolStripMenuItem();
        _pomodoroItem.Click += (_, _) => PomodoroRequested?.Invoke();

        _settingsItem = new ToolStripMenuItem();
        _settingsItem.Click += (_, _) => SettingsRequested?.Invoke();

        _updateItem = new ToolStripMenuItem();
        _updateItem.Click += (_, _) => CheckUpdatesRequested?.Invoke();

        _startupItem = new ToolStripMenuItem { CheckOnClick = true };
        _startupItem.Click += (_, _) => StartupToggled?.Invoke(_startupItem.Checked);

        _exitItem = new ToolStripMenuItem();
        _exitItem.Click += (_, _) => ExitRequested?.Invoke();

        _quickTogglesMenu = new ToolStripMenuItem();
        foreach (var (setting, _) in QuickToggleDefinitions)
        {
            var item = new ToolStripMenuItem { CheckOnClick = true };
            item.Click += (_, _) => QuickToggleChanged?.Invoke(setting, item.Checked);
            _quickToggleItems[setting] = item;
            _quickTogglesMenu.DropDownItems.Add(item);
        }

        _macroMeetingItem = new ToolStripMenuItem();
        _macroMeetingItem.Click += (_, _) => MacroSelected?.Invoke(MacroMeeting);
        _macroCodingItem = new ToolStripMenuItem();
        _macroCodingItem.Click += (_, _) => MacroSelected?.Invoke(MacroCoding);
        _macrosMenu = new ToolStripMenuItem();
        _macrosMenu.DropDownItems.Add(_macroMeetingItem);
        _macrosMenu.DropDownItems.Add(_macroCodingItem);

        var menu = new ContextMenuStrip();
        menu.Items.Add(_showHideItem);
        menu.Items.Add(_startStopItem);
        menu.Items.Add(_personaMenu);
        menu.Items.Add(_quickTogglesMenu);
        menu.Items.Add(_macrosMenu);
        menu.Items.Add(_historyItem);
        menu.Items.Add(_pomodoroItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(_settingsItem);
        menu.Items.Add(_updateItem);
        menu.Items.Add(_startupItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(_exitItem);

        _notifyIcon = new NotifyIcon
        {
            Icon = _trayIcon,
            Visible = true,
            Text = LocalizationService.Get("AppTitle"),
            ContextMenuStrip = menu
        };
        _notifyIcon.DoubleClick += (_, _) => ShowHideRequested?.Invoke();

        RefreshLocalization();
    }

    public void RefreshLocalization()
    {
        _notifyIcon.Text = LocalizationService.Get("AppTitle");
        _showHideItem.Text = LocalizationService.Get("TrayShowHide");
        _startStopItem.Text = LocalizationService.Get("TrayStartStop");
        _personaMenu.Text = LocalizationService.Get("TrayPersona");
        _historyItem.Text = LocalizationService.Get("TrayHistory");
        _pomodoroItem.Text = LocalizationService.Get("TrayPomodoro");
        _settingsItem.Text = LocalizationService.Get("TraySettings");
        _updateItem.Text = LocalizationService.Get("TrayCheckUpdates");
        _startupItem.Text = LocalizationService.Get("TrayStartup");
        _exitItem.Text = LocalizationService.Get("TrayExit");
        _quickTogglesMenu.Text = LocalizationService.Get("TrayQuickToggles");
        foreach (var (setting, labelKey) in QuickToggleDefinitions)
        {
            _quickToggleItems[setting].Text = LocalizationService.Get(labelKey);
        }

        _macrosMenu.Text = LocalizationService.Get("TrayMacros");
        _macroMeetingItem.Text = LocalizationService.Get("MacroMeeting");
        _macroCodingItem.Text = LocalizationService.Get("MacroCoding");
    }

    public void SetStartupChecked(bool enabled)
    {
        _startupItem.Checked = enabled;
    }

    /// <summary>Updates the Quick Toggle check marks to match <paramref name="settings"/>.</summary>
    public void SyncQuickToggles(Models.AppSettings settings)
    {
        foreach (var (setting, _) in QuickToggleDefinitions)
        {
            if (TryGetQuickToggle(settings, setting, out var value))
            {
                _quickToggleItems[setting].Checked = value;
            }
        }
    }

    /// <summary>Reads a Quick Toggle setting by name. Returns false for unknown names.</summary>
    public static bool TryGetQuickToggle(Models.AppSettings settings, string setting, out bool value)
    {
        switch (setting)
        {
            case nameof(Models.AppSettings.DictationMode): value = settings.DictationMode; return true;
            case nameof(Models.AppSettings.SilentMode): value = settings.SilentMode; return true;
            case nameof(Models.AppSettings.EnableSilenceGate): value = settings.EnableSilenceGate; return true;
            case nameof(Models.AppSettings.AutoTheme): value = settings.AutoTheme; return true;
            default: value = false; return false;
        }
    }

    /// <summary>Writes a Quick Toggle setting by name. Returns false for unknown names.</summary>
    public static bool TrySetQuickToggle(Models.AppSettings settings, string setting, bool value)
    {
        switch (setting)
        {
            case nameof(Models.AppSettings.DictationMode): settings.DictationMode = value; return true;
            case nameof(Models.AppSettings.SilentMode): settings.SilentMode = value; return true;
            case nameof(Models.AppSettings.EnableSilenceGate): settings.EnableSilenceGate = value; return true;
            case nameof(Models.AppSettings.AutoTheme): settings.AutoTheme = value; return true;
            default: return false;
        }
    }

    public void UpdateUsageTooltip(Models.UsageStats stats)
    {
        var text = $"Gemini Live — {stats.TotalTokens:N0} tok | {stats.TotalSeconds / 60}m";
        _notifyIcon.Text = text.Length <= 63 ? text : text[..63];
    }

    public static void ApplyStartWithWindows(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunRegistryPath, writable: true);
            if (key is null)
            {
                return;
            }

            if (enabled)
            {
                var exePath = Environment.ProcessPath;
                if (!string.IsNullOrEmpty(exePath))
                {
                    key.SetValue(AppRegistryName, $"\"{exePath}\"");
                }
            }
            else
            {
                key.DeleteValue(AppRegistryName, throwOnMissingValue: false);
            }
        }
        catch
        {
            // Ignore registry permission errors in restricted environments
        }
    }

    private static Icon CreateDefaultIcon()
    {
        var icoPath = System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "app.ico");
        if (System.IO.File.Exists(icoPath))
        {
            try
            {
                return new Icon(icoPath);
            }
            catch { }
        }

        using var bmp = new Bitmap(32, 32);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Color.Transparent);

        using var bgBrush = new LinearGradientBrush(
            new Rectangle(2, 2, 28, 28),
            Color.FromArgb(255, 59, 130, 246),
            Color.FromArgb(255, 139, 92, 246),
            45f);
        g.FillEllipse(bgBrush, 2, 2, 28, 28);

        using var micPen = new Pen(Color.White, 2.5f)
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round
        };
        g.DrawRectangle(micPen, 13, 8, 6, 10);
        g.DrawArc(micPen, 10, 12, 12, 10, 0, 180);
        g.DrawLine(micPen, 16, 22, 16, 25);

        var hIcon = bmp.GetHicon();
        try
        {
            using var temp = Icon.FromHandle(hIcon);
            return (Icon)temp.Clone();
        }
        finally
        {
            DestroyIcon(hIcon);
        }
    }

    public void Dispose()
    {
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        _trayIcon.Dispose();
    }
}
