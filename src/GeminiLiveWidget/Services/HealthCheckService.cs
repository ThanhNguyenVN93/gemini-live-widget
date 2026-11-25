using System.Net.Http;

namespace GeminiLiveWidget.Services;

/// <summary>Outcome of a startup health check.</summary>
public sealed record HealthCheckResult(
    bool ApiKeyConfigured,
    bool ApiKeyValid,
    bool NetworkOk,
    bool MicReady,
    bool SpeakerReady,
    string Summary)
{
    public bool AllOk => ApiKeyConfigured && ApiKeyValid && NetworkOk && MicReady && SpeakerReady;
}

/// <summary>
/// Quick readiness probe: audio devices present, network reachable, API key accepted by Gemini.
/// Results are written to <see cref="DiagnosticsService"/> under the "Health" category.
/// The API key is never logged or included in any message.
/// </summary>
public static class HealthCheckService
{
    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(6);

    // Per-request timeout is enforced with a linked CTS; keep the client-level timeout as a backstop.
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };

    public static async Task<HealthCheckResult> RunAsync(string? apiKey, CancellationToken ct = default)
    {
        DiagnosticsService.Log("Health", "Running health check...");

        var micReady = SafeDeviceCount(AudioService.GetInputDevices) > 0;
        var speakerReady = SafeDeviceCount(AudioService.GetOutputDevices) > 0;
        DiagnosticsService.Log("Health", $"Microphone: {(micReady ? "OK" : "no input device found")}");
        DiagnosticsService.Log("Health", $"Speaker: {(speakerReady ? "OK" : "no output device found")}");

        var keyConfigured = !string.IsNullOrWhiteSpace(apiKey);
        var networkOk = false;
        var keyValid = false;

        if (!keyConfigured)
        {
            DiagnosticsService.Log("Health", "API key: not configured (network check skipped)");
        }
        else
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(ProbeTimeout);
            try
            {
                var uri = GeminiLiveProtocol.BuildModelsListUri(apiKey!.Trim());
                using var response = await Http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token)
                    .ConfigureAwait(false);
                networkOk = true;
                keyValid = response.IsSuccessStatusCode;
                DiagnosticsService.Log("Health", "Network: OK");
                DiagnosticsService.Log("Health", keyValid
                    ? "API key: valid"
                    : $"API key: rejected (HTTP {(int)response.StatusCode})");
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                DiagnosticsService.Log("Health", $"Network: timed out after {ProbeTimeout.TotalSeconds:0}s");
            }
            catch (HttpRequestException ex)
            {
                // Only the error category; the exception message/URI could contain the key.
                DiagnosticsService.Log("Health", $"Network: unreachable ({ex.HttpRequestError})");
            }
        }

        var summary = BuildSummary(keyConfigured, keyValid, networkOk, micReady, speakerReady);
        DiagnosticsService.Log("Health", summary);
        return new HealthCheckResult(keyConfigured, keyValid, networkOk, micReady, speakerReady, summary);
    }

    /// <summary>Concise human-readable summary; empty issue list yields the localized "all OK" string.</summary>
    public static string BuildSummary(bool keyConfigured, bool keyValid, bool networkOk, bool micReady, bool speakerReady)
    {
        var issues = new List<string>();
        if (!keyConfigured)
        {
            issues.Add("API key missing");
        }
        else if (!networkOk)
        {
            issues.Add("network unreachable");
        }
        else if (!keyValid)
        {
            issues.Add("API key invalid");
        }

        if (!micReady)
        {
            issues.Add("no microphone");
        }

        if (!speakerReady)
        {
            issues.Add("no speaker");
        }

        return issues.Count == 0
            ? LocalizationService.Get("HealthAllOk")
            : LocalizationService.Get("HealthIssueFound", string.Join(", ", issues));
    }

    private static int SafeDeviceCount(Func<IReadOnlyList<(int Index, string Name)>> getDevices)
    {
        try
        {
            return getDevices().Count;
        }
        catch (Exception ex)
        {
            DiagnosticsService.Log("Health", $"Audio device enumeration failed: {ex.Message}");
            return 0;
        }
    }
}
