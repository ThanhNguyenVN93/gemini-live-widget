using System.IO;
using System.Net.WebSockets;
using System.Text;

namespace GeminiLiveWidget.Services;

/// <summary>
/// Manages the 2-way WebSocket connection to Gemini Multimodal Live API.
/// </summary>
public sealed class GeminiLiveClient : IDisposable
{
    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private ClientWebSocket? _ws;
    private CancellationTokenSource? _cts;
    private Task? _receiveTask;

    public bool IsConnected => _ws?.State == WebSocketState.Open;

    /// <summary>
    /// Most recent session resumption handle received from the server (null until one arrives).
    /// Pass it to <see cref="ConnectAsync"/> to resume the session after a disconnect / goAway.
    /// </summary>
    public string? LatestResumptionHandle { get; private set; }

    public event Action? SetupCompleted;
    public event Action<string>? ResumptionHandleUpdated;
    public event Action? GoAwayReceived;
    public event Action<int, int, int>? UsageMetadataReceived;
    public event Action<byte[]>? AudioReceived;
    public event Action? Interrupted;
    public event Action? TurnCompleted;
    public event Action<string>? InputTranscriptReceived;
    public event Action<string>? OutputTranscriptReceived;
    public event Action<string>? ErrorOccurred;
    public event Action? Disconnected;
    public event Action<IReadOnlyList<GeminiLiveProtocol.ToolCallRequest>>? ToolCallsReceived;

    public async Task ConnectAsync(
        string apiKey,
        string model,
        string voiceName,
        string systemInstruction,
        CancellationToken cancellationToken = default,
        bool enableGoogleSearch = false,
        string? resumptionHandle = null,
        bool enableLocalTools = false)
    {
        await DisconnectAsync().ConfigureAwait(false);

        // A fresh session (no handle) must not keep a stale handle from a previous session.
        LatestResumptionHandle = resumptionHandle;

        _cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _ws = new ClientWebSocket();

        var uri = GeminiLiveProtocol.BuildWebSocketUri(apiKey);
        await _ws.ConnectAsync(uri, _cts.Token).ConfigureAwait(false);

        var setupJson = GeminiLiveProtocol.BuildSetupMessage(
            model, voiceName, systemInstruction, enableGoogleSearch, resumptionHandle, enableLocalTools);
        await SendTextAsync(setupJson, _cts.Token).ConfigureAwait(false);

        _receiveTask = Task.Run(() => ReceiveLoopAsync(_ws, _cts.Token), _cts.Token);
    }

    public Task SendAudioChunkAsync(byte[] pcm16kBuffer, int length)
    {
        if (!IsConnected || length <= 0 || !TryGetToken(out var token))
        {
            return Task.CompletedTask;
        }

        var json = GeminiLiveProtocol.BuildRealtimeAudioMessage(pcm16kBuffer, length);
        return SendTextAsync(json, token);
    }

    public Task SendImageAsync(byte[] jpegBytes)
    {
        if (!IsConnected || jpegBytes.Length == 0 || !TryGetToken(out var token))
        {
            return Task.CompletedTask;
        }

        var json = GeminiLiveProtocol.BuildRealtimeImageMessage(jpegBytes);
        return SendTextAsync(json, token);
    }

    public Task SendTextPromptAsync(string text)
    {
        if (!IsConnected || string.IsNullOrWhiteSpace(text) || !TryGetToken(out var token))
        {
            return Task.CompletedTask;
        }

        var json = GeminiLiveProtocol.BuildClientTextMessage(text);
        return SendTextAsync(json, token);
    }

    public Task SendToolResponseAsync(string id, string name, object responseObj)
    {
        if (!IsConnected || string.IsNullOrEmpty(name) || !TryGetToken(out var token))
        {
            return Task.CompletedTask;
        }

        var json = GeminiLiveProtocol.BuildToolResponseMessage(id, name, responseObj);
        return SendTextAsync(json, token);
    }

    // _cts có thể bị Dispose() bởi DisconnectAsync() trên luồng khác ngay giữa lúc đọc _cts (non-null)
    // và gọi .Token — CancellationTokenSource.Token ném ObjectDisposedException sau khi đã Dispose.
    // Các Send*Async này được gọi từ callback audio (luồng WaveInEvent riêng) nên race là có thật.
    // Khi _cts null/đã dispose nghĩa là phiên đang/đã ngắt — SKIP gửi hẳn (CancellationToken.None sẽ
    // không hủy được request treo nếu _ws chưa kịp null, dễ gửi lên socket đã đóng).
    private bool TryGetToken(out CancellationToken token)
    {
        try
        {
            if (_cts is null) { token = default; return false; }
            token = _cts.Token;
            return true;
        }
        catch (ObjectDisposedException)
        {
            token = default;
            return false;
        }
    }

    private async Task SendTextAsync(string json, CancellationToken token)
    {
        var ws = _ws;
        if (ws is null || ws.State != WebSocketState.Open)
        {
            return;
        }

        var bytes = Encoding.UTF8.GetBytes(json);
        await _sendLock.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (ws.State == WebSocketState.Open)
            {
                await ws.SendAsync(bytes, WebSocketMessageType.Text, true, token).ConfigureAwait(false);
            }
        }
        finally
        {
            _sendLock.Release();
        }
    }

    private async Task ReceiveLoopAsync(ClientWebSocket ws, CancellationToken token)
    {
        var buffer = new byte[64 * 1024];
        using var ms = new MemoryStream();

        try
        {
            while (!token.IsCancellationRequested && ws.State == WebSocketState.Open)
            {
                ms.SetLength(0);
                WebSocketReceiveResult result;
                do
                {
                    result = await ws.ReceiveAsync(buffer, token).ConfigureAwait(false);
                    if (result.MessageType == WebSocketMessageType.Close)
                    {
                        var reason = result.CloseStatusDescription;
                        if (!string.IsNullOrWhiteSpace(reason))
                        {
                            ErrorOccurred?.Invoke(reason);
                        }
                        Disconnected?.Invoke();
                        return;
                    }

                    ms.Write(buffer, 0, result.Count);
                }
                while (!result.EndOfMessage);

                var json = Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length);
                var msg = GeminiLiveProtocol.ParseServerMessage(json);

                if (!string.IsNullOrEmpty(msg.ErrorMessage))
                {
                    ErrorOccurred?.Invoke(msg.ErrorMessage);
                    continue;
                }

                if (msg.IsSetupComplete)
                {
                    SetupCompleted?.Invoke();
                }

                if (msg.IsInterrupted)
                {
                    Interrupted?.Invoke();
                }

                if (!string.IsNullOrEmpty(msg.InputTranscript))
                {
                    InputTranscriptReceived?.Invoke(msg.InputTranscript);
                }

                foreach (var chunk in msg.AudioChunks)
                {
                    AudioReceived?.Invoke(chunk);
                }

                if (!string.IsNullOrEmpty(msg.OutputTranscript))
                {
                    OutputTranscriptReceived?.Invoke(msg.OutputTranscript);
                }

                if (msg.ToolCalls is { Count: > 0 } toolCalls)
                {
                    ToolCallsReceived?.Invoke(toolCalls);
                }

                if (msg.IsTurnComplete)
                {
                    TurnCompleted?.Invoke();
                }

                if (!string.IsNullOrEmpty(msg.ResumptionHandle))
                {
                    LatestResumptionHandle = msg.ResumptionHandle;
                    ResumptionHandleUpdated?.Invoke(msg.ResumptionHandle);
                }

                if (msg.PromptTokens > 0 || msg.ResponseTokens > 0 || msg.TotalTokens > 0)
                {
                    UsageMetadataReceived?.Invoke(msg.PromptTokens, msg.ResponseTokens, msg.TotalTokens);
                }

                if (msg.IsGoAway)
                {
                    GoAwayReceived?.Invoke();
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown
        }
        catch (Exception ex)
        {
            ErrorOccurred?.Invoke(ex.Message);
        }
        finally
        {
            Disconnected?.Invoke();
        }
    }

    public async Task DisconnectAsync()
    {
        var cts = _cts;
        var ws = _ws;
        var receiveTask = _receiveTask;
        _cts = null;
        _ws = null;
        _receiveTask = null;

        if (cts is not null)
        {
            try { cts.Cancel(); } catch { }
            cts.Dispose();
        }

        if (ws is not null)
        {
            try
            {
                if (ws.State == WebSocketState.Open)
                {
                    using var closeCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));
                    await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "Done", closeCts.Token)
                        .ConfigureAwait(false);
                }
            }
            catch
            {
                // Ignore close errors
            }
            finally
            {
                ws.Dispose();
            }
        }

        if (receiveTask is not null)
        {
            try { await receiveTask.ConfigureAwait(false); } catch { }
        }
    }

    public void Dispose()
    {
        try { _cts?.Cancel(); } catch { }
        try { _ws?.Dispose(); } catch { }
        try { _cts?.Dispose(); } catch { }
    }
}
