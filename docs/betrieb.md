# Betrieb und Einrichtung

Diese Anleitung beschreibt, wie der MailRouter auf einem Windows Server
eingerichtet wird. Postfächer und Regeln stehen vorerst in `appsettings.json`;
mit der Weboberfläche wandern sie in die Datenbank.

## Voraussetzungen in Exchange (On-Premises)

1. **IMAP4 aktivieren** (Dienste „Microsoft Exchange IMAP4“ und „IMAP4 Backend“
   auf automatisch und gestartet). Verbindung per TLS auf Port 993.
2. **Dienstkonto** anlegen, z. B. `svc-mailrouter`, und ihm **Vollzugriff** auf
   jedes Quellpostfach geben:

   ```powershell
   Add-MailboxPermission -Identity antraege@example.org -User svc-mailrouter -AccessRights FullAccess -AutoMapping $false
   ```

   Die IMAP-Anmeldung lautet dann `DOMAENE\svc-mailrouter\antraege` (Konto
   plus Alias des Funktionspostfachs).
3. **Empfangsconnector für das Umleiten.** Der Dienst sendet die Originalmail
   mit dem ursprünglichen Absender weiter. Das braucht einen eigenen
   Empfangsconnector, der nur die IP des MailRouter-Servers annimmt und fremde
   Absender erlaubt:

   ```powershell
   New-ReceiveConnector -Name "MailRouter" -TransportRole FrontendTransport -Custom `
     -Bindings 0.0.0.0:25 -RemoteIPRanges 10.0.0.50 -PermissionGroups AnonymousUsers
   Get-ReceiveConnector "MailRouter" | Add-ADPermission -User "NT AUTHORITY\ANONYMOUS LOGON" `
     -ExtendedRights "ms-Exch-SMTP-Accept-Any-Sender","ms-Exch-SMTP-Accept-Authoritative-Domain-Sender"
   ```

   IP, Name und Server sind Beispiele. Alternativ mit Anmeldung über das
   Dienstkonto (`Smtp:Username`), dann braucht das Konto die Rechte.

## Installation

Auf dem Build-Rechner veröffentlichen:

```bash
dotnet publish src/MailRouter.Service -c Release -r win-x64 --self-contained -o publish
```

Den Ordner `publish` und `deploy/Install-MailRouter.ps1` auf den Server
kopieren und als Administrator ausführen:

```powershell
.\Install-MailRouter.ps1 -Source .\publish -ServiceAccount "DOMAENE\svc-mailrouter$"
```

Das Skript installiert nach `C:\Program Files\MailRouter`, richtet den Dienst
„MailRouter“ mit automatischem Neustart ein und behält bei Updates eine
vorhandene `appsettings.json` und die Datenbank. Die Datenbank (`mailrouter.db`)
wird beim ersten Start angelegt und bei Updates automatisch migriert.

## Konfiguration (`appsettings.json`)

| Einstellung | Bedeutung |
| --- | --- |
| `PollInterval` | Abrufintervall, Standard 5 Minuten |
| `MaxAttempts` | Fehlversuche beim Umleiten, danach bleibt die Mail liegen (Standard 5) |
| `LogRetentionDays` | Aufbewahrung des Routing-Protokolls (Standard 7 Tage) |
| `AllowedTargetDomains` | Domains, an die umgeleitet werden darf |
| `Smtp` | Exchange-Empfangsconnector für das Umleiten |
| `Ai.Enabled` | Globaler KI-Schalter |
| `Ai.Endpoint`, `Ai.Model` | Open WebUI: `https://<server>/api/chat/completions` und Modell-ID |
| `Mailboxes[]` | Quellpostfächer mit IMAP-Zugang, Auffangadresse, Schaltern und Regeln |

Je Postfach:

| Einstellung | Bedeutung |
| --- | --- |
| `Enabled` | Postfach wird abgefragt |
| `DryRun` | Testmodus: nur auswerten und protokollieren, nichts umleiten oder löschen |
| `AiEnabled` | KI-Regeln aktiv (aus = nur normale Regeln) |
| `RulesEnabled` | Regelbasis aktiv (aus = alles an die Auffangadresse) |
| `CatchAllAddress` | Ziel der Auffangregel |
| `Imap.DeleteMode` | `MoveToDeletedItems` (Standard) oder `Permanent` |
| `Imap.DeletedItemsFolder` | Ordnername, falls der Server keinen Papierkorb meldet; deutsches Exchange: „Gelöschte Elemente“ |
| `Rules[]` | Regelbasis, siehe [architektur.md](architektur.md#regeln) |

Änderungen an Postfächern und Regeln werden ab dem nächsten Durchlauf ohne
Neustart übernommen. Änderungen an `Smtp` und `Ai` brauchen einen Neustart des
Dienstes. Ungültige Postfächer bzw. Regeln werden übersprungen und im
Ereignisprotokoll gemeldet.

## Zugangsdaten

Passwörter und den Open-WebUI-Schlüssel **auf dem Zielserver** verschlüsseln
(DPAPI, nur auf diesem Server entschlüsselbar):

```powershell
& "C:\Program Files\MailRouter\MailRouter.Service.exe" protect "Passwort"
```

Das Ergebnis bei `PasswordProtected` bzw. `ApiKeyProtected` eintragen. Der
Klartext-Wert (`Password`, `ApiKey`) ist nur für Tests gedacht.

## Erster Einsatz

1. Postfach mit `"DryRun": true` und `"Enabled": true` eintragen.
2. Einige Tage laufen lassen und im Routing-Protokoll prüfen, ob die Regeln
   richtig greifen und die Konfidenzwerte passen.
3. `DryRun` auf `false` setzen. Mails, die im Testmodus ausgewertet wurden und
   noch im Postfach liegen, werden dann normal umgeleitet.

## Überwachung

- **Windows-Ereignisprotokoll** (Quelle „MailRouter“): Zusammenfassung je
  Durchlauf, Verbindungsfehler, ungültige Konfiguration.
- **Routing-Protokoll** in `mailrouter.db` (Tabelle `RoutingLog`), bis die
  Weboberfläche fertig ist z. B. mit „DB Browser for SQLite“ einsehbar. Status:
  `Redirected`, `RedirectedCatchAll`, `DryRun`, `Deferred` (KI nicht
  erreichbar), `Error` (wird erneut versucht), `Failed`, `LoopDetected`.
