using System.Diagnostics;
using NAudio.CoreAudioApi;

namespace GeminiLiveWidget.Services;

/// <summary>
/// Temporarily lowers the volume of other applications' audio sessions (e.g. while Gemini speaks)
/// and restores the original levels afterwards. All COM calls are guarded.
/// </summary>
public sealed class VolumeDuckingService : IDisposable
{
    private readonly object _gate = new();
    private readonly Dictionary<string, (AudioSessionControl Session, float OriginalVolume)> _ducked = new(StringComparer.Ordinal);

    public bool IsDucked
    {
        get
        {
            lock (_gate)
            {
                return _ducked.Count > 0;
            }
        }
    }

    public void DuckOtherSessions(float targetVolume = 0.25f)
    {
        targetVolume = Math.Clamp(targetVolume, 0f, 1f);
        var ownPid = (uint)Environment.ProcessId;

        lock (_gate)
        {
            try
            {
                using var enumerator = new MMDeviceEnumerator();
                using var device = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
                var sessions = device.AudioSessionManager.Sessions;
                for (var i = 0; i < sessions.Count; i++)
                {
                    try
                    {
                        var session = sessions[i];
                        if (session.GetProcessID == ownPid || session.IsSystemSoundsSession)
                        {
                            continue;
                        }

                        var key = session.GetSessionInstanceIdentifier;
                        if (string.IsNullOrEmpty(key) || _ducked.ContainsKey(key))
                        {
                            continue;
                        }

                        var original = session.SimpleAudioVolume.Volume;
                        _ducked[key] = (session, original);
                        session.SimpleAudioVolume.Volume = Math.Min(original, targetVolume);
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine($"[VolumeDucking] Skipped session: {ex.Message}");
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[VolumeDucking] Duck failed: {ex.Message}");
            }
        }
    }

    public void RestoreAll()
    {
        lock (_gate)
        {
            foreach (var (session, original) in _ducked.Values)
            {
                try
                {
                    session.SimpleAudioVolume.Volume = original;
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"[VolumeDucking] Restore failed: {ex.Message}");
                }

                try { session.Dispose(); } catch { }
            }

            _ducked.Clear();
        }
    }

    public void Dispose() => RestoreAll();
}
