using System.Diagnostics;
using System.Text.Json;

namespace GeminiLiveWidget.Services;

/// <summary>
/// Safe, allowlisted local Windows tools exposed to Gemini Live via function calling.
/// </summary>
public static class LocalToolsService
{
    public const string GetCurrentTimeTool = "get_current_time";
    public const string CopyToClipboardTool = "copy_to_clipboard";
    public const string OpenUrlTool = "open_url";
    public const string OpenAppTool = "open_app";
    public const string SetReminderTool = "set_reminder";
    public const string SendWebhookTool = "send_webhook";

    public static string ConfiguredWebhookUrl { get; set; } = string.Empty;
    private static readonly System.Net.Http.HttpClient WebhookHttp = new() { Timeout = TimeSpan.FromSeconds(10) };

    public static event Action<string>? ReminderFired;

    /// <summary>Raised when a reminder is scheduled: (delay until it fires, message).</summary>
    public static event Action<TimeSpan, string>? ReminderScheduled;

    private const int MaxClipboardChars = 100_000;
    private const int MaxUrlLength = 2048;

    /// <summary>Allowlisted app aliases mapped to the executable launched.</summary>
    private static readonly Dictionary<string, string> AllowedApps = new(StringComparer.OrdinalIgnoreCase)
    {
        ["notepad"] = "notepad.exe",
        ["calc"] = "calc.exe",
        ["mspaint"] = "mspaint.exe",
        ["explorer"] = "explorer.exe",
        ["cmd"] = "cmd.exe",
        ["wt"] = "wt.exe"
    };

    public static IReadOnlyCollection<string> AllowedAppNames => AllowedApps.Keys;

    /// <summary>
    /// Returns the <c>functionDeclarations</c> array for the Live API <c>setup.tools</c> entry.
    /// </summary>
    public static object[] GetToolDeclarations() =>
    [
        new
        {
            name = GetCurrentTimeTool,
            description = "Returns the user's current local date, time and time zone."
        },
        new
        {
            name = CopyToClipboardTool,
            description = "Copies the given text to the user's Windows clipboard.",
            parameters = new
            {
                type = "OBJECT",
                properties = new
                {
                    text = new { type = "STRING", description = "The text to copy." }
                },
                required = new[] { "text" }
            }
        },
        new
        {
            name = OpenUrlTool,
            description = "Opens an http or https URL in the user's default web browser.",
            parameters = new
            {
                type = "OBJECT",
                properties = new
                {
                    url = new { type = "STRING", description = "Absolute http:// or https:// URL." }
                },
                required = new[] { "url" }
            }
        },
        new
        {
            name = OpenAppTool,
            description = "Launches a safe built-in Windows utility. Allowed: notepad, calc, mspaint, explorer, cmd, wt.",
            parameters = new
            {
                type = "OBJECT",
                properties = new
                {
                    app = new
                    {
                        type = "STRING",
                        description = "One of: notepad, calc, mspaint, explorer, cmd, wt.",
                        @enum = new[] { "notepad", "calc", "mspaint", "explorer", "cmd", "wt" }
                    }
                },
                required = new[] { "app" }
            }
        },
        new
        {
            name = SetReminderTool,
            description = "Sets a local desktop reminder after a given number of minutes.",
            parameters = new
            {
                type = "OBJECT",
                properties = new
                {
                    minutes = new { type = "NUMBER", description = "Minutes from now (0.1 to 1440)." },
                    message = new { type = "STRING", description = "Reminder message." }
                },
                required = new[] { "minutes", "message" }
            }
        },
        new
        {
            name = SendWebhookTool,
            description = "Sends a summary or note to the user's configured Webhook URL.",
            parameters = new
            {
                type = "OBJECT",
                properties = new
                {
                    title = new { type = "STRING", description = "Short title." },
                    content = new { type = "STRING", description = "Note or summary content." }
                },
                required = new[] { "content" }
            }
        }
    ];

    /// <summary>
    /// Executes a tool call and returns a JSON-serializable result. Never throws.
    /// </summary>
    public static async Task<object> ExecuteToolAsync(string name, JsonElement args)
    {
        try
        {
            return name switch
            {
                GetCurrentTimeTool => GetCurrentTime(),
                CopyToClipboardTool => await CopyToClipboardAsync(GetStringArg(args, "text")).ConfigureAwait(false),
                OpenUrlTool => OpenUrl(GetStringArg(args, "url")),
                OpenAppTool => OpenApp(GetStringArg(args, "app")),
                SetReminderTool => ScheduleReminder(args),
                SendWebhookTool => await SendWebhookAsync(args).ConfigureAwait(false),
                _ => Error($"Unknown tool: {name}")
            };
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[LocalTools] {name} failed: {ex.Message}");
            return Error(ex.Message);
        }
    }

    /// <summary>True when <paramref name="url"/> is an absolute http(s) URL.</summary>
    public static bool IsAllowedUrl(string? url, out Uri? uri)
    {
        uri = null;
        if (string.IsNullOrWhiteSpace(url) || url.Length > MaxUrlLength)
        {
            return false;
        }

        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var parsed) ||
            (parsed.Scheme != Uri.UriSchemeHttp && parsed.Scheme != Uri.UriSchemeHttps) ||
            string.IsNullOrEmpty(parsed.Host))
        {
            return false;
        }

        uri = parsed;
        return true;
    }

    /// <summary>Resolves an allowlisted app alias (e.g. "notepad" or "notepad.exe") to its executable.</summary>
    public static bool TryResolveApp(string? app, out string executable)
    {
        executable = string.Empty;
        if (string.IsNullOrWhiteSpace(app))
        {
            return false;
        }

        var key = app.Trim();
        if (key.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            key = key[..^4];
        }

        if (!AllowedApps.TryGetValue(key, out var exe))
        {
            return false;
        }

        executable = exe;
        return true;
    }

    private static object GetCurrentTime()
    {
        var now = DateTimeOffset.Now;
        var tz = TimeZoneInfo.Local;
        return new
        {
            ok = true,
            iso = now.ToString("yyyy-MM-ddTHH:mm:sszzz", System.Globalization.CultureInfo.InvariantCulture),
            date = now.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
            time = now.ToString("HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture),
            dayOfWeek = now.DayOfWeek.ToString(),
            timeZone = tz.Id,
            timeZoneName = tz.IsDaylightSavingTime(now) ? tz.DaylightName : tz.StandardName,
            utcOffset = now.ToString("zzz", System.Globalization.CultureInfo.InvariantCulture)
        };
    }

    private static async Task<object> CopyToClipboardAsync(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return Error("Missing 'text' argument.");
        }

        if (text.Length > MaxClipboardChars)
        {
            text = text[..MaxClipboardChars];
        }

        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is not null && !dispatcher.HasShutdownStarted)
        {
            if (dispatcher.CheckAccess())
            {
                System.Windows.Clipboard.SetText(text);
            }
            else
            {
                await dispatcher.InvokeAsync(() => System.Windows.Clipboard.SetText(text));
            }
        }
        else
        {
            // No WPF application (e.g. tests): use a dedicated STA thread.
            Exception? failure = null;
            var thread = new Thread(() =>
            {
                try { System.Windows.Clipboard.SetText(text); }
                catch (Exception ex) { failure = ex; }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            await Task.Run(() => thread.Join()).ConfigureAwait(false);
            if (failure is not null)
            {
                return Error(failure.Message);
            }
        }

        return new { ok = true, copiedChars = text.Length };
    }

    private static object OpenUrl(string? url)
    {
        if (!IsAllowedUrl(url, out var uri) || uri is null)
        {
            return Error("Only absolute http:// or https:// URLs are allowed.");
        }

        Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true })?.Dispose();
        return new { ok = true, opened = uri.AbsoluteUri };
    }

    private static object OpenApp(string? app)
    {
        if (!TryResolveApp(app, out var exe))
        {
            return Error($"App not allowed. Allowed: {string.Join(", ", AllowedApps.Keys)}.");
        }

        Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true })?.Dispose();
        return new { ok = true, launched = exe };
    }

    private static object ScheduleReminder(JsonElement args)
    {
        double minutes = 1;
        if (args.ValueKind == JsonValueKind.Object &&
            args.TryGetProperty("minutes", out var mProp) &&
            mProp.TryGetDouble(out var parsed))
        {
            minutes = parsed;
        }

        if (minutes <= 0 || minutes > 1440)
        {
            return Error("Minutes must be between 0.1 and 1440.");
        }

        var message = GetStringArg(args, "message") ?? "Time is up!";
        var timer = new System.Timers.Timer(minutes * 60_000) { AutoReset = false };
        timer.Elapsed += (_, _) =>
        {
            timer.Dispose();
            ReminderFired?.Invoke(message);
        };
        timer.Start();
        ReminderScheduled?.Invoke(TimeSpan.FromMinutes(minutes), message);

        return new { ok = true, minutes, message };
    }

    private static async Task<object> SendWebhookAsync(JsonElement args)
    {
        if (!IsAllowedUrl(ConfiguredWebhookUrl, out var uri) || uri is null)
        {
            return Error("No valid http(s) Webhook URL configured in Settings.");
        }

        var content = GetStringArg(args, "content");
        if (string.IsNullOrWhiteSpace(content))
        {
            return Error("Missing 'content' argument.");
        }

        var title = GetStringArg(args, "title") ?? "Gemini Live Widget";
        var payload = JsonSerializer.Serialize(new { title, content, timestamp = DateTimeOffset.Now });
        using var body = new System.Net.Http.StringContent(payload, System.Text.Encoding.UTF8, "application/json");
        using var resp = await WebhookHttp.PostAsync(uri, body).ConfigureAwait(false);
        return resp.IsSuccessStatusCode
            ? new { ok = true, status = (int)resp.StatusCode }
            : Error($"Webhook returned HTTP {(int)resp.StatusCode}");
    }

    private static string? GetStringArg(JsonElement args, string property)
    {
        if (args.ValueKind == JsonValueKind.Object &&
            args.TryGetProperty(property, out var value) &&
            value.ValueKind == JsonValueKind.String)
        {
            return value.GetString();
        }

        return null;
    }

    private static object Error(string message) => new { ok = false, error = message };
}
