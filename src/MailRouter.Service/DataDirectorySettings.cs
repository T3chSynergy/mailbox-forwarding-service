using MailRouter.Infrastructure.Configuration;
using Microsoft.Extensions.Configuration.Json;
using Microsoft.Extensions.FileProviders;

namespace MailRouter.Service;

internal static class DataDirectorySettings
{
    /// <summary>
    /// Liegt im Datenordner eine <c>appsettings.json</c>, ersetzt sie die aus dem Programmordner vollständig (an
    /// derselben Stelle der Rangfolge; Umgebungsvariablen und Kommandozeile gehen weiter vor). So gibt es auf dem
    /// Server genau eine Datei, die gilt, und Updates des Programmordners überschreiben sie nicht.
    /// </summary>
    public static bool Use(ConfigurationManager configuration, string dataDirectory, string contentRoot)
    {
        var file = Path.Combine(dataDirectory, DataPaths.SettingsFileName);
        if (string.Equals(Path.GetFullPath(dataDirectory), Path.GetFullPath(contentRoot), StringComparison.OrdinalIgnoreCase)
            || !File.Exists(file))
        {
            return false;
        }

        var source = new JsonConfigurationSource
        {
            FileProvider = new PhysicalFileProvider(dataDirectory),
            Path = DataPaths.SettingsFileName,
            Optional = false,
            ReloadOnChange = true,
        };
        var sources = ((IConfigurationBuilder)configuration).Sources;
        var index = sources.ToList().FindIndex(s =>
            s is JsonConfigurationSource json && string.Equals(json.Path, DataPaths.SettingsFileName, StringComparison.OrdinalIgnoreCase));
        if (index >= 0)
        {
            sources[index] = source;
        }
        else
        {
            sources.Add(source);
        }

        return true;
    }
}
