using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using MailRouter.Infrastructure.Configuration;

namespace MailRouter.Service;

internal static class SecretProtectors
{
    public static ISecretProtector Create(bool machineScope) =>
        OperatingSystem.IsWindows() ? new DpapiSecretProtector(machineScope) : new UnsupportedSecretProtector();
}

/// <summary>
/// Verschlüsselt mit Windows DPAPI. Mit <c>machineScope</c> kann jedes Konto auf diesem Server entschlüsseln
/// (passend für den Dienst); die Werte sind auf anderen Rechnern wertlos.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class DpapiSecretProtector(bool machineScope) : ISecretProtector
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("MailRouter");

    private DataProtectionScope Scope => machineScope ? DataProtectionScope.LocalMachine : DataProtectionScope.CurrentUser;

    public string Protect(string plainText) =>
        Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(plainText), Entropy, Scope));

    public string Unprotect(string protectedText) =>
        Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(protectedText), Entropy, Scope));
}

/// <summary>Außerhalb von Windows (Entwicklung, CI) gibt es kein DPAPI; dort nur Klartext-Werte verwenden.</summary>
internal sealed class UnsupportedSecretProtector : ISecretProtector
{
    public string Protect(string plainText) =>
        throw new PlatformNotSupportedException("Verschlüsselte Zugangsdaten (DPAPI) gibt es nur unter Windows.");

    public string Unprotect(string protectedText) =>
        throw new PlatformNotSupportedException("Verschlüsselte Zugangsdaten (DPAPI) gibt es nur unter Windows.");
}
