#Requires -Version 5.1
#Requires -RunAsAdministrator
<#
.SYNOPSIS
    Schritt 4 der Installation: Windows-Dienst "MailRouter" einrichten und starten.

.DESCRIPTION
    Voraussetzung: Schritte 1 bis 3.

    Das Skript
    1. legt den Dienst an (Start automatisch) oder gleicht einen vorhandenen an
       (Programmpfad, Datenordner),
    2. stellt das Dienstkonto ein: Bei einem normalen Konto wird das Kennwort
       abgefragt (oder mit -Credential übergeben) und von Windows beim Dienst
       gespeichert; ein gMSA braucht kein Kennwort,
    3. stellt den Neustart nach einem Absturz ein (nach 1 Minute),
    4. startet den Dienst und wartet, bis er läuft.

    Nach einem Kennwortwechsel des Dienstkontos das Skript erneut ausführen.

.PARAMETER InstallDir
    Programmordner aus Schritt 1. Vorgabe: "C:\Program Files\MailRouter".

.PARAMETER DataDir
    Datenordner aus Schritt 2. Vorgabe: "C:\ProgramData\MailRouter".

.PARAMETER ServiceAccount
    Dienstkonto wie in Schritt 2.

.PARAMETER Credential
    Nur für ein normales Konto: Anmeldedaten des Dienstkontos. Ohne Angabe
    fragt das Skript das Kennwort ab.

.PARAMETER NoStart
    Dienst nur einrichten, nicht starten.

.EXAMPLE
    .\Register-MailRouterService.ps1 -ServiceAccount 'FIRMA\svc-mailrouter'

.EXAMPLE
    .\Register-MailRouterService.ps1 -ServiceAccount 'FIRMA\gmsa-mailrouter$'
#>
[CmdletBinding()]
param(
    [string] $InstallDir = (Join-Path $env:ProgramFiles 'MailRouter'),

    [string] $DataDir = (Join-Path $env:ProgramData 'MailRouter'),

    [Parameter(Mandatory)]
    [string] $ServiceAccount,

    [pscredential] $Credential,

    [switch] $NoStart
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

Import-Module (Join-Path $PSScriptRoot 'MailRouter.Deploy.psm1') -Force
$defaults = Get-MailRouterDefault
$name = $defaults.ServiceName

$exe = Join-Path $InstallDir $defaults.ExeName
if (-not (Test-Path -LiteralPath $exe)) {
    throw "Das Programm fehlt ($exe). Zuerst Schritt 1 ausführen: .\Install-MailRouterProgram.ps1 -Source <Ordner>"
}
if (-not (Test-Path -LiteralPath (Join-Path $DataDir $defaults.SettingsName))) {
    throw "Im Datenordner '$DataDir' fehlt $($defaults.SettingsName). Zuerst Schritt 2 ausführen: .\Initialize-MailRouterDataDir.ps1"
}

Write-MailRouterStep 'Dienstkonto'
$svc = Resolve-MailRouterAccount -Name $ServiceAccount
if (-not (Test-MailRouterServiceLogonRight -Sid $svc.Sid)) {
    throw "$($svc.Account) hat das Recht 'Anmelden als Dienst' nicht. Schritt 2 ausführen (Initialize-MailRouterDataDir.ps1) bzw. das Konto in der GPO eintragen."
}
$password = $null
if (-not $svc.IsGmsa) {
    if (-not $Credential) {
        $Credential = Get-Credential -UserName $svc.Account -Message "Kennwort des Dienstkontos $($svc.Account)"
    }
    if (-not $Credential) { throw 'Ohne Kennwort lässt sich der Dienst nicht einrichten.' }
    $password = $Credential.GetNetworkCredential().Password
}
if ($svc.IsGmsa) { $kind = 'gMSA, ohne Kennwort' } else { $kind = 'Konto mit Kennwort' }
Write-MailRouterOk "$($svc.Account) ($kind)"

# Der Datenordner steht in der Kommandozeile des Dienstes, damit Dienst und Skripte denselben Ordner meinen.
$binaryPath = '"{0}" --DataDirectory "{1}"' -f $exe, $DataDir.TrimEnd('\')

Write-MailRouterStep "Dienst $name"
$service = Get-Service -Name $name -ErrorAction SilentlyContinue
if ($service -and $service.Status -ne 'Stopped') {
    Stop-Service -Name $name -Force
    $service.WaitForStatus('Stopped', [TimeSpan]::FromSeconds(60))
    Write-MailRouterInfo 'gestoppt.'
}
if (-not $service) {
    $params = @{
        Name           = $name
        BinaryPathName = $binaryPath
        DisplayName    = 'MailRouter – Umleitung aus Funktionspostfächern'
        Description    = 'Holt Mails per IMAP aus Funktionspostfächern ab und leitet sie nach Regeln um. Weboberfläche für Regeln und Protokoll.'
        StartupType    = 'Automatic'
    }
    New-Service @params | Out-Null
    Write-MailRouterOk 'angelegt (Start automatisch).'
}

# Programmpfad und Konto (auch bei einem vorhandenen Dienst, z. B. nach Kennwortwechsel)
$cim = Get-CimInstance -ClassName Win32_Service -Filter "Name='$name'"
$change = @{ PathName = $binaryPath; StartMode = 'Automatic' }
if (-not $svc.IsGmsa) {
    $change.StartName = $svc.StartName
    $change.StartPassword = $password
}
$result = Invoke-CimMethod -InputObject $cim -MethodName Change -Arguments $change
if ($result.ReturnValue -ne 0) {
    throw "Der Dienst ließ sich nicht einstellen (Win32_Service.Change: $($result.ReturnValue)). 15 = Konto oder Kennwort falsch, 22 = Konto ungültig."
}
if ($svc.IsGmsa) {
    # gMSA: Konto ohne Kennwort setzen
    & sc.exe config $name obj= $svc.Account | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "sc.exe config (gMSA) ist fehlgeschlagen (Exit-Code $LASTEXITCODE)." }
}
Write-MailRouterOk "läuft unter $($svc.Account), Datenordner $DataDir."

& sc.exe failure $name reset= 86400 actions= restart/60000/restart/60000/restart/60000 | Out-Null
if ($LASTEXITCODE -ne 0) { throw "sc.exe failure ist fehlgeschlagen (Exit-Code $LASTEXITCODE)." }
Write-MailRouterOk 'Neustart nach Absturz: nach 1 Minute.'

if ($NoStart) {
    Write-Host ''
    Write-MailRouterInfo "Nicht gestartet (-NoStart). Starten: Start-Service $name"
    return
}

Write-MailRouterStep 'Dienst starten'
try {
    Start-Service -Name $name
    (Get-Service -Name $name).WaitForStatus('Running', [TimeSpan]::FromSeconds(60))
    # Scheitert der Start an der Konfiguration, beendet sich der Dienst kurz nach "Running" wieder.
    Start-Sleep -Seconds 5
    if ((Get-Service -Name $name).Status -ne 'Running') { throw 'Der Dienst hat sich gleich wieder beendet.' }
}
catch {
    Write-Warning "Der Dienst läuft nicht: $($_.Exception.Message)"
    Write-MailRouterInfo 'Letzte Meldungen im Ereignisprotokoll (Anwendung):'
    Get-WinEvent -FilterHashtable @{ LogName = 'Application'; StartTime = (Get-Date).AddMinutes(-5); Level = 1, 2, 3 } `
        -MaxEvents 5 -ErrorAction SilentlyContinue |
        Where-Object { $_.ProviderName -in $defaults.EventSource, '.NET Runtime', 'Application Error' } |
        ForEach-Object { Write-MailRouterInfo ("[{0}] {1}" -f $_.ProviderName, (($_.Message -split "`r?`n") | Select-Object -First 6 | Out-String).Trim()) }
    throw 'Der Dienst MailRouter ließ sich nicht starten. Häufige Ursachen: kein Zertifikat eingestellt (Schritt 3), Kennwort falsch, appsettings.json fehlerhaft.'
}
Write-MailRouterOk 'läuft.'

Write-Host ''
Write-MailRouterInfo 'Abnahme: .\Test-MailRouter.ps1'
