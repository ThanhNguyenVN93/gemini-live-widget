using System.Diagnostics;
using System.Media;

namespace GeminiLiveWidget.Services;

public enum CueType
{
    Connected,
    Disconnected,
    Error
}

/// <summary>
/// Plays short, non-blocking system sound cues for connection state changes.
/// </summary>
public static class SoundCueService
{
    public static void PlayCue(CueType type, bool enabled = true)
    {
        if (!enabled)
        {
            return;
        }

        SystemSound? selected = type switch
        {
            CueType.Connected => SystemSounds.Asterisk,
            CueType.Disconnected => SystemSounds.Hand,
            CueType.Error => SystemSounds.Exclamation,
            _ => null
        };

        if (selected is not SystemSound sound)
        {
            return;
        }

        _ = Task.Run(() =>
        {
            try
            {
                sound.Play();
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[SoundCue] {ex.Message}");
            }
        });
    }
}
