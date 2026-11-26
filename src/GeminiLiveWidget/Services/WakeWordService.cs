using NAudio.Wave;

namespace GeminiLiveWidget.Services;

/// <summary>
/// Lightweight local wake-word / voice-onset detector that listens offline on the mic
/// without opening a Gemini WebSocket until sustained speech is detected.
/// </summary>
public sealed class WakeWordService : IDisposable
{
    private WaveInEvent? _waveIn;
    private int _consecutiveSpeechFrames;
    private volatile bool _triggered;

    public event Action? WakeTriggered;

    public bool IsListening => _waveIn is not null;

    public void Start(int inputDeviceIndex, float rmsThreshold = 0.06f)
    {
        Stop();
        _triggered = false;
        _consecutiveSpeechFrames = 0;

        try
        {
            var safeInputIdx = (inputDeviceIndex >= -1 && inputDeviceIndex < WaveInEvent.DeviceCount)
                ? inputDeviceIndex
                : -1;
            _waveIn = new WaveInEvent
            {
                DeviceNumber = safeInputIdx,
                WaveFormat = new WaveFormat(16000, 16, 1),
                BufferMilliseconds = 50
            };
            _waveIn.DataAvailable += (_, e) =>
            {
                if (_triggered || e.BytesRecorded < 2)
                {
                    return;
                }

                var rms = AudioService.ComputeRawRms(e.Buffer, e.BytesRecorded);
                if (rms >= rmsThreshold)
                {
                    _consecutiveSpeechFrames++;
                    if (_consecutiveSpeechFrames >= 4) // ~200ms sustained speech
                    {
                        _triggered = true;
                        WakeTriggered?.Invoke();
                    }
                }
                else
                {
                    _consecutiveSpeechFrames = 0;
                }
            };
            _waveIn.StartRecording();
        }
        catch
        {
            Stop();
        }
    }

    public void Stop()
    {
        if (_waveIn is not null)
        {
            try { _waveIn.StopRecording(); } catch { }
            _waveIn.Dispose();
            _waveIn = null;
        }
    }

    public void Dispose() => Stop();
}
