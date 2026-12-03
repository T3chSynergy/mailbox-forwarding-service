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

## Weboberfläche

Die Oberfläche läuft im Dienst selbst, standardmäßig auf Port 5080
(`"Urls": "http://*:5080"` in `appsettings.json`). Anmeldung per
Windows-Anmeldung (Kerberos, ersatzweise NTLM); Browser im Intranet melden sich
ohne Passwortabfrage an, wenn die Adresse in der Zone „Lokales Intranet“ liegt.

- **Firewall:** eingehend TCP 5080 (bzw. 443) auf dem Server freigeben.
- **Kerberos:** für den DNS-Namen, unter dem die Oberfläche erreichbar ist, einen
  SPN auf dem Dienstkonto eintragen, z. B.
  `setspn -S HTTP/mailrouter.example.org DOMAENE\svc-mailrouter$`. Ohne SPN
  fällt die Anmeldung auf NTLM zurück.
- **HTTPS (empfohlen):** Zertifikat aus dem Zertifikatsspeicher des Servers
  einbinden, statt `Urls`:

  ```json
  "Kestrel": {
    "Endpoints": {
      "Https": {
        "Url": "https://*:443",
        "Certificate": { "Subject": "mailrouter.example.org", "Store": "My", "Location": "LocalMachine" }
      }
    }
  }
  ```

  Das Dienstkonto braucht Leserechte auf den privaten Schlüssel des Zertifikats.
- **Administration:** wer Bereiche, AD-Gruppen und Postfächer verwalten darf,
  steht in `Web:AdminGroups` (AD-Gruppen im Format `DOMAENE\Gruppe`). Alle
  anderen Rechte vergibt die Administration in der Oberfläche: je Bereich
  AD-Gruppen mit der Rolle „Lesen“ oder „Regelverwaltung“.
- Die Schlüssel für den Sitzungsschutz liegen im Unterordner `keys`
  (per DPAPI verschlüsselt).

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
| `Mailboxes[]` | Nur für die **einmalige Übernahme** beim ersten Start (solange die Datenbank keine Postfächer hat). Danach werden Postfächer und Regeln in der Weboberfläche gepflegt. |
| `WorkerEnabled` | Abholung an (Standard). Aus = nur Weboberfläche |
| `Web:AdminGroups` | AD-Gruppen mit Zugriff auf die Administration |

Je Postfach (in der Oberfläche unter Administration bzw. Regeln, bei der
Übernahme aus `Mailboxes[]` gleichnamig):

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

Änderungen an Postfächern und Regeln in der Oberfläche werden ab dem nächsten
Durchlauf ohne Neustart übernommen. Änderungen an `Smtp` und `Ai` brauchen einen Neustart des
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

IMAP-Passwörter, die in der Oberfläche eingegeben werden, verschlüsselt der
Dienst selbst auf dieselbe Weise; sie werden nie wieder angezeigt.

## Erster Einsatz

1. In der Administration einen Bereich anlegen, die AD-Gruppen des Bereichs
   zuordnen und das Postfach anlegen (neue Postfächer starten im Testmodus).
2. Regeln anlegen und mit dem Regeltest an Beispieltexten prüfen.
3. Einige Tage laufen lassen und im Routing-Protokoll prüfen, ob die Regeln
   richtig greifen und die Konfidenzwerte passen.
4. Auf der Regelseite den Testmodus ausschalten. Mails, die im Testmodus ausgewertet wurden und
   noch im Postfach liegen, werden dann normal umgeleitet.

## Überwachung

- **Windows-Ereignisprotokoll** (Quelle „MailRouter“): Zusammenfassung je
  Durchlauf, Verbindungsfehler, ungültige Konfiguration.
- **Weboberfläche:** Übersicht je Postfach (letzter Durchlauf, Fehler, Anteil
  Auffangregel) und Routing-Protokoll mit den geprüften Regeln je Mail. Status:
  Umgeleitet, Auffangregel, Testmodus, Zurückgestellt (KI nicht erreichbar),
  Fehler (wird erneut versucht), Fehlgeschlagen, Schleife.
