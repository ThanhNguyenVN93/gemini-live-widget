using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;

namespace GeminiLiveWidget.Services;

/// <summary>
/// Registers and dispatches Win32 global hotkeys (Alt+Space, Alt+M, Alt+S) via an HwndSource hook.
/// </summary>
public sealed class HotkeyService : IDisposable
{
    private const int WmHotkey = 0x0312;
    private const uint ModAlt = 0x0001;
    private const uint ModControl = 0x0002;
    private const uint ModShift = 0x0004;
    private const uint ModWin = 0x0008;
    private const uint ModNoRepeat = 0x4000;

    private readonly Dictionary<int, Action> _callbacks = new();
    private HwndSource? _source;
    private int _nextId = 1000;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    public void Attach(Window window)
    {
        var helper = new WindowInteropHelper(window);
        var hwnd = helper.EnsureHandle();
        _source = HwndSource.FromHwnd(hwnd);
        _source?.AddHook(WndProc);
    }

    public void RegisterAll(
        string toggleHotkey,
        Action onToggle,
        string muteHotkey,
        Action onMute,
        string screenHotkey,
        Action onScreen,
        string? quickAskHotkey = null,
        Action? onQuickAsk = null,
        string? rewriteHotkey = null,
        Action? onRewrite = null,
        string? quickActionHotkey = null,
        Action? onQuickAction = null,
        string? quickNoteHotkey = null,
        Action? onQuickNote = null,
        string? ocrHotkey = null,
        Action? onOcr = null,
        string? translateHotkey = null,
        Action? onTranslate = null)
    {
        UnregisterAll();
        RegisterSingle(toggleHotkey, onToggle);
        RegisterSingle(muteHotkey, onMute);
        RegisterSingle(screenHotkey, onScreen);
        RegisterSingle(quickAskHotkey, onQuickAsk);
        RegisterSingle(rewriteHotkey, onRewrite);
        RegisterSingle(quickActionHotkey, onQuickAction);
        RegisterSingle(quickNoteHotkey, onQuickNote);
        RegisterSingle(ocrHotkey, onOcr);
        RegisterSingle(translateHotkey, onTranslate);
    }

    private void RegisterSingle(string? hotkeyText, Action? callback)
    {
        if (_source is null || callback is null || string.IsNullOrWhiteSpace(hotkeyText) ||
            !TryParseHotkey(hotkeyText, out var modifiers, out var vk))
        {
            return;
        }

        var id = _nextId++;
        if (RegisterHotKey(_source.Handle, id, modifiers | ModNoRepeat, vk))
        {
            _callbacks[id] = callback;
        }
    }

    public static bool TryParseHotkey(string text, out uint modifiers, out uint virtualKey)
    {
        modifiers = 0;
        virtualKey = 0;

        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var parts = text.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        Key? mainKey = null;

        foreach (var part in parts)
        {
            if (part.Equals("Alt", StringComparison.OrdinalIgnoreCase))
            {
                modifiers |= ModAlt;
            }
            else if (part.Equals("Ctrl", StringComparison.OrdinalIgnoreCase) ||
                     part.Equals("Control", StringComparison.OrdinalIgnoreCase))
            {
                modifiers |= ModControl;
            }
            else if (part.Equals("Shift", StringComparison.OrdinalIgnoreCase))
            {
                modifiers |= ModShift;
            }
            else if (part.Equals("Win", StringComparison.OrdinalIgnoreCase))
            {
                modifiers |= ModWin;
            }
            else if (Enum.TryParse<Key>(part, ignoreCase: true, out var parsed))
            {
                mainKey = parsed;
            }
        }

        if (mainKey is null || mainKey == Key.None)
        {
            return false;
        }

        virtualKey = (uint)KeyInterop.VirtualKeyFromKey(mainKey.Value);
        return virtualKey != 0;
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmHotkey)
        {
            var id = wParam.ToInt32();
            if (_callbacks.TryGetValue(id, out var action))
            {
                action();
                handled = true;
            }
        }

        return IntPtr.Zero;
    }

    public void UnregisterAll()
    {
        if (_source is not null)
        {
            foreach (var id in _callbacks.Keys)
            {
                UnregisterHotKey(_source.Handle, id);
            }
        }
        _callbacks.Clear();
    }

    public void Dispose()
    {
        UnregisterAll();
        _source?.RemoveHook(WndProc);
        _source = null;
    }
}
