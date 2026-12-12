#Requires -Version 5.1
#Requires -RunAsAdministrator
<#
.SYNOPSIS
    Schritt 3 der Installation: HTTPS für die Weboberfläche einrichten (oder HTTP für einen Testserver erlauben).

.DESCRIPTION
    Voraussetzung: Schritt 2 (Initialize-MailRouterDataDir.ps1).

    Ohne Zertifikat startet der Dienst nicht, weil in der Oberfläche
    Postfach-Kennwörter eingegeben werden. Das Skript

    mit -CertificateThumbprint
    1. prüft, dass das Zertifikat unter "Lokaler Computer → Eigene Zertifikate"
       liegt, einen privaten Schlüssel hat und noch gültig ist,
    2. gibt dem Dienstkonto Leserecht auf den privaten Schlüssel,
    3. trägt Fingerabdruck und Port in appsettings.json im Datenordner ein.

    mit -AllowHttp (nur Testserver)
       trägt "AllowHttp": true ein; die Oberfläche läuft dann unverschlüsselt
       auf Port 5080.

    Mit -OpenFirewall wird zusätzlich eine eingehende Firewallregel für den
    Port angelegt. Nach einem Zertifikatswechsel das Skript mit dem neuen
    Fingerabdruck erneut ausführen und den Dienst neu starten.

.PARAMETER DataDir
    Datenordner aus Schritt 2. Vorgabe: "C:\ProgramData\MailRouter".

.PARAMETER ServiceAccount
    Dienstkonto wie in Schritt 2.

.PARAMETER CertificateThumbprint
    Fingerabdruck des Zertifikats (Leerzeichen sind erlaubt).

.PARAMETER Port
    Port der Oberfläche. Vorgabe: 443 mit Zertifikat, 5080 mit -AllowHttp.

.PARAMETER AllowHttp
    Nur für Testserver: kein Zertifikat, Oberfläche über HTTP.

.PARAMETER OpenFirewall
    Eingehende Firewallregel "MailRouter Weboberfläche" für den Port anlegen.

.EXAMPLE
    .\Set-MailRouterHttps.ps1 -ServiceAccount 'FIRMA\svc-mailrouter' -CertificateThumbprint '3A1F ...' -OpenFirewall

.EXAMPLE
    .\Set-MailRouterHttps.ps1 -ServiceAccount 'FIRMA\svc-mailrouter' -AllowHttp
#>
[CmdletBinding(DefaultParameterSetName = 'Https')]
param(
    [string] $DataDir = (Join-Path $env:ProgramData 'MailRouter'),

    [Parameter(Mandatory)]
    [string] $ServiceAccount,

    [Parameter(Mandatory, ParameterSetName = 'Https')]
    [string] $CertificateThumbprint,

    [ValidateRange(1, 65535)]
    [int] $Port,

    [Parameter(Mandatory, ParameterSetName = 'Http')]
    [switch] $AllowHttp,

    [switch] $OpenFirewall
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

Import-Module (Join-Path $PSScriptRoot 'MailRouter.Deploy.psm1') -Force
$defaults = Get-MailRouterDefault

$settingsFile = Join-Path $DataDir $defaults.SettingsName
if (-not (Test-Path -LiteralPath $settingsFile)) {
    throw "$settingsFile fehlt. Zuerst Schritt 2 ausführen: .\Initialize-MailRouterDataDir.ps1 -ServiceAccount '$ServiceAccount'"
}
$svc = Resolve-MailRouterAccount -Name $ServiceAccount
$text = [IO.File]::ReadAllText($settingsFile)

if ($AllowHttp) {
    if (-not $Port) { $Port = 5080 }
    Write-MailRouterStep 'HTTP ohne Zertifikat (nur Testserver)'
    $text = Set-MailRouterSettingValue -Text $text -Name 'AllowHttp' -Value 'true'
    $text = Set-MailRouterSettingValue -Text $text -Name 'CertificateThumbprint' -Value '""'
    if ($Port -ne 5080) {
        throw 'Mit -AllowHttp ist der Port fest 5080 (anderer Port: "HttpPort" im Abschnitt "Web" von Hand eintragen).'
    }
    Write-Warning 'Die Oberfläche läuft unverschlüsselt. Kennwörter, die dort eingegeben werden, sind im Netz mitlesbar.'
}
else {
    if (-not $Port) { $Port = 443 }
    $thumbprint = ($CertificateThumbprint -replace '[^0-9A-Fa-f]', '').ToUpperInvariant()

    Write-MailRouterStep "Zertifikat $thumbprint"
    $cert = Get-Item -LiteralPath "Cert:\LocalMachine\My\$thumbprint" -ErrorAction SilentlyContinue
    if (-not $cert) {
        throw "Unter 'Lokaler Computer → Eigene Zertifikate' gibt es kein Zertifikat mit dem Fingerabdruck $thumbprint."
    }
    if (-not $cert.HasPrivateKey) {
        throw 'Zum Zertifikat gehört kein privater Schlüssel. Zertifikat mit privatem Schlüssel (PFX) importieren.'
    }
    if ($cert.NotAfter -lt (Get-Date)) {
        throw "Das Zertifikat ist am $($cert.NotAfter.ToString('dd.MM.yyyy')) abgelaufen."
    }
    Write-MailRouterOk "$($cert.Subject), gültig bis $($cert.NotAfter.ToString('dd.MM.yyyy'))"
    Write-MailRouterInfo "Namen im Zertifikat: $(($cert.DnsNameList | ForEach-Object { $_.Unicode }) -join ', ')"

    Write-MailRouterStep 'Leserecht auf den privaten Schlüssel'
    $keyName = $null
    $rsaExt = [System.Security.Cryptography.X509Certificates.RSACertificateExtensions]
    $ecExt = [System.Security.Cryptography.X509Certificates.ECDsaCertificateExtensions]
    $key = $rsaExt::GetRSAPrivateKey($cert)
    if (-not $key) { $key = $ecExt::GetECDsaPrivateKey($cert) }
    if ($key -and $key.PSObject.Properties['Key']) {
        $keyName = $key.Key.UniqueName
    }
    elseif ($key -and $key.PSObject.Properties['CspKeyContainerInfo']) {
        $keyName = $key.CspKeyContainerInfo.UniqueKeyContainerName
    }
    $keyFile = $null
    if ($keyName) {
        foreach ($dir in 'Microsoft\Crypto\Keys', 'Microsoft\Crypto\RSA\MachineKeys') {
            $candidate = Join-Path (Join-Path $env:ProgramData $dir) $keyName
            if (Test-Path -LiteralPath $candidate) { $keyFile = $candidate }
        }
    }
    if ($keyFile) {
        $acl = Get-Acl -LiteralPath $keyFile
        $rule = New-Object System.Security.AccessControl.FileSystemAccessRule $svc.Sid, 'Read', 'Allow'
        $acl.AddAccessRule($rule)
        Set-Acl -LiteralPath $keyFile -AclObject $acl
        Write-MailRouterOk "$($svc.Account) darf den privaten Schlüssel lesen."
    }
    else {
        Write-Warning ("Die Schlüsseldatei wurde nicht gefunden (z. B. Schlüssel in einem HSM). Leserecht von Hand vergeben: " +
            "certlm.msc → Zertifikat → Alle Aufgaben → Private Schlüssel verwalten → $($svc.Account): Lesen.")
    }

    $text = Set-MailRouterSettingValue -Text $text -Name 'CertificateThumbprint' -Value "`"$thumbprint`""
    $text = Set-MailRouterSettingValue -Text $text -Name 'HttpsPort' -Value "$Port"
    $text = Set-MailRouterSettingValue -Text $text -Name 'AllowHttp' -Value 'false'
}

Write-MailRouterStep "Konfiguration $settingsFile"
[IO.File]::WriteAllText($settingsFile, $text, (New-Object Text.UTF8Encoding $false))
Set-MailRouterAcl -Path $settingsFile -AccountSid $svc.Sid -AccountRights ReadAndExecute
if ($AllowHttp) {
    Write-MailRouterOk "eingetragen: HTTP auf Port $Port."
}
else {
    Write-MailRouterOk "eingetragen: HTTPS auf Port $Port."
}

if ($OpenFirewall) {
    Write-MailRouterStep "Firewallregel für TCP $Port"
    $ruleName = 'MailRouter Weboberfläche'
    Get-NetFirewallRule -DisplayName $ruleName -ErrorAction SilentlyContinue | Remove-NetFirewallRule
    New-NetFirewallRule -DisplayName $ruleName -Direction Inbound -Action Allow -Protocol TCP -LocalPort $Port | Out-Null
    Write-MailRouterOk 'eingehend erlaubt.'
}

Write-Host ''
if (Get-Service -Name $defaults.ServiceName -ErrorAction SilentlyContinue) {
    Write-MailRouterInfo "Dienst neu starten, damit die Änderung gilt: Restart-Service $($defaults.ServiceName)"
}
else {
    Write-MailRouterInfo "Weiter mit Schritt 4: .\Register-MailRouterService.ps1 -ServiceAccount '$($svc.Account)'"
}
