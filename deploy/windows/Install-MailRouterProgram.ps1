#Requires -Version 5.1
#Requires -RunAsAdministrator
<#
.SYNOPSIS
    Schritt 1 der Installation (und jedes Update): Programm in den Programmordner kopieren.

.DESCRIPTION
    Erwartet die veröffentlichte Anwendung im Ordner -Source. Sie steht im
    Ordner "publish" des Artefakts "mailrouter-win-x64" aus GitHub Actions
    (Workflow "PR-Checks") oder wird selbst erzeugt:
      dotnet publish src/MailRouter.Service -c Release -r win-x64 --self-contained -o publish

    Das Skript
    1. stoppt den Dienst "MailRouter", falls er läuft (bei einem Update),
    2. kopiert das Programm nach -InstallDir (Vorgabe "C:\Program Files\MailRouter"),
    3. startet den Dienst wieder, wenn er vorher lief.

    Im Programmordner liegen nur Programmdateien. Konfiguration, Datenbank und
    Schlüssel liegen im Datenordner (Schritt 2) und werden hier nicht angefasst.
    Ein Konto oder Kennwort wird nicht gebraucht.

.PARAMETER Source
    Ordner mit der veröffentlichten Anwendung (enthält MailRouter.Service.exe).

.PARAMETER InstallDir
    Programmordner. Vorgabe: "C:\Program Files\MailRouter".

.EXAMPLE
    .\Install-MailRouterProgram.ps1 -Source C:\Temp\mailrouter-win-x64\publish
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string] $Source,

    [string] $InstallDir = (Join-Path $env:ProgramFiles 'MailRouter')
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

Import-Module (Join-Path $PSScriptRoot 'MailRouter.Deploy.psm1') -Force
$defaults = Get-MailRouterDefault

if (-not (Test-Path -LiteralPath (Join-Path $Source $defaults.ExeName))) {
    throw "In '$Source' fehlt $($defaults.ExeName). Zuerst veröffentlichen: dotnet publish src/MailRouter.Service -c Release -r win-x64 --self-contained -o publish"
}

Write-MailRouterStep "Dienst $($defaults.ServiceName)"
$service = Get-Service -Name $defaults.ServiceName -ErrorAction SilentlyContinue
$wasRunning = $false
if (-not $service) {
    Write-MailRouterOk 'noch nicht eingerichtet (Erstinstallation).'
}
elseif ($service.Status -eq 'Stopped') {
    Write-MailRouterOk 'ist gestoppt.'
}
else {
    $wasRunning = $true
    Stop-Service -Name $defaults.ServiceName -Force
    $service.WaitForStatus('Stopped', [TimeSpan]::FromSeconds(60))
    Write-MailRouterOk 'gestoppt, wird nach dem Kopieren wieder gestartet.'
}

Write-MailRouterStep "Programm nach $InstallDir"
if (-not (Test-Path -LiteralPath $InstallDir)) {
    New-Item -ItemType Directory -Path $InstallDir | Out-Null
}
Copy-Item -Path (Join-Path $Source '*') -Destination $InstallDir -Recurse -Force
$exe = Join-Path $InstallDir $defaults.ExeName
$version = (Get-Item -LiteralPath $exe).VersionInfo.ProductVersion
Write-MailRouterOk "kopiert (Version $version)."

if ($wasRunning) {
    Write-MailRouterStep 'Dienst starten'
    Start-Service -Name $defaults.ServiceName
    (Get-Service -Name $defaults.ServiceName).WaitForStatus('Running', [TimeSpan]::FromSeconds(60))
    Write-MailRouterOk 'läuft wieder. Prüfen mit .\Test-MailRouter.ps1'
}
else {
    Write-Host ''
    Write-MailRouterInfo 'Weiter mit Schritt 2: .\Initialize-MailRouterDataDir.ps1 -ServiceAccount <Dienstkonto>'
}
