namespace MailRouter.Infrastructure.Configuration;

/// <summary>Ver- und Entschlüsselt Zugangsdaten (unter Windows per DPAPI).</summary>
public interface ISecretProtector
{
    string Protect(string plainText);

    string Unprotect(string protectedText);
}

public static class SecretResolver
{
    /// <summary>Verschlüsselter Wert hat Vorrang vor dem Klartext.</summary>
    public static string? Resolve(string? plain, string? protectedValue, ISecretProtector protector)
    {
        ArgumentNullException.ThrowIfNull(protector);
        return string.IsNullOrWhiteSpace(protectedValue) ? plain : protector.Unprotect(protectedValue);
    }
}
