using System.Diagnostics;
using NAudio.Wave;

namespace GeminiLiveWidget.Services;

/// <summary>
/// Handles 16kHz PCM microphone capture and 24kHz PCM speaker playback with instant barge-in buffer clearing.
/// Optionally mixes system audio (WASAPI loopback) into the outgoing 16kHz stream and gates silence.
/// </summary>
public sealed class AudioService : IDisposable
{
    private const int TargetSampleRate = 16000;
    private const long SilenceGateHangoverMs = 1200;

    private static readonly WaveFormat MicFormat = new(TargetSampleRate, 16, 1);

    private WaveInEvent? _waveIn;
    private WaveOutEvent? _waveOut;
    private BufferedWaveProvider? _playBuffer;
    private volatile bool _isMuted;

    // System-audio (loopback) capture, converted to 16kHz 16-bit mono and mixed into mic chunks.
    private WasapiLoopbackCapture? _loopback;
    private BufferedWaveProvider? _loopbackBuffer;
    private WaveFormat? _loopbackSourceFormat;
    private double _loopbackPhase;
    private float _loopbackLastSample;
    private byte[] _loopbackReadScratch = [];

    // Silence gate state.
    private volatile bool _enableSilenceGate;
    private float _silenceGateThreshold = 0.02f;
    private long _lastVoiceTick = long.MinValue / 2;

    // Anti-echo guard while speaker is actively playing buffered AI audio (+ 500ms room-reverb tail).
    private const long EchoTailCooldownMs = 500;
    private const float BargeInRmsThreshold = 0.085f;
    private const int BargeInRequiredChunks = 4;
    private long _lastPlaybackActiveTick = long.MinValue / 2;
    private int _bargeInChunkCount;
    private byte[] _silenceScratch = [];

    // 2-way WAV recording state.
    private readonly object _recordLock = new();
    private WaveFileWriter? _wavWriter;
    private string? _recordingPath;

    public bool IsRecording => _wavWriter is not null;
    public string? CurrentRecordingPath => _recordingPath;

    private double _playbackSpeed = 1.0;

    public double PlaybackSpeed
    {
        get => Volatile.Read(ref _playbackSpeed);
        set => Volatile.Write(ref _playbackSpeed, Math.Clamp(value, 0.75, 2.0));
    }

    private int _speakerDownsampleCounter;

    private volatile bool _suppressPlayback;

    /// <summary>When true (Silent/Whisper mode), incoming AI audio is not sent to the speaker.
    /// Recording and level metering still receive the audio.</summary>
    public bool SuppressPlayback
    {
        get => _suppressPlayback;
        set => _suppressPlayback = value;
    }

    public bool IsMuted
    {
        get => _isMuted;
        set => _isMuted = value;
    }

    /// <summary>When enabled, mic chunks whose RMS stays below <see cref="SilenceGateThreshold"/>
    /// for longer than a 300ms hangover are not forwarded via <see cref="MicDataAvailable"/>.</summary>
    public bool EnableSilenceGate
    {
        get => _enableSilenceGate;
        set => _enableSilenceGate = value;
    }

    /// <summary>Raw (unscaled, 0..1) RMS threshold below which audio counts as silence.</summary>
    public float SilenceGateThreshold
    {
        get => Volatile.Read(ref _silenceGateThreshold);
        set => Volatile.Write(ref _silenceGateThreshold, Math.Clamp(value, 0f, 1f));
    }

    /// <summary>True while system-audio loopback capture is running.</summary>
    public bool IsCapturingSystemAudio => _loopback is not null;

    public event Action<byte[], int>? MicDataAvailable;
    public event Action<float>? MicLevelChanged;
    public event Action<float>? SpeakerLevelChanged;

    public void Start(int inputDeviceIndex, int outputDeviceIndex, bool captureSystemAudio = false)
    {
        Stop();

        StartPlayback(outputDeviceIndex);

        _lastVoiceTick = long.MinValue / 2;

        if (captureSystemAudio)
        {
            StartLoopback();
        }

        var safeInputIdx = (inputDeviceIndex >= -1 && inputDeviceIndex < WaveInEvent.DeviceCount)
            ? inputDeviceIndex
            : -1;
        _waveIn = new WaveInEvent
        {
            DeviceNumber = safeInputIdx,
            WaveFormat = MicFormat,
            BufferMilliseconds = 32
        };
        _waveIn.DataAvailable += OnMicData;
        try
        {
            _waveIn.StartRecording();
        }
        catch
        {
            // Mic busy/removed ngay lúc StartRecording() ném lỗi — _waveOut/_loopback đã khởi động
            // ở trên vẫn tiếp tục chạy nếu không dọn, dù caller coi cả phiên là thất bại (xem
            // FloatingWidgetWindow: catch → DisconnectAsync + SetState Error).
            Stop();
            throw;
        }
    }

    /// <summary>Starts only speaker playback (no microphone capture).</summary>
    public void StartPlaybackOnly(int outputDeviceIndex)
    {
        Stop();
        StartPlayback(outputDeviceIndex);
    }

    private void StartPlayback(int outputDeviceIndex)
    {
        var outFormat = new WaveFormat(24000, 16, 1);
        _playBuffer = new BufferedWaveProvider(outFormat)
        {
            BufferDuration = TimeSpan.FromSeconds(10),
            DiscardOnBufferOverflow = true
        };

        var safeOutputIdx = (outputDeviceIndex >= -1 && outputDeviceIndex < WaveOut.DeviceCount)
            ? outputDeviceIndex
            : -1;
        _waveOut = new WaveOutEvent
        {
            DeviceNumber = safeOutputIdx,
            DesiredLatency = 80
        };
        _waveOut.Init(_playBuffer);
        _waveOut.Play();
    }

    private void StartLoopback()
    {
        try
        {
            var capture = new WasapiLoopbackCapture();
            _loopback = capture; // Assigned early so StopLoopback() cleans up on any failure below.
            var format = capture.WaveFormat;
            if (!IsSupportedLoopbackFormat(format))
            {
                Debug.WriteLine($"[AudioService] Unsupported loopback format: {format}");
                StopLoopback();
                return;
            }

            _loopbackSourceFormat = format;
            _loopbackPhase = 0;
            _loopbackLastSample = 0f;
            _loopbackBuffer = new BufferedWaveProvider(MicFormat)
            {
                BufferDuration = TimeSpan.FromSeconds(1),
                DiscardOnBufferOverflow = true,
                ReadFully = false
            };

            capture.DataAvailable += OnLoopbackData;
            capture.StartRecording();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[AudioService] System audio loopback unavailable: {ex.Message}");
            StopLoopback();
        }
    }

    private static bool IsSupportedLoopbackFormat(WaveFormat format)
    {
        if (format.Channels <= 0 || format.SampleRate <= 0 || format.BlockAlign <= 0)
        {
            return false;
        }

        // 32-bit is treated as IEEE float (the WASAPI shared-mode mix format); 16-bit as PCM.
        return (format.BitsPerSample == 16 && format.Encoding is WaveFormatEncoding.Pcm or WaveFormatEncoding.Extensible) ||
               (format.BitsPerSample == 32 && format.Encoding is WaveFormatEncoding.IeeeFloat or WaveFormatEncoding.Extensible);
    }

    public void EnqueuePlaybackAudio(byte[] pcm24kBytes)
    {
        if (_playBuffer is null || pcm24kBytes.Length == 0)
        {
            return;
        }

        var toPlay = Math.Abs(PlaybackSpeed - 1.0) > 0.05
            ? ResamplePcm16(pcm24kBytes, PlaybackSpeed)
            : pcm24kBytes;

        if (!_suppressPlayback)
        {
            _playBuffer.AddSamples(toPlay, 0, toPlay.Length);
            _lastPlaybackActiveTick = Environment.TickCount64;
        }

        WriteSpeakerToRecording(toPlay);
        SpeakerLevelChanged?.Invoke(ComputeRmsLevel(toPlay, toPlay.Length));
    }

    public static byte[] ResamplePcm16(byte[] pcm16Bytes, double speed)
    {
        var clamped = Math.Clamp(speed, 0.75, 2.0);
        var inSamples = pcm16Bytes.Length / 2;
        if (inSamples < 2) return pcm16Bytes;

        var outSamples = Math.Max(1, (int)(inSamples / clamped));
        var output = new byte[outSamples * 2];
        for (var i = 0; i < outSamples; i++)
        {
            var srcPos = i * clamped;
            var i0 = Math.Min(inSamples - 1, (int)srcPos);
            var i1 = Math.Min(inSamples - 1, i0 + 1);
            var frac = srcPos - i0;

            var s0 = (short)(pcm16Bytes[i0 * 2] | (pcm16Bytes[i0 * 2 + 1] << 8));
            var s1 = (short)(pcm16Bytes[i1 * 2] | (pcm16Bytes[i1 * 2 + 1] << 8));
            var sample = (short)Math.Clamp(s0 + (s1 - s0) * frac, short.MinValue, short.MaxValue);
            output[i * 2] = (byte)(sample & 0xFF);
            output[i * 2 + 1] = (byte)((sample >> 8) & 0xFF);
        }
        return output;
    }

    /// <summary>
    /// Generates a 24kHz 16-bit mono little-endian PCM sine tone (with short fade in/out to avoid clicks)
    /// suitable for <see cref="EnqueuePlaybackAudio"/> speaker tests.
    /// </summary>
    public static byte[] GenerateTestTonePcm24k(double frequencyHz = 440, int durationMs = 350)
    {
        const int sampleRate = 24000;
        const double amplitude = 0.35 * short.MaxValue;
        if (durationMs <= 0 || frequencyHz <= 0)
        {
            return [];
        }

        var samples = (int)((long)sampleRate * durationMs / 1000);
        var fadeSamples = Math.Max(1, Math.Min(samples / 2, sampleRate / 100)); // up to 10ms fade
        var output = new byte[samples * 2];
        for (var i = 0; i < samples; i++)
        {
            var envelope = Math.Min(1.0, Math.Min(i, samples - 1 - i) / (double)fadeSamples);
            var value = (short)Math.Round(Math.Sin(2 * Math.PI * frequencyHz * i / sampleRate) * amplitude * envelope);
            output[i * 2] = (byte)(value & 0xFF);
            output[i * 2 + 1] = (byte)((value >> 8) & 0xFF);
        }

        return output;
    }

    /// <summary>Folder where session WAV recordings are written by default.</summary>
    public static string DefaultRecordingsDirectory => System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "GeminiLiveWidget",
        "recordings");

    public string StartRecording(string? outputDirectory = null)
    {
        StopRecording();
        var dir = outputDirectory ?? DefaultRecordingsDirectory;
        System.IO.Directory.CreateDirectory(dir);
        var path = System.IO.Path.Combine(dir, $"session_{DateTime.Now:yyyy-MM-dd_HHmmss}.wav");
        lock (_recordLock)
        {
            _speakerDownsampleCounter = 0;
            _wavWriter = new WaveFileWriter(path, MicFormat);
            _recordingPath = path;
        }
        return path;
    }

    public string? StopRecording()
    {
        lock (_recordLock)
        {
            var path = _recordingPath;
            _recordingPath = null;
            if (_wavWriter is not null)
            {
                try { _wavWriter.Dispose(); } catch { }
                _wavWriter = null;
                return path;
            }
            return null;
        }
    }

    private void WriteMicToRecording(byte[] pcm16k, int length)
    {
        if (_wavWriter is null || length <= 0) return;
        lock (_recordLock)
        {
            _wavWriter?.Write(pcm16k, 0, length);
        }
    }

    private void WriteSpeakerToRecording(byte[] pcm24k)
    {
        if (_wavWriter is null || pcm24k.Length < 4) return;
        // Downsample 24kHz -> 16kHz (ratio 3:2) carrying sample index across chunks to avoid boundary pops
        var sampleCount = pcm24k.Length / 2;
        var maxOutBytes = (sampleCount * 2 / 3 + 2) * 2;
        var outBytes = new byte[maxOutBytes];
        var outLen = 0;

        // _speakerDownsampleCounter được StartRecording() reset trong _recordLock (luồng UI), còn
        // vòng lặp này chạy trên luồng nhận WebSocket — đọc/ghi ngoài lock là data race thật. Đưa cả
        // việc đọc/ghi outBytes và counter vào cùng một lock với StopRecording/StartRecording.
        lock (_recordLock)
        {
            if (_wavWriter is null) return; // bị StopRecording trong lúc đang tính toán ở trên
            for (var i = 0; i < sampleCount; i++)
            {
                var step = _speakerDownsampleCounter;
                _speakerDownsampleCounter = (step + 1) % 3;
                if (step == 2) continue; // drop 1 of every 3 samples (24k -> 16k)
                var idx = i * 2;
                outBytes[outLen++] = pcm24k[idx];
                outBytes[outLen++] = pcm24k[idx + 1];
            }

            if (outLen > 0)
            {
                _wavWriter?.Write(outBytes, 0, outLen);
            }
        }
    }

    public void ClearPlaybackBuffer()
    {
        _playBuffer?.ClearBuffer();
        _lastPlaybackActiveTick = long.MinValue / 2;
        _bargeInChunkCount = 0;
        SpeakerLevelChanged?.Invoke(0f);
    }

    public bool HasBufferedPlaybackAudio => (_playBuffer?.BufferedBytes ?? 0) > 0;

    private void OnMicData(object? sender, WaveInEventArgs e)
    {
        if (_isMuted || e.BytesRecorded <= 0)
        {
            MicLevelChanged?.Invoke(0f);
            return;
        }

        var buffer = e.Buffer;
        var length = e.BytesRecorded;

        var now = Environment.TickCount64;
        if (!_suppressPlayback && (_playBuffer?.BufferedBytes ?? 0) > 0)
        {
            _lastPlaybackActiveTick = now;
        }

        // Anti-echo guard: while the speaker is playing Gemini's voice (plus 500ms room-reverb tail),
        // replace speaker bleed with clean silence unless the user is deliberately barging in loudly.
        if (!_suppressPlayback && (now - _lastPlaybackActiveTick < EchoTailCooldownMs))
        {
            var rawRms = ComputeRawRms(buffer, length);
            if (rawRms >= BargeInRmsThreshold)
            {
                _bargeInChunkCount++;
            }
            else
            {
                _bargeInChunkCount = 0;
            }

            if (_bargeInChunkCount < BargeInRequiredChunks)
            {
                MicLevelChanged?.Invoke(0f);
                if (_silenceScratch.Length < length)
                {
                    _silenceScratch = new byte[length];
                }
                else
                {
                    Array.Clear(_silenceScratch, 0, length);
                }

                MicDataAvailable?.Invoke(_silenceScratch, length);
                return;
            }
        }
        else
        {
            _bargeInChunkCount = 0;
        }

        var loopbackBuffer = _loopbackBuffer;
        if (loopbackBuffer is not null && loopbackBuffer.BufferedBytes > 0)
        {
            buffer = new byte[length];
            Buffer.BlockCopy(e.Buffer, 0, buffer, 0, length);
            MixLoopbackInto(loopbackBuffer, buffer, length);
        }

        var level = ComputeRmsLevel(buffer, length);
        MicLevelChanged?.Invoke(level);

        if (_enableSilenceGate && !PassesSilenceGate(buffer, length))
        {
            return;
        }

        WriteMicToRecording(buffer, length);
        MicDataAvailable?.Invoke(buffer, length);
    }

    private bool PassesSilenceGate(byte[] buffer, int length)
    {
        var now = Environment.TickCount64;
        if (ComputeRawRms(buffer, length) >= SilenceGateThreshold)
        {
            _lastVoiceTick = now;
            return true;
        }

        // Hangover: keep sending briefly after speech so word endings aren't clipped.
        return now - _lastVoiceTick <= SilenceGateHangoverMs;
    }

    private void MixLoopbackInto(BufferedWaveProvider loopbackBuffer, byte[] target, int length)
    {
        if (_loopbackReadScratch.Length < length)
        {
            _loopbackReadScratch = new byte[length];
        }

        var read = loopbackBuffer.Read(_loopbackReadScratch, 0, length);
        read -= read % 2;
        for (var i = 0; i < read; i += 2)
        {
            var mic = (short)(target[i] | (target[i + 1] << 8));
            var sys = (short)(_loopbackReadScratch[i] | (_loopbackReadScratch[i + 1] << 8));
            var mixed = (short)Math.Clamp(mic + sys, short.MinValue, short.MaxValue);
            target[i] = (byte)(mixed & 0xFF);
            target[i + 1] = (byte)((mixed >> 8) & 0xFF);
        }
    }

    private void OnLoopbackData(object? sender, WaveInEventArgs e)
    {
        try
        {
            var format = _loopbackSourceFormat;
            var target = _loopbackBuffer;
            if (format is null || target is null || e.BytesRecorded <= 0)
            {
                return;
            }

            var pcm = ConvertLoopbackChunk(e.Buffer, e.BytesRecorded, format);
            if (pcm.Length > 0)
            {
                target.AddSamples(pcm, 0, pcm.Length);
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[AudioService] Loopback conversion failed: {ex.Message}");
        }
    }

    /// <summary>
    /// Downmixes to mono and linearly resamples a loopback chunk to 16kHz 16-bit PCM,
    /// carrying resampler phase across chunk boundaries.
    /// </summary>
    private byte[] ConvertLoopbackChunk(byte[] source, int bytesRecorded, WaveFormat format)
    {
        var frames = bytesRecorded / format.BlockAlign;
        if (frames <= 0)
        {
            return [];
        }

        var isFloat = format.BitsPerSample == 32;
        var bytesPerSample = format.BitsPerSample / 8;
        var channels = format.Channels;

        var mono = new float[frames];
        for (var f = 0; f < frames; f++)
        {
            var frameOffset = f * format.BlockAlign;
            float sum = 0;
            for (var c = 0; c < channels; c++)
            {
                var offset = frameOffset + c * bytesPerSample;
                sum += isFloat
                    ? BitConverter.ToSingle(source, offset)
                    : BitConverter.ToInt16(source, offset) / 32768f;
            }
            mono[f] = sum / channels;
        }

        var step = (double)format.SampleRate / TargetSampleRate;
        var maxOutBytes = (int)(frames / step + 2) * 2;
        var output = new byte[maxOutBytes];
        var outLen = 0;
        var pos = _loopbackPhase;
        while (pos < frames - 1)
        {
            var i0 = (int)Math.Floor(pos);
            var frac = (float)(pos - i0);
            var s0 = i0 < 0 ? _loopbackLastSample : mono[i0];
            var s1 = mono[i0 + 1];
            var v = Math.Clamp(s0 + (s1 - s0) * frac, -1f, 1f);
            var sample = (short)(v * short.MaxValue);
            output[outLen++] = (byte)(sample & 0xFF);
            output[outLen++] = (byte)((sample >> 8) & 0xFF);
            pos += step;
        }

        _loopbackPhase = pos - frames;
        _loopbackLastSample = mono[frames - 1];
        return outLen == output.Length ? output : output.AsSpan(0, outLen).ToArray();
    }

    public static float ComputeRmsLevel(byte[] pcm16Bytes, int length)
    {
        return (float)Math.Clamp(ComputeRawRms(pcm16Bytes, length) * 3.5, 0.0, 1.0);
    }

    /// <summary>Unscaled RMS (0..1) of 16-bit little-endian PCM.</summary>
    public static float ComputeRawRms(byte[] pcm16Bytes, int length)
    {
        if (length < 2)
        {
            return 0f;
        }

        double sumSquares = 0;
        var sampleCount = length / 2;
        for (var i = 0; i < sampleCount * 2; i += 2)
        {
            short sample = (short)(pcm16Bytes[i] | (pcm16Bytes[i + 1] << 8));
            var normalized = sample / 32768.0;
            sumSquares += normalized * normalized;
        }

        return (float)Math.Sqrt(sumSquares / sampleCount);
    }

    public static IReadOnlyList<(int Index, string Name)> GetInputDevices()
    {
        var list = new List<(int, string)>();
        for (var i = 0; i < WaveInEvent.DeviceCount; i++)
        {
            var caps = WaveInEvent.GetCapabilities(i);
            list.Add((i, caps.ProductName));
        }
        return list;
    }

    public static IReadOnlyList<(int Index, string Name)> GetOutputDevices()
    {
        var list = new List<(int, string)>();
        for (var i = 0; i < WaveOut.DeviceCount; i++)
        {
            var caps = WaveOut.GetCapabilities(i);
            list.Add((i, caps.ProductName));
        }
        return list;
    }

    private void StopLoopback()
    {
        var capture = _loopback;
        _loopback = null;
        if (capture is not null)
        {
            capture.DataAvailable -= OnLoopbackData;
            try { capture.StopRecording(); } catch { }
            try { capture.Dispose(); } catch { }
        }

        _loopbackBuffer = null;
        _loopbackSourceFormat = null;
    }

    public void Stop()
    {
        if (_waveIn is not null)
        {
            _waveIn.DataAvailable -= OnMicData;
            try { _waveIn.StopRecording(); } catch { }
            _waveIn.Dispose();
            _waveIn = null;
        }

        StopRecording();
        StopLoopback();

        if (_waveOut is not null)
        {
            try { _waveOut.Stop(); } catch { }
            _waveOut.Dispose();
            _waveOut = null;
        }

        _playBuffer = null;
    }

    public void Dispose() => Stop();
}
