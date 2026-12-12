using Microsoft.Data.Sqlite;

namespace MailRouter.Infrastructure.Configuration;

/// <summary>
/// Ablageort der veränderlichen Daten (Datenbank, Schlüssel, Konfiguration des Servers). Getrennt vom
/// Programmordner, damit das Dienstkonto dort nur lesen muss und die Daten eigene Dateirechte bekommen.
/// </summary>
public static class DataPaths
{
    /// <summary>Einstellung für den Datenordner (oberste Ebene der Konfiguration).</summary>
    public const string ConfigurationKey = "DataDirectory";

    /// <summary>Name der Konfigurationsdatei im Datenordner; sie hat Vorrang vor der im Programmordner.</summary>
    public const string SettingsFileName = "appsettings.json";

    /// <summary>
    /// Datenordner: der eingestellte (relativ zum Programmordner), sonst unter Windows
    /// <c>C:\ProgramData\MailRouter</c>. In der Entwicklung und außerhalb von Windows der Programmordner.
    /// </summary>
    public static string ResolveDataDirectory(string? configured, string contentRoot, bool isDevelopment)
    {
        ArgumentException.ThrowIfNullOrEmpty(contentRoot);
        if (!string.IsNullOrWhiteSpace(configured))
        {
            return Path.GetFullPath(configured.Trim(), contentRoot);
        }

        return !isDevelopment && OperatingSystem.IsWindows()
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "MailRouter")
            : contentRoot;
    }

    /// <summary>
    /// Macht einen relativen Dateinamen in der Verbindungszeichenfolge absolut (im Datenordner). SQLite löst
    /// relative Namen sonst gegen den Arbeitsordner auf, und der ist bei einem Windows-Dienst
    /// <c>C:\Windows\System32</c>.
    /// </summary>
    public static string ResolveConnectionString(string? connectionString, string dataDirectory)
    {
        ArgumentException.ThrowIfNullOrEmpty(dataDirectory);
        var builder = new SqliteConnectionStringBuilder(
            string.IsNullOrWhiteSpace(connectionString) ? "Data Source=mailrouter.db" : connectionString);
        var source = builder.DataSource;
        var inMemory = builder.Mode == SqliteOpenMode.Memory
            || source.Equals(":memory:", StringComparison.OrdinalIgnoreCase)
            || source.StartsWith("file:", StringComparison.OrdinalIgnoreCase);
        if (!inMemory && !string.IsNullOrEmpty(source) && !Path.IsPathRooted(source))
        {
            builder.DataSource = Path.GetFullPath(source, dataDirectory);
        }

        return builder.ConnectionString;
    }
}
