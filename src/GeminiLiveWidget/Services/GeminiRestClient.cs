using System.Net.Http;
using System.Text;

namespace GeminiLiveWidget.Services;

/// <summary>
/// Minimal one-shot text client for the Gemini <c>generateContent</c> REST endpoint
/// (used by Smart Rewrite and Quick Actions).
/// </summary>
public static class GeminiRestClient
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(30) };

    /// <summary>
    /// Sends <paramref name="prompt"/> and returns the first text part of the response.
    /// Throws <see cref="InvalidOperationException"/> with a key-free message on failure.
    /// </summary>
    public static async Task<string> GenerateTextAsync(string apiKey, string prompt, CancellationToken cancellationToken = default)
    {
        var uri = GeminiLiveProtocol.BuildGenerateContentUri(apiKey);
        using var content = new StringContent(GeminiLiveProtocol.BuildGenerateContentBody(prompt), Encoding.UTF8, "application/json");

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
