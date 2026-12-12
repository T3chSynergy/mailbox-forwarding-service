#Requires -Version 5.1
#Requires -RunAsAdministrator
<#
.SYNOPSIS
    Abnahme: prüft die Installation des MailRouter Schritt für Schritt und ändert nichts.

.DESCRIPTION
    Prüft nacheinander und meldet je Punkt OK oder FEHLER:
    A. Programm im Programmordner
    B. Datenordner: Rechte ohne Vererbung, appsettings.json lesbar und gültig
    C. Ereignisquelle im Anwendungsprotokoll
    D. Dienst: eingerichtet, Konto, Recht "Anmelden als Dienst", läuft
    E. Datenbank und Schlüssel liegen im Datenordner (nicht im Programmordner
       oder unter C:\Windows\System32)
    F. Weboberfläche antwortet und verlangt die Windows-Anmeldung
    G. keine Fehler des Dienstes im Ereignisprotokoll der letzten Stunde

    Mit -Until lässt sich die Prüfung nach einem Installationsschritt beenden,
    z. B. -Until B direkt nach Schritt 2. Der Exit-Code ist die Zahl der Fehler.

.PARAMETER InstallDir
    Programmordner. Vorgabe: "C:\Program Files\MailRouter".

.PARAMETER DataDir
    Datenordner. Vorgabe: "C:\ProgramData\MailRouter".

.PARAMETER Url
    Adresse der Oberfläche. Vorgabe: aus appsettings.json abgeleitet (bei HTTPS
    der erste Name im Zertifikat, sonst http://localhost:5080).

.PARAMETER Until
    Letzter Abschnitt, der geprüft wird (A bis G). Vorgabe: G.

.EXAMPLE
    .\Test-MailRouter.ps1

.EXAMPLE
    .\Test-MailRouter.ps1 -Until B
#>
[CmdletBinding()]
param(
    [string] $InstallDir = (Join-Path $env:ProgramFiles 'MailRouter'),

    [string] $DataDir = (Join-Path $env:ProgramData 'MailRouter'),

    [string] $Url,

    [ValidateSet('A', 'B', 'C', 'D', 'E', 'F', 'G')]
    [string] $Until = 'G'
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

Import-Module (Join-Path $PSScriptRoot 'MailRouter.Deploy.psm1') -Force
$defaults = Get-MailRouterDefault
$script:failed = 0

function Write-Check {
    param([bool] $Ok, [string] $Text, [string] $Hint)
    if ($Ok) {
        Write-Host "    OK:     $Text" -ForegroundColor Green
    }
    else {
        $script:failed++
        Write-Host "    FEHLER: $Text" -ForegroundColor Red
        if ($Hint) { Write-Host "            $Hint" }
    }
}

function Test-Section {
    param([string] $Letter)
    return ([string]::CompareOrdinal($Letter, $Until) -le 0)
}

$exe = Join-Path $InstallDir $defaults.ExeName
$settingsFile = Join-Path $DataDir $defaults.SettingsName

Write-MailRouterStep 'A. Programm'
$hasExe = Test-Path -LiteralPath $exe
Write-Check $hasExe "$exe vorhanden" 'Schritt 1: Install-MailRouterProgram.ps1'
if ($hasExe) { Write-MailRouterInfo "Version $((Get-Item -LiteralPath $exe).VersionInfo.ProductVersion)" }

$web = $null
if (Test-Section 'B') {
    Write-MailRouterStep 'B. Datenordner'
    $hasData = Test-Path -LiteralPath $DataDir
    Write-Check $hasData "$DataDir vorhanden" 'Schritt 2: Initialize-MailRouterDataDir.ps1'
    if ($hasData) {
        $acl = Get-Acl -LiteralPath $DataDir
        Write-Check $acl.AreAccessRulesProtected 'Rechte werden nicht geerbt' 'Schritt 2 erneut ausführen.'
        $sids = @($acl.Access | ForEach-Object {
                try { $_.IdentityReference.Translate([System.Security.Principal.SecurityIdentifier]).Value } catch { [string]$_.IdentityReference }
            })
        $broad = @($sids | Where-Object { $_ -in 'S-1-1-0', 'S-1-5-11', 'S-1-5-32-545' })
        Write-Check ($broad.Count -eq 0) 'kein Zugriff für "Jeder", "Authentifizierte Benutzer" oder "Benutzer"' 'Schritt 2 erneut ausführen.'
    }
    $hasSettings = Test-Path -LiteralPath $settingsFile
    Write-Check $hasSettings "$settingsFile vorhanden" 'Schritt 2: Initialize-MailRouterDataDir.ps1'
    if ($hasSettings) {
        try {
            $web = Get-MailRouterWebSetting -SettingsFile $settingsFile
            Write-Check $true 'appsettings.json ist gültiges JSON'
        }
        catch {
            Write-Check $false 'appsettings.json ist gültiges JSON' $_.Exception.Message
        }
    }
    if ($web) {
        if ($web.CertificateThumbprint) {
            $cert = Get-Item -LiteralPath "Cert:\LocalMachine\My\$($web.CertificateThumbprint)" -ErrorAction SilentlyContinue
            $certOk = [bool]($cert -and $cert.HasPrivateKey -and $cert.NotAfter -gt (Get-Date))
            Write-Check $certOk "Zertifikat $($web.CertificateThumbprint) vorhanden, mit privatem Schlüssel, gültig" 'Schritt 3: Set-MailRouterHttps.ps1'
            if ($certOk -and $cert.NotAfter -lt (Get-Date).AddDays(30)) {
                Write-Warning "Das Zertifikat läuft am $($cert.NotAfter.ToString('dd.MM.yyyy')) ab."
            }
        }
        elseif ($web.AllowHttp) {
            Write-Warning 'Weboberfläche über HTTP ohne Zertifikat (AllowHttp). Nur für Testserver.'
        }
        else {
            Write-Check $false 'HTTPS eingerichtet' 'Schritt 3: Set-MailRouterHttps.ps1 (ohne Zertifikat startet der Dienst nicht).'
        }
    }
}

if (Test-Section 'C') {
    Write-MailRouterStep 'C. Ereignisprotokoll'
    Write-Check ([System.Diagnostics.EventLog]::SourceExists($defaults.EventSource)) "Ereignisquelle '$($defaults.EventSource)' registriert" 'Schritt 2 erneut ausführen.'
}

$running = $false
if (Test-Section 'D') {
    Write-MailRouterStep 'D. Dienst'
    $cim = Get-CimInstance -ClassName Win32_Service -Filter "Name='$($defaults.ServiceName)'"
    Write-Check ([bool]$cim) "Dienst $($defaults.ServiceName) eingerichtet" 'Schritt 4: Register-MailRouterService.ps1'
    if ($cim) {
        Write-MailRouterInfo "Konto: $($cim.StartName), Start: $($cim.StartMode)"
        Write-Check ($cim.StartName -ne 'LocalSystem') 'läuft unter einem eigenen Dienstkonto' 'Schritt 4 mit -ServiceAccount ausführen.'
        Write-Check ($cim.PathName -like "*$exe*") 'Programmpfad zeigt auf den Programmordner' 'Schritt 4 erneut ausführen.'
        Write-Check ($cim.PathName -like "*--DataDirectory*$($DataDir.TrimEnd('\'))*") 'Datenordner steht in der Kommandozeile des Dienstes' 'Schritt 4 erneut ausführen.'
        if ($cim.StartName -ne 'LocalSystem') {
            try {
                $svc = Resolve-MailRouterAccount -Name $cim.StartName
                Write-Check (Test-MailRouterServiceLogonRight -Sid $svc.Sid) "Recht 'Anmelden als Dienst' für $($svc.Account)" 'Schritt 2 erneut ausführen bzw. GPO prüfen.'
            }
            catch {
                Write-Check $false "Dienstkonto $($cim.StartName) lässt sich auflösen" $_.Exception.Message
            }
        }
        $running = $cim.State -eq 'Running'
        Write-Check $running 'Dienst läuft' "Start-Service $($defaults.ServiceName); Ursache steht im Ereignisprotokoll (Anwendung)."
    }
}

if (Test-Section 'E') {
    Write-MailRouterStep 'E. Datenbank und Schlüssel'
    $db = Join-Path $DataDir 'mailrouter.db'
    Write-Check (Test-Path -LiteralPath $db) "$db vorhanden" 'Wird beim ersten Start des Dienstes angelegt.'
    foreach ($wrong in (Join-Path $env:SystemRoot 'System32\mailrouter.db'), (Join-Path $InstallDir 'mailrouter.db')) {
        Write-Check (-not (Test-Path -LiteralPath $wrong)) "keine Datenbank unter $wrong"
    }
    Write-Check (-not (Test-Path -LiteralPath (Join-Path $InstallDir 'keys'))) 'keine Schlüssel im Programmordner'
}

if (Test-Section 'F') {
    Write-MailRouterStep 'F. Weboberfläche'
    if (-not $Url -and $web) {
        if ($web.CertificateThumbprint) {
            $cert = Get-Item -LiteralPath "Cert:\LocalMachine\My\$($web.CertificateThumbprint)" -ErrorAction SilentlyContinue
            $hostName = 'localhost'
            if ($cert -and $cert.DnsNameList.Count -gt 0) { $hostName = $cert.DnsNameList[0].Unicode -replace '^\*\.', 'mailrouter.' }
            $Url = "https://$hostName"
            if ($web.HttpsPort -ne 443) { $Url = "${Url}:$($web.HttpsPort)" }
        }
        elseif ($web.AllowHttp) {
            $Url = "http://localhost:$($web.HttpPort)"
        }
    }
    if (-not $Url) {
        Write-Check $false 'Adresse der Oberfläche bekannt' 'Mit -Url angeben.'
    }
    else {
        Write-MailRouterInfo "Adresse: $Url"
        [Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
        $status = 0
        $authenticate = ''
        $errorText = ''
        try {
            $request = [Net.HttpWebRequest]::Create($Url)
            $request.Timeout = 15000
            $request.AllowAutoRedirect = $false
            $response = $request.GetResponse()
            $status = [int]$response.StatusCode
            $response.Close()
        }
        catch [Net.WebException] {
            $errorText = $_.Exception.Message
            if ($_.Exception.Response) {
                $status = [int]$_.Exception.Response.StatusCode
                $authenticate = [string]$_.Exception.Response.Headers['WWW-Authenticate']
                $_.Exception.Response.Close()
            }
        }
        Write-Check ($status -ne 0) 'Oberfläche antwortet' "$errorText Läuft der Dienst? Stimmt der Name mit dem Zertifikat überein und vertraut der Server dem Zertifikat?"
        if ($status -ne 0) {
            Write-Check ($status -eq 401 -and $authenticate -match 'Negotiate') "ohne Anmeldung abgewiesen (Status $status, verlangt Windows-Anmeldung)"
            try {
                $request = [Net.HttpWebRequest]::Create($Url)
                $request.Timeout = 30000
                $request.UseDefaultCredentials = $true
                $response = $request.GetResponse()
                Write-Check ([int]$response.StatusCode -eq 200) "mit Windows-Anmeldung als $env:USERNAME erreichbar (Status $([int]$response.StatusCode))"
                $response.Close()
            }
            catch [Net.WebException] {
                Write-Check $false "mit Windows-Anmeldung als $env:USERNAME erreichbar" $_.Exception.Message
            }
        }
    }
}

if (Test-Section 'G') {
    Write-MailRouterStep 'G. Fehler im Ereignisprotokoll (letzte Stunde)'
    $events = @(Get-WinEvent -FilterHashtable @{ LogName = 'Application'; StartTime = (Get-Date).AddHours(-1); Level = 1, 2 } -ErrorAction SilentlyContinue |
            Where-Object { $_.ProviderName -eq $defaults.EventSource -or ($_.ProviderName -in '.NET Runtime', 'Application Error' -and $_.Message -match 'MailRouter') })
    Write-Check ($events.Count -eq 0) "keine Fehler des Dienstes ($($events.Count) gefunden)"
    foreach ($e in ($events | Select-Object -First 3)) {
        Write-MailRouterInfo ("{0:HH:mm:ss} [{1}] {2}" -f $e.TimeCreated, $e.ProviderName, (($e.Message -split "`r?`n") | Select-Object -First 4 | Out-String).Trim())
    }
}

Write-Host ''
if ($script:failed -eq 0) {
    Write-Host "Abnahme bis Abschnitt ${Until}: alles in Ordnung." -ForegroundColor Green
}
else {
    Write-Host "Abnahme bis Abschnitt ${Until}: $script:failed Fehler." -ForegroundColor Red
}
exit $script:failed
