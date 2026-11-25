using System.Net.Http;
using System.Text;

namespace GeminiLiveWidget.Services;

/// <summary>
/// Minimal one-shot client for the Gemini <c>generateContent</c> REST endpoint
/// (used by Smart Rewrite, Quick Actions and Screenshot OCR).
/// </summary>
public static class GeminiRestClient
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(30) };

    /// <summary>
    /// Sends <paramref name="prompt"/> and returns the first text part of the response.
    /// Throws <see cref="InvalidOperationException"/> with a key-free message on failure.
    /// </summary>
    public static Task<string> GenerateTextAsync(string apiKey, string prompt, CancellationToken cancellationToken = default)
    {
        return PostGenerateContentAsync(apiKey, GeminiLiveProtocol.BuildGenerateContentBody(prompt), cancellationToken);
    }

    /// <summary>
    /// Sends a JPEG image plus <paramref name="prompt"/> (e.g. OCR / describe) and returns the first text part.
    /// Throws <see cref="InvalidOperationException"/> with a key-free message on failure.
    /// </summary>
    public static Task<string> GenerateTextWithImageAsync(string apiKey, byte[] jpegBytes, string prompt, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(jpegBytes);
        if (jpegBytes.Length == 0)
        {
            throw new InvalidOperationException("Empty image");
        }

        return PostGenerateContentAsync(apiKey, GeminiLiveProtocol.BuildGenerateContentBodyWithImage(jpegBytes, prompt, "image/jpeg"), ct);
    }

    private static async Task<string> PostGenerateContentAsync(string apiKey, string jsonBody, CancellationToken cancellationToken)
    {
        var uri = GeminiLiveProtocol.BuildGenerateContentUri(apiKey);
        using var content = new StringContent(jsonBody, Encoding.UTF8, "application/json");

        HttpResponseMessage response;
        try
        {
            response = await Http.PostAsync(uri, content, cancellationToken).ConfigureAwait(false);
        }
        catch (HttpRequestException ex)
        {
            // Never surface the request URI (it contains the API key).
            throw new InvalidOperationException(ex.HttpRequestError.ToString(), ex);
        }

        using (response)
        {
            var json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                throw new InvalidOperationException($"HTTP {(int)response.StatusCode}");
            }

            var text = GeminiLiveProtocol.ParseGenerateContentText(json)?.Trim();
            if (string.IsNullOrEmpty(text))
            {
                throw new InvalidOperationException("Empty response");
            }

            return text;
        }
    }
}
