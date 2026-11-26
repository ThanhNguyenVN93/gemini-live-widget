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
        try
        {
            foreach (var proc in Process.GetProcesses())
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
                finally
                {
                    proc.Dispose();
                }
            }
        }
        catch
        {
            // Ignore process enumeration errors
        }

        return false;
    }

    public static bool IsKnownCallProcessName(string processName)
        => !string.IsNullOrWhiteSpace(processName) && CallProcessNames.Contains(processName.Trim());
}
