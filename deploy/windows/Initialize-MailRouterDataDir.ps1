#Requires -Version 5.1
#Requires -RunAsAdministrator
<#
.SYNOPSIS
    Schritt 2 der Installation: Datenordner, Rechte des Dienstkontos, appsettings.json, Ereignisquelle.

.DESCRIPTION
    Voraussetzung: Schritt 1 (Install-MailRouterProgram.ps1).

    Das Skript
    1. legt den Datenordner an und setzt die Rechte: nur SYSTEM, Administratoren
       und das Dienstkonto (Ändern). Dort liegen Konfiguration, Datenbank und die
       Schlüssel für den Sitzungsschutz. Andere Konten des Servers können die
       Dateien damit nicht lesen.
    2. legt appsettings.json im Datenordner an, falls es sie noch nicht gibt
       (eine vorhandene bleibt unverändert), aus der Vorlage im Programmordner.
       Diese Datei gilt auf dem Server; Updates überschreiben sie nicht. Das
       Dienstkonto darf sie nur lesen.
    3. registriert die Ereignisquelle "MailRouter" im Anwendungsprotokoll.
    4. gibt dem Dienstkonto lokal das Recht "Anmelden als Dienst". Wird das
       Recht per GPO verwaltet, dort eintragen.

    Ein Kennwort wird hier nicht gebraucht. Das Skript kann beliebig oft
    ausgeführt werden.

.PARAMETER InstallDir
    Programmordner aus Schritt 1. Vorgabe: "C:\Program Files\MailRouter".

.PARAMETER DataDir
    Datenordner. Vorgabe: "C:\ProgramData\MailRouter".

.PARAMETER ServiceAccount
    Dienstkonto: "FIRMA\svc-mailrouter" (normales Konto), ".\name" (lokales
    Konto) oder "FIRMA\gmsa-mailrouter$" (gMSA, endet auf "$").

.EXAMPLE
    .\Initialize-MailRouterDataDir.ps1 -ServiceAccount 'FIRMA\svc-mailrouter'
#>
[CmdletBinding()]
param(
    [string] $InstallDir = (Join-Path $env:ProgramFiles 'MailRouter'),

    [string] $DataDir = (Join-Path $env:ProgramData 'MailRouter'),

    [Parameter(Mandatory)]
    [string] $ServiceAccount
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

Import-Module (Join-Path $PSScriptRoot 'MailRouter.Deploy.psm1') -Force
$defaults = Get-MailRouterDefault

$template = Join-Path $InstallDir $defaults.SettingsName
if (-not (Test-Path -LiteralPath (Join-Path $InstallDir $defaults.ExeName))) {
    throw "Das Programm fehlt in '$InstallDir'. Zuerst Schritt 1 ausführen: .\Install-MailRouterProgram.ps1 -Source <Ordner>"
}
$settingsFile = Join-Path $DataDir $defaults.SettingsName

Write-MailRouterStep 'Dienstkonto'
$svc = Resolve-MailRouterAccount -Name $ServiceAccount
if ($svc.IsGmsa) { $kind = 'gMSA' } else { $kind = 'Konto mit Kennwort' }
Write-MailRouterOk "$($svc.Account) ($($svc.Sid.Value)), $kind"

Write-MailRouterStep "Datenordner $DataDir"
if (-not (Test-Path -LiteralPath $DataDir)) {
    New-Item -ItemType Directory -Path $DataDir | Out-Null
    Write-MailRouterInfo "angelegt: $DataDir"
}
Set-MailRouterAcl -Path $DataDir -AccountSid $svc.Sid -AccountRights Modify
Write-MailRouterOk "Rechte: SYSTEM und Administratoren Vollzugriff, $($svc.Account) Ändern, sonst niemand."

Write-MailRouterStep "Konfiguration $settingsFile"
if (-not (Test-Path -LiteralPath $settingsFile)) {
    Copy-Item -LiteralPath $template -Destination $settingsFile
    Write-MailRouterOk 'aus der Vorlage im Programmordner angelegt.'
    Write-Warning "$settingsFile anpassen: AllowedTargetDomains, Smtp, Ai und Web:AdminGroups (siehe docs/betrieb.md)."
}
else {
    Write-MailRouterOk 'vorhanden, bleibt unverändert.'
}
Set-MailRouterAcl -Path $settingsFile -AccountSid $svc.Sid -AccountRights ReadAndExecute
Write-MailRouterOk "$($svc.Account) darf sie nur lesen."

Write-MailRouterStep "Ereignisquelle '$($defaults.EventSource)'"
if ([System.Diagnostics.EventLog]::SourceExists($defaults.EventSource)) {
    Write-MailRouterOk 'bereits registriert.'
}
else {
    New-EventLog -LogName Application -Source $defaults.EventSource
    Write-MailRouterOk 'im Anwendungsprotokoll registriert.'
}

Write-MailRouterStep 'Recht "Anmelden als Dienst"'
if (Grant-MailRouterServiceLogonRight -Sid $svc.Sid) {
    Write-MailRouterOk 'vergeben (lokale Sicherheitsrichtlinie).'
}
else {
    Write-MailRouterOk 'war bereits vergeben.'
}
Write-MailRouterInfo 'Wird dieses Recht per GPO verwaltet, das Dienstkonto dort eintragen.'

Write-Host ''
Write-MailRouterInfo "Jetzt $settingsFile anpassen."
Write-MailRouterInfo "Weiter mit Schritt 3: .\Set-MailRouterHttps.ps1 -ServiceAccount '$($svc.Account)' -CertificateThumbprint <Fingerabdruck>"
