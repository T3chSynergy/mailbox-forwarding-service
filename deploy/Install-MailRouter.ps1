<#
.SYNOPSIS
  Installiert oder aktualisiert den MailRouter als Windows-Dienst.

.DESCRIPTION
  Erwartet die veröffentlichte Anwendung (dotnet publish) im Ordner -Source.
  Kopiert sie nach -InstallPath, behält eine vorhandene appsettings.json und die Datenbank bei
  und richtet den Dienst unter dem angegebenen Dienstkonto ein.

  Veröffentlichen (auf dem Build-Rechner):
    dotnet publish src/MailRouter.Service -c Release -r win-x64 --self-contained -o publish

  Zugangsdaten verschlüsseln (auf dem Zielserver, Ergebnis in appsettings.json eintragen):
    & "C:\Program Files\MailRouter\MailRouter.Service.exe" protect "Passwort"

.EXAMPLE
  .\Install-MailRouter.ps1 -Source .\publish -ServiceAccount "DOMAENE\svc-mailrouter$"
#>
[CmdletBinding(SupportsShouldProcess)]
param(
    [Parameter(Mandatory)]
    [string] $Source,

    [string] $InstallPath = "$env:ProgramFiles\MailRouter",

    # Dienstkonto, z. B. ein gMSA ("DOMAENE\svc-mailrouter$"). Leer = LocalSystem.
    [string] $ServiceAccount,

    [pscredential] $Credential,

    [string] $ServiceName = 'MailRouter'
)

$ErrorActionPreference = 'Stop'

$exe = Join-Path $InstallPath 'MailRouter.Service.exe'
$service = Get-Service -Name $ServiceName -ErrorAction SilentlyContinue

if ($service -and $service.Status -ne 'Stopped') {
    Write-Host "Stoppe Dienst $ServiceName ..."
    Stop-Service -Name $ServiceName -Force
    $service.WaitForStatus('Stopped', [TimeSpan]::FromSeconds(60))
}

New-Item -ItemType Directory -Force -Path $InstallPath | Out-Null

# Ereignisquelle für das Windows-Ereignisprotokoll (braucht Administratorrechte)
if (-not [System.Diagnostics.EventLog]::SourceExists('MailRouter')) {
    New-EventLog -LogName Application -Source 'MailRouter'
}

# Vorhandene Konfiguration und Datenbank nicht überschreiben
$keep = @('appsettings.json', 'mailrouter.db', 'mailrouter.db-shm', 'mailrouter.db-wal')
Get-ChildItem -Path $Source | Where-Object {
    -not ($keep -contains $_.Name -and (Test-Path (Join-Path $InstallPath $_.Name)))
} | Copy-Item -Destination $InstallPath -Recurse -Force

if (-not $service) {
    Write-Host "Lege Dienst $ServiceName an ..."
    $params = @{
        Name           = $ServiceName
        BinaryPathName = "`"$exe`""
        DisplayName    = 'MailRouter – Umleitung aus Funktionspostfächern'
        Description    = 'Holt Mails per IMAP aus Funktionspostfächern ab und leitet sie nach Regeln um.'
        StartupType    = 'Automatic'
    }
    if ($Credential) { $params.Credential = $Credential }
    New-Service @params | Out-Null

    if ($ServiceAccount -and -not $Credential) {
        # gMSA: Konto ohne Passwort setzen
        & sc.exe config $ServiceName obj= $ServiceAccount | Out-Null
    }

    # Bei Absturz nach 1 Minute neu starten
    & sc.exe failure $ServiceName reset= 86400 actions= restart/60000/restart/60000/restart/60000 | Out-Null
}

# Dienstkonto braucht Schreibrechte im Installationsordner (SQLite-Datenbank)
if ($ServiceAccount) {
    $acl = Get-Acl $InstallPath
    $rule = New-Object System.Security.AccessControl.FileSystemAccessRule($ServiceAccount, 'Modify', 'ContainerInherit,ObjectInherit', 'None', 'Allow')
    $acl.AddAccessRule($rule)
    Set-Acl -Path $InstallPath -AclObject $acl
}

Write-Host "Starte Dienst $ServiceName ..."
Start-Service -Name $ServiceName
Get-Service -Name $ServiceName
