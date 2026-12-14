using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using MailRouter.Core.Ai;
using MailRouter.Core.Model;
using MailRouter.Core.Routing;

namespace MailRouter.Infrastructure.Ai;

/// <summary>
/// Befragt ein Sprachmodell über eine OpenAI-kompatible Chat-Completions-Schnittstelle.
/// </summary>
public sealed class OpenAiCompatibleAnswerProvider(HttpClient httpClient, OpenAiCompatibleOptions options) : IAiAnswerProvider
{
    public async Task<AiAnswer> AskAsync(IncomingMail mail, AiQuestion question, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(mail);
        ArgumentNullException.ThrowIfNull(question);
        if (options.ConfigurationError is { } configurationError)
        {
            throw new AiUnavailableException(configurationError);
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, options.Endpoint)
        {
            // Mit fester Länge statt "chunked" senden; nicht jeder Server/Proxy kommt mit chunked Requests zurecht.
            Content = new StringContent(BuildRequestBody(mail, question).ToJsonString(), System.Text.Encoding.UTF8, "application/json"),
        };
        if (!string.IsNullOrEmpty(options.ApiKey))
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", options.ApiKey);
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(options.Timeout);

        string content;
        try
        {
            using var response = await httpClient.SendAsync(request, timeout.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                var detail = await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
                detail = detail.Length > 300 ? detail[..300] + " …" : detail;
                throw new AiUnavailableException(
                    $"KI-Schnittstelle antwortet mit HTTP {(int)response.StatusCode}{(string.IsNullOrWhiteSpace(detail) ? "." : ": " + detail.Trim())}");
            }

            var json = await response.Content.ReadFromJsonAsync<JsonNode>(timeout.Token).ConfigureAwait(false);
            content = json?["choices"]?[0]?["message"]?["content"]?.GetValue<string>()
                ?? throw new AiUnavailableException("KI-Antwort enthält keinen Text.");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new AiUnavailableException("Zeitüberschreitung bei der KI-Schnittstelle.");
        }
        catch (HttpRequestException ex)
        {
            throw new AiUnavailableException($"KI-Schnittstelle nicht erreichbar: {ex.GetBaseException().Message}", ex);
        }
        catch (JsonException ex)
        {
            throw new AiUnavailableException("KI-Schnittstelle liefert kein gültiges JSON.", ex);
        }

        return ParseAnswer(content, question);
    }

    private JsonObject BuildRequestBody(IncomingMail mail, AiQuestion question)
    {
        var body = new JsonObject
        {
            ["model"] = options.Model,
            ["temperature"] = 0,
            ["stream"] = false,
            ["messages"] = new JsonArray
            {
                new JsonObject { ["role"] = "system", ["content"] = AiPromptBuilder.SystemPrompt },
                new JsonObject
                {
                    ["role"] = "user",
                    ["content"] = AiPromptBuilder.BuildUserPrompt(mail, question, options.MaxBodyCharacters),
                },
            },
        };

        if (options.UseJsonSchema)
        {
            body["response_format"] = new JsonObject
            {
                ["type"] = "json_schema",
                ["json_schema"] = new JsonObject
                {
                    ["name"] = "antwort",
                    ["strict"] = true,
                    ["schema"] = new JsonObject
                    {
                        ["type"] = "object",
                        ["additionalProperties"] = false,
                        ["required"] = new JsonArray("antwort", "konfidenz", "begruendung"),
                        ["properties"] = new JsonObject
                        {
                            ["antwort"] = new JsonObject
                            {
                                ["type"] = new JsonArray("string", "null"),
                                ["enum"] = new JsonArray([.. question.AllowedAnswers.Select(a => (JsonNode?)JsonValue.Create(a)), null]),
                            },
                            ["konfidenz"] = new JsonObject { ["type"] = "integer", ["minimum"] = 0, ["maximum"] = 100 },
                            ["begruendung"] = new JsonObject { ["type"] = "string" },
                        },
                    },
                },
            };
        }

        return body;
    }

    /// <summary>
    /// Liest die Antwort des Modells. Unbrauchbare oder nicht erlaubte Antworten gelten als "keine Antwort",
    /// damit die nächste Regel bzw. die Auffangregel greift.
    /// </summary>
    public static AiAnswer ParseAnswer(string content, AiQuestion question)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(question);

        var json = ExtractJsonObject(content);
        if (json is null)
        {
            return AiAnswer.Unknown("KI-Antwort war kein JSON.");
        }

        JsonNode? node;
        try
        {
            node = JsonNode.Parse(json);
        }
        catch (JsonException)
        {
            return AiAnswer.Unknown("KI-Antwort war kein gültiges JSON.");
        }

        var reasoning = node?["begruendung"] is JsonValue r && r.TryGetValue<string>(out var rs) ? rs : null;
        var value = node?["antwort"] is JsonValue a && a.TryGetValue<string>(out var s) ? s.Trim() : null;
        if (string.IsNullOrEmpty(value) || value.Equals("null", StringComparison.OrdinalIgnoreCase))
        {
            return AiAnswer.Unknown(reasoning);
        }

        var option = question.AllowedAnswers.FirstOrDefault(o => AnswerNormalizer.Normalize(o) == AnswerNormalizer.Normalize(value));
        if (option is null)
        {
            return AiAnswer.Unknown($"KI-Antwort '{value}' ist keine erlaubte Antwort.");
        }

        return new AiAnswer(option, ReadConfidence(node?["konfidenz"]), reasoning);
    }

    /// <summary>Konfidenz 0–100; fehlt sie oder ist sie ungültig, gilt 0 (Regel greift dann nicht).</summary>
    private static int ReadConfidence(JsonNode? node)
    {
        if (node is not JsonValue value)
        {
            return 0;
        }

        double confidence;
        if (value.TryGetValue<double>(out var d))
        {
            confidence = d;
        }
        else if (value.TryGetValue<string>(out var s)
            && double.TryParse(s.Trim().TrimEnd('%'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var parsed))
        {
            confidence = parsed;
        }
        else
        {
            return 0;
        }

        // Manche Modelle antworten mit 0–1 statt 0–100.
        if (confidence is > 0 and < 1)
        {
            confidence *= 100;
        }

        return (int)Math.Round(Math.Clamp(confidence, 0, 100));
    }

    private static string? ExtractJsonObject(string content)
    {
        var start = content.IndexOf('{', StringComparison.Ordinal);
        var end = content.LastIndexOf('}');
        return start >= 0 && end > start ? content[start..(end + 1)] : null;
    }
}
