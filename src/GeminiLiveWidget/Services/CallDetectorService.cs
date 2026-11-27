using System.Diagnostics;

namespace GeminiLiveWidget.Services;

/// <summary>
/// Detects whether common voice/video call apps are currently running so the widget can auto-mute.
/// </summary>
public static class CallDetectorService
{
    private static readonly HashSet<string> CallProcessNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Zoom",
        "Teams",
        "ms-teams",
        "Discord",
        "Skype",
        "webexmta"
    };

    public static bool IsCallAppRunning()
    {
        // Process.GetProcesses() trả về handle cho TOÀN BỘ tiến trình hệ thống cùng lúc. `return`
        // sớm khi tìm thấy match chỉ chạy `finally` của phần tử hiện tại trong foreach — mọi Process
        // handle còn lại trong mảng bị bỏ lại không Dispose, rò mỗi 5 giây (chu kỳ gọi hàm này).
        var all = Array.Empty<Process>();
        try
        {
            all = Process.GetProcesses();
            foreach (var proc in all)
            {
                try
                {
                    if (CallProcessNames.Contains(proc.ProcessName))
                    {
                        return true;
                    }
                }
                catch
                {
                    // Process may have exited between GetProcesses() and ProcessName access
                }
            }
        }
        catch
        {
            // Ignore process enumeration errors
        }
        finally
        {
            foreach (var proc in all)
            {
                try { proc.Dispose(); } catch { }
            }
        }

        return false;
    }

    public static bool IsKnownCallProcessName(string processName)
        => !string.IsNullOrWhiteSpace(processName) && CallProcessNames.Contains(processName.Trim());
}
