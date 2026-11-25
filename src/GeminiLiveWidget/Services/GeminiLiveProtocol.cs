using System.Text.Json;
using System.Text.Json.Nodes;

namespace GeminiLiveWidget.Services;

/// <summary>
/// Pure protocol helpers for serializing and parsing Gemini Multimodal Live API WebSocket messages.
/// </summary>
public static class GeminiLiveProtocol
{
    public const string DefaultEndpoint =
        "wss://generativelanguage.googleapis.com/ws/google.ai.generativelanguage.v1beta.GenerativeService.BidiGenerateContent";

    public static Uri BuildWebSocketUri(string apiKey, string? baseEndpoint = null)
    {
        var endpoint = string.IsNullOrWhiteSpace(baseEndpoint) ? DefaultEndpoint : baseEndpoint;
        var separator = endpoint.Contains('?') ? "&" : "?";
        return new Uri($"{endpoint}{separator}key={Uri.EscapeDataString(apiKey)}");
    }

    public static Uri BuildModelsListUri(string apiKey)
    {
        return new Uri($"https://generativelanguage.googleapis.com/v1beta/models?key={Uri.EscapeDataString(apiKey)}");
    }

    public static Uri BuildGenerateContentUri(string apiKey, string model = "gemini-2.5-flash")
    {
        var normalized = model.StartsWith("models/", StringComparison.OrdinalIgnoreCase) ? model : $"models/{model}";
        return new Uri($"https://generativelanguage.googleapis.com/v1beta/{normalized}:generateContent?key={Uri.EscapeDataString(apiKey)}");
    }

    /// <summary>Builds a single-turn, text-only generateContent request body.</summary>
    public static string BuildGenerateContentBody(string prompt)
    {
        var body = new JsonObject
        {
            ["contents"] = new JsonArray(
                new JsonObject
                {
                    ["parts"] = new JsonArray(new JsonObject { ["text"] = prompt })
                })
        };
        return body.ToJsonString();
    }

    /// <summary>Builds a single-turn generateContent request body with an inline image part followed by a text part.</summary>
    public static string BuildGenerateContentBodyWithImage(byte[] imageBytes, string prompt, string mimeType = "image/jpeg")
    {
        var body = new JsonObject
        {
            ["contents"] = new JsonArray(
                new JsonObject
                {
                    ["parts"] = new JsonArray(
                        new JsonObject
                        {
                            ["inlineData"] = new JsonObject
                            {
                                ["mimeType"] = mimeType,
                                ["data"] = Convert.ToBase64String(imageBytes)
                            }
                        },
                        new JsonObject { ["text"] = prompt })
                })
        };
        return body.ToJsonString();
    }

    public static string? ParseGenerateContentText(string json)
    {
        try
        {
            return JsonNode.Parse(json)?["candidates"]?[0]?["content"]?["parts"]?[0]?["text"]?.GetValue<string>();
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Extracts model names that support the Live API (bidiGenerateContent) from a models.list response.
    /// </summary>
    public static IReadOnlyList<string> ParseLiveModels(string json)
    {
        var result = new List<string>();
        try
        {
            if (JsonNode.Parse(json)?["models"] is not JsonArray models)
            {
                return result;
            }

            foreach (var model in models)
            {
                if (model is null ||
                    model["name"] is not JsonValue nameNode ||
                    !nameNode.TryGetValue<string>(out var name) ||
                    string.IsNullOrWhiteSpace(name))
                {
                    continue;
                }

                if (model["supportedGenerationMethods"] is not JsonArray methods)
                {
                    continue;
                }

                var supportsLive = methods.Any(m =>
                    m is JsonValue v &&
                    v.TryGetValue<string>(out var method) &&
                    string.Equals(method, "bidiGenerateContent", StringComparison.OrdinalIgnoreCase));

                if (supportsLive && !result.Contains(name, StringComparer.Ordinal))
                {
                    result.Add(name);
                }
            }
        }
        catch (JsonException)
        {
            // Malformed response: return what we have (likely empty).
        }

        return result;
    }

    private static readonly JsonSerializerOptions SetupJsonOptions = new()
    {
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
    };

    public static string BuildSetupMessage(
        string model,
        string voiceName,
        string systemInstruction,
        bool enableGoogleSearch = false,
        string? resumptionHandle = null,
        bool enableLocalTools = false)
    {
        var normalizedModel = model.StartsWith("models/", StringComparison.OrdinalIgnoreCase)
            ? model
            : $"models/{model}";

        var tools = new List<object>();
        if (enableGoogleSearch)
        {
            tools.Add(new { googleSearch = new { } });
        }

        if (enableLocalTools)
        {
            tools.Add(new { functionDeclarations = LocalToolsService.GetToolDeclarations() });
        }

        var payload = new
        {
            setup = new
            {
                model = normalizedModel,
                generationConfig = new
                {
                    responseModalities = new[] { "AUDIO" },
                    speechConfig = new
                    {
                        voiceConfig = new
                        {
                            prebuiltVoiceConfig = new
                            {
                                voiceName = string.IsNullOrWhiteSpace(voiceName) ? "Aoede" : voiceName
                            }
                        }
                    }
                },
                systemInstruction = string.IsNullOrWhiteSpace(systemInstruction)
                    ? null
                    : new
                    {
                        parts = new[]
                        {
                            new { text = systemInstruction }
                        }
                    },
                inputAudioTranscription = new { },
                outputAudioTranscription = new { },
                contextWindowCompression = new { slidingWindow = new { } },
                sessionResumption = resumptionHandle is null ? (object)new { } : new { handle = resumptionHandle },
                tools = tools.Count > 0 ? tools : null
            }
        };

        return JsonSerializer.Serialize(payload, SetupJsonOptions);
    }

    public static string BuildRealtimeAudioMessage(byte[] pcm16kBytes, int length)
    {
        var base64 = Convert.ToBase64String(pcm16kBytes, 0, length);
        var payload = new
        {
            realtimeInput = new
            {
                mediaChunks = new[]
                {
                    new
                    {
                        mimeType = "audio/pcm;rate=16000",
                        data = base64
                    }
                }
            }
        };
        return JsonSerializer.Serialize(payload);
    }

    public static string BuildRealtimeImageMessage(byte[] jpegBytes)
    {
        var base64 = Convert.ToBase64String(jpegBytes);
        var payload = new
        {
            realtimeInput = new
            {
                mediaChunks = new[]
                {
                    new
                    {
                        mimeType = "image/jpeg",
                        data = base64
                    }
                }
            }
        };
        return JsonSerializer.Serialize(payload);
    }

    public static string BuildClientTextMessage(string text)
    {
        var payload = new
        {
            clientContent = new
            {
                turns = new[]
                {
                    new
                    {
                        role = "user",
                        parts = new[]
                        {
                            new { text }
                        }
                    }
                },
                turnComplete = true
            }
        };
        return JsonSerializer.Serialize(payload);
    }

    public static string BuildToolResponseMessage(string id, string name, object responseObj)
    {
        var payload = new
        {
            toolResponse = new
            {
                functionResponses = new[]
                {
                    new
                    {
                        id,
                        name,
                        response = new { output = responseObj }
                    }
                }
            }
        };
        return JsonSerializer.Serialize(payload);
    }

    public sealed record ToolCallRequest(string Id, string Name, JsonElement Args);

    public sealed record ServerMessage(
        bool IsSetupComplete,
        bool IsInterrupted,
        bool IsTurnComplete,
        IReadOnlyList<byte[]> AudioChunks,
        string? ErrorMessage,
        string? InputTranscript = null,
        string? OutputTranscript = null,
        string? ResumptionHandle = null,
        int PromptTokens = 0,
        int ResponseTokens = 0,
        int TotalTokens = 0,
        bool IsGoAway = false,
        IReadOnlyList<ToolCallRequest>? ToolCalls = null);

    private static readonly JsonElement EmptyArgs = JsonSerializer.SerializeToElement(new JsonObject());

    private static List<ToolCallRequest>? ParseToolCalls(JsonNode root)
    {
        if (root["toolCall"]?["functionCalls"] is not JsonArray calls)
        {
            return null;
        }

        var result = new List<ToolCallRequest>();
        foreach (var call in calls)
        {
            if (call is null ||
                call["name"] is not JsonValue nameNode ||
                !nameNode.TryGetValue<string>(out var name) ||
                string.IsNullOrEmpty(name))
            {
                continue;
            }

            var id = call["id"] is JsonValue idNode && idNode.TryGetValue<string>(out var idValue)
                ? idValue
                : string.Empty;

            var args = call["args"] is JsonNode argsNode
                ? JsonSerializer.SerializeToElement(argsNode)
                : EmptyArgs;

            result.Add(new ToolCallRequest(id, name, args));
        }

        return result.Count > 0 ? result : null;
    }

    private static int ReadInt(JsonNode? node)
    {
        if (node is JsonValue value)
        {
            if (value.TryGetValue<int>(out var i))
            {
                return i;
            }

            if (value.TryGetValue<long>(out var l))
            {
                return (int)Math.Clamp(l, 0, int.MaxValue);
            }
        }

        return 0;
    }

    public static ServerMessage ParseServerMessage(string json)
    {
        var audioChunks = new List<byte[]>();
        try
        {
            var root = JsonNode.Parse(json);
            if (root is null)
            {
                return new ServerMessage(false, false, false, audioChunks, null);
            }

            if (root["error"] is JsonObject errObj)
            {
                var msg = errObj["message"]?.GetValue<string>() ?? errObj.ToJsonString();
                return new ServerMessage(false, false, false, audioChunks, msg);
            }

            var isSetupComplete = root["setupComplete"] is not null;
            var isGoAway = root["goAway"] is not null;

            string? resumptionHandle = null;
            if (root["sessionResumptionUpdate"]?["newHandle"] is JsonValue handleNode &&
                handleNode.TryGetValue<string>(out var handle) &&
                !string.IsNullOrEmpty(handle))
            {
                resumptionHandle = handle;
            }

            var usage = root["usageMetadata"];
            var promptTokens = ReadInt(usage?["promptTokenCount"]);
            var responseTokens = ReadInt(usage?["responseTokenCount"]);
            var totalTokens = ReadInt(usage?["totalTokenCount"]);

            var toolCalls = ParseToolCalls(root);

            var serverContent = root["serverContent"];
            if (serverContent is null)
            {
                return new ServerMessage(
                    isSetupComplete, false, false, audioChunks, null,
                    ResumptionHandle: resumptionHandle,
                    PromptTokens: promptTokens,
                    ResponseTokens: responseTokens,
                    TotalTokens: totalTokens,
                    IsGoAway: isGoAway,
                    ToolCalls: toolCalls);
            }

            var isInterrupted = serverContent["interrupted"]?.GetValue<bool>() ?? false;
            var isTurnComplete = serverContent["turnComplete"]?.GetValue<bool>() ?? false;

            if (serverContent["modelTurn"]?["parts"] is JsonArray parts)
            {
                foreach (var part in parts)
                {
                    var inlineData = part?["inlineData"];
                    var mimeType = inlineData?["mimeType"]?.GetValue<string>();
                    var data = inlineData?["data"]?.GetValue<string>();
                    if (!string.IsNullOrEmpty(data) &&
                        (mimeType is null || mimeType.StartsWith("audio/pcm", StringComparison.OrdinalIgnoreCase)))
                    {
                        audioChunks.Add(Convert.FromBase64String(data));
                    }
                }
            }

            var inputTranscript = serverContent["inputTranscription"]?["text"]?.GetValue<string>();
            var outputTranscript = serverContent["outputTranscription"]?["text"]?.GetValue<string>();

            return new ServerMessage(
                isSetupComplete,
                isInterrupted,
                isTurnComplete,
                audioChunks,
                null,
                inputTranscript,
                outputTranscript,
                resumptionHandle,
                promptTokens,
                responseTokens,
                totalTokens,
                isGoAway,
                toolCalls);
        }
        catch (Exception ex)
        {
            return new ServerMessage(false, false, false, audioChunks, ex.Message);
        }
    }
}
