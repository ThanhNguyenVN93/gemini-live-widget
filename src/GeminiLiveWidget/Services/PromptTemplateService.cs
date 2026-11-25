namespace GeminiLiveWidget.Services;

/// <summary>
/// Expands simple prompt variables: <c>{date}</c>, <c>{time}</c>, <c>{app}</c> and <c>{lang}</c>.
/// </summary>
public static class PromptTemplateService
{
    public static string Expand(string template, string? activeApp = null, string? language = null, DateTime? now = null)
    {
        if (string.IsNullOrEmpty(template))
        {
            return string.Empty;
        }

        var t = now ?? DateTime.Now;
        var langName = string.Equals(language, "en", StringComparison.OrdinalIgnoreCase) ? "English" : "Tiếng Việt";

        return template
            .Replace("{date}", t.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("{time}", t.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("{app}", activeApp ?? string.Empty, StringComparison.Ordinal)
            .Replace("{lang}", langName, StringComparison.Ordinal);
    }
}
