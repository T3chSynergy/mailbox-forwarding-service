namespace MailRouter.Infrastructure.Ai;

/// <summary>
/// Verbindung zu einem Sprachmodell mit OpenAI-kompatibler Chat-Completions-Schnittstelle
/// (z. B. Open WebUI, Ollama, vLLM, Azure OpenAI).
/// </summary>
public sealed class OpenAiCompatibleOptions
{
    /// <summary>
    /// Vollständige URL des Chat-Completions-Endpunkts, z. B.
    /// <c>https://openwebui.intern/api/chat/completions</c> oder <c>http://ollama:11434/v1/chat/completions</c>.
    /// </summary>
    public required Uri Endpoint { get; set; }

    /// <summary>API-Schlüssel. Wird nie protokolliert und gehört nicht ins Repository.</summary>
    public string? ApiKey { get; set; }

    /// <summary>
    /// Fehler in der Konfiguration (z. B. API-Schlüssel nicht entschlüsselbar). Ist er gesetzt, wird die KI nicht
    /// gefragt; jede Anfrage meldet stattdessen diesen Text. So bleibt die Oberfläche nutzbar.
    /// </summary>
    public string? ConfigurationError { get; set; }

    /// <summary>Modellname, z. B. <c>llama3.1:8b</c>.</summary>
    public required string Model { get; set; }

    /// <summary>Wie viele Zeichen des Mailtextes an die KI gehen.</summary>
    public int MaxBodyCharacters { get; set; } = 8000;

    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(60);

    /// <summary>
    /// Strukturierte Ausgabe per <c>response_format: json_schema</c> anfordern. Abschalten, wenn der Server das
    /// nicht unterstützt; die Antwort wird dann trotzdem als JSON gelesen.
    /// </summary>
    public bool UseJsonSchema { get; set; } = true;
}
