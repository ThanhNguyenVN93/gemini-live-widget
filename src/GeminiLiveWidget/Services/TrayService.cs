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
    private readonly Icon _trayIcon;

    public event Action? ShowHideRequested;
    public event Action? StartStopLiveRequested;
    public event Action<string>? PersonaSelected;
    public event Action? HistoryRequested;
    public event Action? PomodoroRequested;
    public event Action? SettingsRequested;
    public event Action? CheckUpdatesRequested;
    public event Action<bool>? StartupToggled;
    public event Action? ExitRequested;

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

        var menu = new ContextMenuStrip();
        menu.Items.Add(_showHideItem);
        menu.Items.Add(_startStopItem);
        menu.Items.Add(_personaMenu);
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
    }

    public void SetStartupChecked(bool enabled)
    {
        _startupItem.Checked = enabled;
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

        return Icon.FromHandle(bmp.GetHicon());
    }

    public void Dispose()
    {
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        _trayIcon.Dispose();
    }
}
