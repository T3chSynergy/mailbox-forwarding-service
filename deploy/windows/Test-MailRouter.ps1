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
    G. keine Fehler des Dienstes im Ereignisprotokoll seit seinem letzten Start
       (höchstens die letzte Stunde)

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
Write-Check -Ok $hasExe -Text "$exe vorhanden" -Hint 'Schritt 1: Install-MailRouterProgram.ps1'
if ($hasExe) { Write-MailRouterInfo "Version $((Get-Item -LiteralPath $exe).VersionInfo.ProductVersion)" }

$web = $null
if (Test-Section 'B') {
    Write-MailRouterStep 'B. Datenordner'
    $hasData = Test-Path -LiteralPath $DataDir
    Write-Check -Ok $hasData -Text "$DataDir vorhanden" -Hint 'Schritt 2: Initialize-MailRouterDataDir.ps1'
    if ($hasData) {
        $acl = Get-Acl -LiteralPath $DataDir
        Write-Check -Ok $acl.AreAccessRulesProtected -Text 'Rechte werden nicht geerbt' -Hint 'Schritt 2 erneut ausführen.'
        $sids = @($acl.Access | ForEach-Object {
                try { $_.IdentityReference.Translate([System.Security.Principal.SecurityIdentifier]).Value } catch { [string]$_.IdentityReference }
            })
        $broad = @($sids | Where-Object { $_ -in 'S-1-1-0', 'S-1-5-11', 'S-1-5-32-545' })
        Write-Check -Ok ($broad.Count -eq 0) -Text 'kein Zugriff für "Jeder", "Authentifizierte Benutzer" oder "Benutzer"' -Hint 'Schritt 2 erneut ausführen.'
    }
    $hasSettings = Test-Path -LiteralPath $settingsFile
    Write-Check -Ok $hasSettings -Text "$settingsFile vorhanden" -Hint 'Schritt 2: Initialize-MailRouterDataDir.ps1'
    if ($hasSettings) {
        try {
            $web = Get-MailRouterWebSetting -SettingsFile $settingsFile
            Write-Check -Ok $true -Text 'appsettings.json ist gültiges JSON'
        }
        catch {
            Write-Check -Ok $false -Text 'appsettings.json ist gültiges JSON' -Hint $_.Exception.Message
        }
    }
    if ($web) {
        if ($web.CertificateThumbprint) {
            $cert = Get-Item -LiteralPath "Cert:\LocalMachine\My\$($web.CertificateThumbprint)" -ErrorAction SilentlyContinue
            $certOk = [bool]($cert -and $cert.HasPrivateKey -and $cert.NotAfter -gt (Get-Date))
            Write-Check -Ok $certOk -Text "Zertifikat $($web.CertificateThumbprint) vorhanden, mit privatem Schlüssel, gültig" -Hint 'Schritt 3: Set-MailRouterHttps.ps1'
            if ($certOk -and $cert.NotAfter -lt (Get-Date).AddDays(30)) {
                Write-Warning "Das Zertifikat läuft am $($cert.NotAfter.ToString('dd.MM.yyyy')) ab."
            }
        }
        elseif ($web.AllowHttp) {
            Write-Warning 'Weboberfläche über HTTP ohne Zertifikat (AllowHttp). Nur für Testserver.'
        }
        else {
            Write-Check -Ok $false -Text 'HTTPS eingerichtet' -Hint 'Schritt 3: Set-MailRouterHttps.ps1 (ohne Zertifikat startet der Dienst nicht).'
        }

        # KI-Anbindung: Adresse plausibel, verschlüsselter Schlüssel auf diesem Server lesbar
        $ai = $null
        $root = [IO.File]::ReadAllText($settingsFile) | ConvertFrom-Json
        if ($root.PSObject.Properties['MailRouter'] -and $root.MailRouter.PSObject.Properties['Ai']) { $ai = $root.MailRouter.Ai }
        if ($ai) {
            $endpoint = ''
            if ($ai.PSObject.Properties['Endpoint']) { $endpoint = [string]$ai.Endpoint }
            $uri = $null
            $endpointOk = [Uri]::TryCreate($endpoint, [UriKind]::Absolute, [ref]$uri) -and $uri.AbsolutePath.TrimEnd('/').EndsWith('/chat/completions')
            Write-Check -Ok $endpointOk -Text "KI-Endpunkt $endpoint" -Hint 'Ai:Endpoint muss auf /chat/completions enden, bei Open WebUI https://<server>/api/chat/completions.'

            $protected = ''
            if ($ai.PSObject.Properties['ApiKeyProtected']) { $protected = [string]$ai.ApiKeyProtected }
            if ($protected) {
                $keyOk = $false
                try {
                    Add-Type -AssemblyName System.Security
                    $entropy = [Text.Encoding]::UTF8.GetBytes('MailRouter')
                    $scope = [Security.Cryptography.DataProtectionScope]::LocalMachine
                    [void][Security.Cryptography.ProtectedData]::Unprotect([Convert]::FromBase64String($protected), $entropy, $scope)
                    $keyOk = $true
                }
                catch {
                    $keyOk = $false
                }
                Write-Check -Ok $keyOk -Text 'Ai:ApiKeyProtected lässt sich auf diesem Server entschlüsseln' `
                    -Hint ('Dort gehört die Ausgabe von "MailRouter.Service.exe protect <Schlüssel>" hin, auf diesem Server erzeugt, ' +
                        'nicht der Schlüssel selbst.')
            }
            if ($ai.PSObject.Properties['UseProxy'] -and -not [bool]$ai.UseProxy) {
                Write-MailRouterInfo 'KI-Verbindung direkt ohne Proxy (Ai:UseProxy = false).'
            }
        }
    }
}

if (Test-Section 'C') {
    Write-MailRouterStep 'C. Ereignisprotokoll'
    Write-Check -Ok ([System.Diagnostics.EventLog]::SourceExists($defaults.EventSource)) -Text "Ereignisquelle '$($defaults.EventSource)' registriert" -Hint 'Schritt 2 erneut ausführen.'
}

$running = $false
if (Test-Section 'D') {
    Write-MailRouterStep 'D. Dienst'
    $cim = Get-CimInstance -ClassName Win32_Service -Filter "Name='$($defaults.ServiceName)'"
    Write-Check -Ok ([bool]$cim) -Text "Dienst $($defaults.ServiceName) eingerichtet" -Hint 'Schritt 4: Register-MailRouterService.ps1'
    if ($cim) {
        Write-MailRouterInfo "Konto: $($cim.StartName), Start: $($cim.StartMode)"
        Write-Check -Ok ($cim.StartName -ne 'LocalSystem') -Text 'läuft unter einem eigenen Dienstkonto' -Hint 'Schritt 4 mit -ServiceAccount ausführen.'
        Write-Check -Ok ($cim.PathName -like "*$exe*") -Text 'Programmpfad zeigt auf den Programmordner' -Hint 'Schritt 4 erneut ausführen.'
        Write-Check -Ok ($cim.PathName -like "*--DataDirectory*$($DataDir.TrimEnd('\'))*") -Text 'Datenordner steht in der Kommandozeile des Dienstes' -Hint 'Schritt 4 erneut ausführen.'
        if ($cim.StartName -ne 'LocalSystem') {
            try {
                $svc = Resolve-MailRouterAccount -Name $cim.StartName
                Write-Check -Ok (Test-MailRouterServiceLogonRight -Sid $svc.Sid) -Text "Recht 'Anmelden als Dienst' für $($svc.Account)" -Hint 'Schritt 2 erneut ausführen bzw. GPO prüfen.'
            }
            catch {
                Write-Check -Ok $false -Text "Dienstkonto $($cim.StartName) lässt sich auflösen" -Hint $_.Exception.Message
            }
        }
        $running = $cim.State -eq 'Running'
        Write-Check -Ok $running -Text 'Dienst läuft' -Hint "Start-Service $($defaults.ServiceName); Ursache steht im Ereignisprotokoll (Anwendung)."
    }
}

if (Test-Section 'E') {
    Write-MailRouterStep 'E. Datenbank und Schlüssel'
    $db = Join-Path $DataDir 'mailrouter.db'
    Write-Check -Ok (Test-Path -LiteralPath $db) -Text "$db vorhanden" -Hint 'Wird beim ersten Start des Dienstes angelegt.'
    foreach ($wrong in (Join-Path $env:SystemRoot 'System32\mailrouter.db'), (Join-Path $InstallDir 'mailrouter.db')) {
        Write-Check -Ok (-not (Test-Path -LiteralPath $wrong)) -Text "keine Datenbank unter $wrong"
    }
    Write-Check -Ok (-not (Test-Path -LiteralPath (Join-Path $InstallDir 'keys'))) -Text 'keine Schlüssel im Programmordner'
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
        Write-Check -Ok $false -Text 'Adresse der Oberfläche bekannt' -Hint 'Mit -Url angeben.'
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
        Write-Check -Ok ($status -ne 0) -Text 'Oberfläche antwortet' -Hint "$errorText Läuft der Dienst? Stimmt der Name mit dem Zertifikat überein und vertraut der Server dem Zertifikat?"
        if ($status -ne 0) {
            Write-Check -Ok ($status -eq 401 -and $authenticate -match 'Negotiate') -Text "ohne Anmeldung abgewiesen (Status $status, verlangt Windows-Anmeldung)"
            try {
                $request = [Net.HttpWebRequest]::Create($Url)
                $request.Timeout = 30000
                $request.UseDefaultCredentials = $true
                $response = $request.GetResponse()
                Write-Check -Ok ([int]$response.StatusCode -eq 200) -Text "mit Windows-Anmeldung als $env:USERNAME erreichbar (Status $([int]$response.StatusCode))"
                $response.Close()
            }
            catch [Net.WebException] {
                Write-Check -Ok $false -Text "mit Windows-Anmeldung als $env:USERNAME erreichbar" -Hint $_.Exception.Message
            }
        }
    }
}

if (Test-Section 'G') {
    # Seit dem letzten Start des Dienstes, höchstens die letzte Stunde: Ein behobener Startfehler von vorhin zählt nicht mehr.
    $since = (Get-Date).AddHours(-1)
    $runningService = Get-CimInstance -ClassName Win32_Service -Filter "Name='$($defaults.ServiceName)' AND State='Running'"
    if ($runningService -and $runningService.ProcessId) {
        $started = (Get-Process -Id $runningService.ProcessId).StartTime
        if ($started -gt $since) { $since = $started }
    }
    Write-MailRouterStep "G. Fehler im Ereignisprotokoll (seit $($since.ToString('HH:mm:ss')))"
    $events = @(Get-WinEvent -FilterHashtable @{ LogName = 'Application'; StartTime = $since; Level = 1, 2 } -ErrorAction SilentlyContinue |
            Where-Object { $_.ProviderName -eq $defaults.EventSource -or ($_.ProviderName -in '.NET Runtime', 'Application Error' -and $_.Message -match 'MailRouter') })
    Write-Check -Ok ($events.Count -eq 0) -Text "keine Fehler des Dienstes ($($events.Count) gefunden)"
    foreach ($e in ($events | Select-Object -First 3)) {
        Write-MailRouterInfo ("{0:HH:mm:ss} [{1}] {2}" -f $e.TimeCreated, $e.ProviderName, (($e.Message -split "`r?`n") | Where-Object { $_.Trim() } | Select-Object -First 4 | Out-String).Trim())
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
