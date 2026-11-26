using System.Diagnostics;
using NAudio.CoreAudioApi;

namespace GeminiLiveWidget.Services;

/// <summary>
/// Temporarily lowers the volume of other applications' audio sessions (e.g. while Gemini speaks)
/// and restores the original levels afterwards, with a short smooth fade. All work (COM enumeration
/// and fading) runs on a serialized background queue so the UI thread is never blocked; operations
/// run strictly in call order, and a superseded fade snaps to its final level instead of sleeping.
/// All COM calls are guarded.
/// </summary>
public sealed class VolumeDuckingService : IDisposable
{
    private const int FadeSteps = 4;
    private const int FadeStepDelayMs = 40;

    private readonly object _gate = new();
    private readonly Dictionary<string, (AudioSessionControl Session, float OriginalVolume)> _ducked = new(StringComparer.Ordinal);

    private readonly object _queueGate = new();
    private Task _queue = Task.CompletedTask;
    private int _generation;
    private bool _disposed;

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
        Enqueue(generation => DuckCore(targetVolume, generation));
    }

    public void RestoreAll() => Enqueue(RestoreCore);

    private void Enqueue(Action<int> work)
    {
        lock (_queueGate)
        {
            if (_disposed)
            {
                return;
            }

            var generation = Interlocked.Increment(ref _generation);
            _queue = _queue.ContinueWith(
                _ =>
                {
                    try
                    {
                        work(generation);
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine($"[VolumeDucking] Background operation failed: {ex.Message}");
                    }
                },
                CancellationToken.None,
                TaskContinuationOptions.None,
                TaskScheduler.Default);
        }
    }

    /// <summary>True when a newer duck/restore request has been queued after this one.</summary>
    private bool IsSuperseded(int generation) => Volatile.Read(ref _generation) != generation;

    private void DuckCore(float targetVolume, int generation)
    {
        var ownPid = (uint)Environment.ProcessId;
        var fades = new List<(AudioSessionControl Session, float From, float To)>();

        lock (_gate)
        {
            try
            {
                using var enumerator = new MMDeviceEnumerator();
                using var device = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
                var sessions = device.AudioSessionManager.Sessions;
                for (var i = 0; i < sessions.Count; i++)
                {
                    AudioSessionControl? session = null;
                    var kept = false;
                    try
                    {
                        session = sessions[i];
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
                        kept = true;
                        fades.Add((session, original, Math.Min(original, targetVolume)));
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine($"[VolumeDucking] Skipped session: {ex.Message}");
                    }
                    finally
                    {
                        if (!kept && session is not null)
                        {
                            try { session.Dispose(); } catch { }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[VolumeDucking] Duck failed: {ex.Message}");
            }
        }

        Fade(fades, generation);
    }

    private void RestoreCore(int generation)
    {
        List<(AudioSessionControl Session, float From, float To)> fades;
        lock (_gate)
        {
            fades = new List<(AudioSessionControl, float, float)>(_ducked.Count);
            foreach (var (session, original) in _ducked.Values)
            {
                float current;
                try
                {
                    current = session.SimpleAudioVolume.Volume;
                }
                catch
                {
                    current = original;
                }

                fades.Add((session, current, original));
            }

            _ducked.Clear();
        }

        Fade(fades, generation);

        foreach (var (session, _, _) in fades)
        {
            try { session.Dispose(); } catch { }
        }
    }

    /// <summary>
    /// Steps each session from its start to its end volume in <see cref="FadeSteps"/> increments.
    /// If a newer request arrives (or the service is disposing), jumps straight to the final level.
    /// </summary>
    private void Fade(List<(AudioSessionControl Session, float From, float To)> fades, int generation)
    {
        if (fades.Count == 0)
        {
            return;
        }

        for (var step = 1; step <= FadeSteps; step++)
        {
            var isLast = step == FadeSteps || IsSuperseded(generation);
            var t = isLast ? 1f : step / (float)FadeSteps;

            foreach (var (session, from, to) in fades)
            {
                try
                {
                    session.SimpleAudioVolume.Volume = Math.Clamp(from + (to - from) * t, 0f, 1f);
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"[VolumeDucking] Fade step failed: {ex.Message}");
                }
            }

            if (isLast)
            {
                return;
            }

            Thread.Sleep(FadeStepDelayMs);
        }
    }

    public void Dispose()
    {
        Task pending;
        lock (_queueGate)
        {
            if (_disposed)
            {
                return;
            }

            // Queue a final restore, then block further requests. Bumping the generation makes
            // any in-flight fade snap immediately, so shutdown restores volumes without delay.
            var generation = Interlocked.Increment(ref _generation);
            _queue = _queue.ContinueWith(
                _ =>
                {
                    try { RestoreCore(generation); }
                    catch (Exception ex) { Debug.WriteLine($"[VolumeDucking] Final restore failed: {ex.Message}"); }
                },
                CancellationToken.None,
                TaskContinuationOptions.None,
                TaskScheduler.Default);
            pending = _queue;
            _disposed = true;
        }

        // Ensure original volumes are back before the process exits.
        try { pending.Wait(TimeSpan.FromSeconds(2)); } catch { }
    }
}
