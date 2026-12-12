#Requires -Version 5.1
<#
.SYNOPSIS
    Gemeinsame Hilfsfunktionen für die Installationsskripte des MailRouter.

.DESCRIPTION
    Wird von allen Skripten in deploy\windows geladen. Enthält keine eigenständigen Schritte.

    Konten werden über SIDs angesprochen, damit die Skripte auch auf
    deutschsprachigen Servern funktionieren ("Administratoren" statt
    "Administrators").
#>

Set-StrictMode -Version Latest

$script:ServiceName = 'MailRouter'
$script:EventSource = 'MailRouter'
$script:ExeName = 'MailRouter.Service.exe'
$script:SettingsName = 'appsettings.json'
$script:DefaultInstallDir = Join-Path $env:ProgramFiles 'MailRouter'
$script:DefaultDataDir = Join-Path $env:ProgramData 'MailRouter'

$script:SidSystem = New-Object System.Security.Principal.SecurityIdentifier 'S-1-5-18'
$script:SidAdministrators = New-Object System.Security.Principal.SecurityIdentifier 'S-1-5-32-544'

function Get-MailRouterDefault {
    <#
    .SYNOPSIS
        Liefert die Standardwerte (Pfade, Namen) als Objekt.
    #>
    [CmdletBinding()]
    [OutputType([pscustomobject])]
    param()
    [pscustomobject]@{
        ServiceName  = $script:ServiceName
        EventSource  = $script:EventSource
        ExeName      = $script:ExeName
        SettingsName = $script:SettingsName
        InstallDir   = $script:DefaultInstallDir
        DataDir      = $script:DefaultDataDir
    }
}

function Write-MailRouterStep {
    <#
    .SYNOPSIS
        Überschrift eines Installationsschritts auf der Konsole.
    #>
    [CmdletBinding()]
    param([Parameter(Mandatory)][string] $Message)
    Write-Host ''
    Write-Host "==> $Message" -ForegroundColor Cyan
}

function Write-MailRouterInfo {
    <#
    .SYNOPSIS
        Eingerückte Zeile auf der Konsole.
    #>
    [CmdletBinding()]
    param([Parameter(Mandatory)][string] $Message)
    Write-Host "    $Message"
}

function Write-MailRouterOk {
    <#
    .SYNOPSIS
        Erfolgsmeldung (grün) auf der Konsole.
    #>
    [CmdletBinding()]
    param([Parameter(Mandatory)][string] $Message)
    Write-Host "    OK: $Message" -ForegroundColor Green
}

function Resolve-MailRouterAccount {
    <#
    .SYNOPSIS
        Löst das Dienstkonto auf: gMSA (Name endet auf "$") oder normales Konto mit Kennwort.
    .DESCRIPTION
        Akzeptiert "FIRMA\svc-mailrouter" (Domänenkonto), ".\mailrouter-svc" oder
        "mailrouter-svc" (lokales Konto dieses Servers) und "FIRMA\gmsa-mailrouter$"
        (gMSA). Liefert Account ("DOMÄNE\name"), StartName (Schreibweise für den
        Dienst), Sid und IsGmsa.
    #>
    [CmdletBinding()]
    [OutputType([pscustomobject])]
    param([Parameter(Mandatory)][string] $Name)

    $trimmed = $Name.Trim()
    $isGmsa = $trimmed.EndsWith('$')
    if ($isGmsa) { $domain = $env:USERDOMAIN } else { $domain = $env:COMPUTERNAME }
    $sam = $trimmed
    if ($trimmed.Contains('\')) {
        $domain, $sam = $trimmed.Split('\', 2)
        if ($domain -eq '.') { $domain = $env:COMPUTERNAME }
    }
    $account = "$domain\$sam"
    try {
        $sid = (New-Object System.Security.Principal.NTAccount $account).Translate(
            [System.Security.Principal.SecurityIdentifier])
    }
    catch {
        throw "Das Konto '$account' wurde nicht gefunden. Schreibweise: 'FIRMA\svc-mailrouter', '.\name' für ein lokales Konto, 'FIRMA\gmsa-name`$' für ein gMSA."
    }
    if ($domain -eq $env:COMPUTERNAME) { $startName = ".\$sam" } else { $startName = $account }
    [pscustomobject]@{
        Account   = $account
        StartName = $startName
        Sid       = $sid
        IsGmsa    = $isGmsa
    }
}

function Set-MailRouterAcl {
    <#
    .SYNOPSIS
        Setzt eine feste, nicht geerbte ACL: SYSTEM und Administratoren Vollzugriff,
        das Dienstkonto mit den angegebenen Rechten, sonst niemand.
    .DESCRIPTION
        Idempotent: Die ACL wird jedes Mal vollständig neu gesetzt. Andere
        Einträge (z. B. geerbte Rechte für "Benutzer") werden entfernt.
    #>
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][string] $Path,
        [Parameter(Mandatory)][System.Security.Principal.SecurityIdentifier] $AccountSid,
        [Parameter(Mandatory)][System.Security.AccessControl.FileSystemRights] $AccountRights
    )
    $item = Get-Item -LiteralPath $Path -Force
    if ($item.PSIsContainer) {
        $acl = New-Object System.Security.AccessControl.DirectorySecurity
        $inherit = [System.Security.AccessControl.InheritanceFlags]'ContainerInherit, ObjectInherit'
    }
    else {
        $acl = New-Object System.Security.AccessControl.FileSecurity
        $inherit = [System.Security.AccessControl.InheritanceFlags]::None
    }
    $propagation = [System.Security.AccessControl.PropagationFlags]::None
    $allow = [System.Security.AccessControl.AccessControlType]::Allow
    $full = [System.Security.AccessControl.FileSystemRights]::FullControl

    $acl.SetAccessRuleProtection($true, $false)  # Vererbung aus, geerbte Einträge nicht übernehmen
    $acl.SetOwner($script:SidAdministrators)
    foreach ($rule in @(
            (New-Object System.Security.AccessControl.FileSystemAccessRule $script:SidSystem, $full, $inherit, $propagation, $allow),
            (New-Object System.Security.AccessControl.FileSystemAccessRule $script:SidAdministrators, $full, $inherit, $propagation, $allow),
            (New-Object System.Security.AccessControl.FileSystemAccessRule $AccountSid, $AccountRights, $inherit, $propagation, $allow)
        )) {
        $acl.AddAccessRule($rule)
    }
    Set-Acl -LiteralPath $Path -AclObject $acl
}

function ConvertTo-MailRouterSidValue {
    <#
    .SYNOPSIS
        Eintrag aus secedit (z. B. "*S-1-5-32-544" oder "FIRMA\konto") als SID-Text.
    .DESCRIPTION
        secedit /export schreibt Konten, die sich auflösen lassen, mit Namen statt
        mit SID. Für den Vergleich wird deshalb jeder Eintrag in eine SID übersetzt.
    #>
    [CmdletBinding()]
    [OutputType([string])]
    param([Parameter(Mandatory)][string] $Entry)
    if ($Entry.StartsWith('*')) { return $Entry.Substring(1) }
    try {
        return (New-Object System.Security.Principal.NTAccount $Entry).Translate(
            [System.Security.Principal.SecurityIdentifier]).Value
    }
    catch {
        return $Entry
    }
}

function Get-MailRouterServiceLogonEntry {
    <#
    .SYNOPSIS
        Einträge der lokalen Richtlinie "Anmelden als Dienst" (SeServiceLogonRight), wie secedit sie ausgibt.
    #>
    [CmdletBinding()]
    [OutputType([object[]])]
    param()
    $tmp = Join-Path ([System.IO.Path]::GetTempPath()) ('mailrouter-secedit-' + [guid]::NewGuid().ToString('N') + '.inf')
    try {
        & secedit.exe /export /cfg $tmp /areas USER_RIGHTS /quiet | Out-Null
        if ($LASTEXITCODE -ne 0) { throw "secedit /export ist fehlgeschlagen (Exit-Code $LASTEXITCODE)." }
        foreach ($line in (Get-Content -LiteralPath $tmp -Encoding Unicode)) {
            if ($line -match '^\s*SeServiceLogonRight\s*=\s*(.*)$') {
                return @($Matches[1].Split(',') | ForEach-Object { $_.Trim() } | Where-Object { $_ })
            }
        }
        return @()
    }
    finally {
        Remove-Item -LiteralPath $tmp -Force -ErrorAction SilentlyContinue
    }
}

function Test-MailRouterServiceLogonRight {
    <#
    .SYNOPSIS
        Prüft, ob die SID in der lokalen Richtlinie "Anmelden als Dienst" steht.
    #>
    [CmdletBinding()]
    [OutputType([bool])]
    param([Parameter(Mandatory)][System.Security.Principal.SecurityIdentifier] $Sid)
    $entries = @(Get-MailRouterServiceLogonEntry)
    return (@($entries | ForEach-Object { ConvertTo-MailRouterSidValue -Entry $_ }) -contains $Sid.Value)
}

function Grant-MailRouterServiceLogonRight {
    <#
    .SYNOPSIS
        Gibt dem Konto lokal das Recht "Anmelden als Dienst" (SeServiceLogonRight).
    .DESCRIPTION
        Nutzt secedit (lokale Sicherheitsrichtlinie). Ist das Recht schon
        vorhanden, wird nichts geändert (Rückgabe $false). Wird das Recht per
        Gruppenrichtlinie verwaltet, überschreibt die GPO die lokale Einstellung
        beim nächsten gpupdate; dann muss das Konto in der GPO ergänzt werden.
    #>
    [CmdletBinding()]
    [OutputType([bool])]
    param([Parameter(Mandatory)][System.Security.Principal.SecurityIdentifier] $Sid)

    $current = @(Get-MailRouterServiceLogonEntry)
    if (@($current | ForEach-Object { ConvertTo-MailRouterSidValue -Entry $_ }) -contains $Sid.Value) {
        return $false
    }
    $tmp = Join-Path ([System.IO.Path]::GetTempPath()) ('mailrouter-secedit-' + [guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $tmp | Out-Null
    try {
        $new = @($current + "*$($Sid.Value)") -join ','
        $inf = Join-Path $tmp 'import.inf'
        $db = Join-Path $tmp 'import.sdb'
        @(
            '[Unicode]'
            'Unicode=yes'
            '[Version]'
            'signature="$CHICAGO$"'
            'Revision=1'
            '[Privilege Rights]'
            "SeServiceLogonRight = $new"
        ) | Set-Content -LiteralPath $inf -Encoding Unicode
        & secedit.exe /configure /db $db /cfg $inf /areas USER_RIGHTS /quiet | Out-Null
        if ($LASTEXITCODE -ne 0) { throw "secedit /configure ist fehlgeschlagen (Exit-Code $LASTEXITCODE)." }
        return $true
    }
    finally {
        Remove-Item -LiteralPath $tmp -Recurse -Force -ErrorAction SilentlyContinue
    }
}

function Set-MailRouterSettingValue {
    <#
    .SYNOPSIS
        Ersetzt in einem JSON-Text den Wert einer Einstellung, ohne die Datei neu zu formatieren.
    .DESCRIPTION
        Der Name muss in der Datei genau einmal vorkommen (z. B.
        "CertificateThumbprint"). Value ist der fertige JSON-Wert: '"ABC"', 'true', '443'.
    #>
    [CmdletBinding()]
    [OutputType([string])]
    param(
        [Parameter(Mandatory)][string] $Text,
        [Parameter(Mandatory)][string] $Name,
        [Parameter(Mandatory)][string] $Value
    )
    $pattern = '("' + [regex]::Escape($Name) + '"\s*:\s*)("[^"]*"|true|false|-?\d+)'
    $found = [regex]::Matches($Text, $pattern)
    if ($found.Count -ne 1) {
        throw "Die Einstellung `"$Name`" steht $($found.Count)-mal in der Konfiguration (erwartet: einmal, im Abschnitt `"Web`"). Bitte von Hand eintragen."
    }
    # Werte sind Hex-Text, Zahlen oder true/false; ein "$" kommt darin nicht vor.
    return [regex]::Replace($Text, $pattern, ('${1}' + $Value))
}

function Get-MailRouterWebSetting {
    <#
    .SYNOPSIS
        Liest den Abschnitt "Web" aus der appsettings.json im Datenordner und leitet die Adresse der Oberfläche ab.
    #>
    [CmdletBinding()]
    [OutputType([pscustomobject])]
    param([Parameter(Mandatory)][string] $SettingsFile)

    $json = [IO.File]::ReadAllText($SettingsFile) | ConvertFrom-Json
    $thumbprint = ''
    $httpsPort = 443
    $allowHttp = $false
    $httpPort = 5080
    $web = $json.PSObject.Properties['Web']
    if ($web) {
        foreach ($p in $web.Value.PSObject.Properties) {
            switch ($p.Name) {
                'CertificateThumbprint' { $thumbprint = [string]$p.Value }
                'HttpsPort' { $httpsPort = [int]$p.Value }
                'AllowHttp' { $allowHttp = [bool]$p.Value }
                'HttpPort' { $httpPort = [int]$p.Value }
            }
        }
    }
    $thumbprint = ($thumbprint -replace '[^0-9A-Fa-f]', '').ToUpperInvariant()
    [pscustomobject]@{
        CertificateThumbprint = $thumbprint
        HttpsPort             = $httpsPort
        AllowHttp             = $allowHttp
        HttpPort              = $httpPort
    }
}

Export-ModuleMember -Function *-MailRouter*
