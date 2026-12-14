# Betrieb und Einrichtung

Diese Anleitung beschreibt, wie der MailRouter auf einem Windows Server
eingerichtet wird: Voraussetzungen in Exchange, Installation in einzelnen
Schritten, Konfiguration, Abnahme und Fehlersuche.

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

## Überblick

| Ort | Inhalt | Rechte |
| --- | --- | --- |
| `C:\Program Files\MailRouter` | Programm. Wird bei jedem Update überschrieben. | Dienstkonto nur lesend (Standardrechte) |
| `C:\ProgramData\MailRouter` | `appsettings.json` (gilt auf dem Server), Datenbank `mailrouter.db`, Ordner `keys` (Sitzungsschutz) | nur SYSTEM, Administratoren und das Dienstkonto; keine Vererbung |

Die Installation besteht aus einzelnen Skripten unter `deploy/windows`. Jeder
Schritt lässt sich für sich ausführen, wiederholen und mit
`Test-MailRouter.ps1` prüfen:

| Schritt | Skript | Braucht |
| --- | --- | --- |
| 1 | `Install-MailRouterProgram.ps1`: Programm kopieren (auch für Updates) | veröffentlichtes Programm |
| 2 | `Initialize-MailRouterDataDir.ps1`: Datenordner, Rechte, `appsettings.json`, Ereignisquelle, Recht „Anmelden als Dienst“ | Name des Dienstkontos |
| 3 | `Set-MailRouterHttps.ps1`: Zertifikat für die Weboberfläche | Fingerabdruck des Zertifikats |
| 4 | `Register-MailRouterService.ps1`: Dienst einrichten und starten | Kennwort des Dienstkontos (nicht bei gMSA) |
| Abnahme | `Test-MailRouter.ps1`: prüft alles, ändert nichts | – |

Alle Skripte laufen in einer PowerShell „Als Administrator“ (Windows
PowerShell 5.1) und nutzen ohne Angabe die Ordner aus der Tabelle oben
(`-InstallDir`, `-DataDir`).

## Dienstkonto

Der Dienst läuft unter einem eigenen Konto ohne Adminrechte. Für den Anfang
reicht ein **normales Domänenkonto mit Kennwort** (z. B. `FIRMA\svc-mailrouter`,
Kennwort läuft nicht ab); später kann es ein gMSA werden
(`FIRMA\gmsa-mailrouter$`), siehe [Umstieg auf gMSA](#umstieg-auf-gmsa).

- Das Recht „Anmelden als Dienst“ vergibt Schritt 2 in der lokalen
  Sicherheitsrichtlinie. Wird es per Gruppenrichtlinie verwaltet, das Konto
  dort eintragen.
- Das Kennwort wird nur in Schritt 4 abgefragt und von Windows beim Dienst
  gespeichert. **Nach einem Kennwortwechsel** Schritt 4 erneut ausführen, sonst
  startet der Dienst beim nächsten Neustart nicht mehr (Fehler 1069).
- Für die IMAP-Anmeldung an Exchange (Vollzugriff auf die Quellpostfächer,
  siehe oben) kann dasselbe Konto dienen oder ein eigenes.

## Installation

Das Installationspaket kommt aus GitHub Actions: im Workflow „PR-Checks“ den
letzten erfolgreichen Lauf auf `main` öffnen und unten das Artefakt
`mailrouter-win-x64` herunterladen. Es wird nur gebaut, wenn die
Probe-Installation in der CI gelungen ist, und 14 Tage aufbewahrt; danach den
Workflow über „Run workflow“ neu starten. Das Paket enthält:

| Inhalt | Zweck |
| --- | --- |
| `publish` | Programm (eigenständig, ohne installiertes .NET lauffähig) |
| `deploy\windows` | Schritt-Skripte |
| `COMMIT.txt` | Git-Stand, aus dem das Paket gebaut wurde |

Ohne GitHub lässt sich dasselbe auf einem Build-Rechner mit .NET-SDK erzeugen:

```bash
dotnet publish src/MailRouter.Service -c Release -r win-x64 --self-contained -o publish
```

Das Paket auf dem Server entpacken, z. B. nach `C:\Temp\mailrouter-win-x64`.
Weil die Datei aus dem Internet stammt, sperrt Windows die Skripte; einmal
entsperren:

```powershell
Get-ChildItem C:\Temp\mailrouter-win-x64 -Recurse | Unblock-File
```

Dann in `deploy\windows`:

```powershell
# Schritt 1: Programm
.\Install-MailRouterProgram.ps1 -Source C:\Temp\mailrouter-win-x64\publish
.\Test-MailRouter.ps1 -Until A

# Schritt 2: Datenordner und Rechte
.\Initialize-MailRouterDataDir.ps1 -ServiceAccount 'FIRMA\svc-mailrouter'
#   jetzt C:\ProgramData\MailRouter\appsettings.json anpassen (siehe Konfiguration)

# Schritt 3: HTTPS
.\Set-MailRouterHttps.ps1 -ServiceAccount 'FIRMA\svc-mailrouter' -CertificateThumbprint '<Fingerabdruck>' -OpenFirewall
.\Test-MailRouter.ps1 -Until C

# Schritt 4: Dienst (fragt das Kennwort des Dienstkontos ab)
.\Register-MailRouterService.ps1 -ServiceAccount 'FIRMA\svc-mailrouter'

# Abnahme
.\Test-MailRouter.ps1
```

`Test-MailRouter.ps1` meldet je Punkt „OK“ oder „FEHLER“ mit einem Hinweis,
welcher Schritt fehlt. Mit `-Until A` bis `-Until G` endet die Prüfung nach dem
jeweiligen Abschnitt:

| Abschnitt | Prüft |
| --- | --- |
| A | Programm im Programmordner |
| B | Datenordner: Rechte ohne Vererbung, `appsettings.json` gültig, Zertifikat eingestellt und gültig |
| C | Ereignisquelle „MailRouter“ |
| D | Dienst: Konto, Recht „Anmelden als Dienst“, läuft |
| E | Datenbank liegt im Datenordner (nicht im Programmordner oder unter `C:\Windows\System32`) |
| F | Weboberfläche antwortet, weist ohne Anmeldung ab und lässt mit Windows-Anmeldung hinein |
| G | Keine Fehler des Dienstes im Ereignisprotokoll seit seinem letzten Start (höchstens die letzte Stunde) |

Die Datenbank wird beim ersten Start angelegt und bei Updates automatisch
migriert.

### Update

Neues Paket wie oben herunterladen, entpacken und entsperren, dann aus seinem
`deploy\windows`:

```powershell
.\Install-MailRouterProgram.ps1 -Source C:\Temp\mailrouter-win-x64\publish
.\Test-MailRouter.ps1
```

Das Skript stoppt den Dienst, kopiert das Programm und startet ihn wieder.
`appsettings.json`, Datenbank und Schlüssel im Datenordner bleiben unverändert.
Neue Einstellungen einer Version stehen in der Vorlage
`C:\Program Files\MailRouter\appsettings.json` und werden bei Bedarf von Hand in
die Datei im Datenordner übernommen; ohne Eintrag gilt die Vorgabe.

### Umstieg auf gMSA

1. gMSA im AD anlegen und für den Server freigeben.
2. Schritt 2 mit dem gMSA wiederholen (setzt die Rechte am Datenordner neu):
   `.\Initialize-MailRouterDataDir.ps1 -ServiceAccount 'FIRMA\gmsa-mailrouter$'`
3. Schritt 3 mit dem gMSA wiederholen (Leserecht auf den privaten Schlüssel).
4. Schritt 4 mit dem gMSA wiederholen (ohne Kennwort).
5. Den SPN für die Oberfläche auf das gMSA umtragen.

An den Postfächern ändert sich nichts: Die IMAP-Anmeldung braucht weiterhin ein
Konto mit Kennwort, weil sich ein gMSA per IMAP nicht anmelden kann.

Die verschlüsselten Zugangsdaten bleiben lesbar, weil sie an den Server
gebunden sind und nicht an das Konto (siehe [Zugangsdaten](#zugangsdaten)).

### Deinstallation

```powershell
Stop-Service MailRouter; sc.exe delete MailRouter
Remove-Item -Recurse 'C:\Program Files\MailRouter'
# Konfiguration und Datenbank nur löschen, wenn sie nicht mehr gebraucht werden:
# Remove-Item -Recurse C:\ProgramData\MailRouter
```

## Weboberfläche

Die Oberfläche läuft im Dienst selbst, **über HTTPS auf Port 443**. Anmeldung
per Windows-Anmeldung (Kerberos, ersatzweise NTLM); Browser im Intranet melden
sich ohne Passwortabfrage an, wenn die Adresse in der Zone „Lokales Intranet“
liegt.

- **Zertifikat:** Ein Zertifikat für den DNS-Namen der Oberfläche (z. B.
  `mailrouter.example.org`) mit privatem Schlüssel unter „Lokaler Computer →
  Eigene Zertifikate“ ablegen. `Set-MailRouterHttps.ps1` prüft es, gibt dem
  Dienstkonto Leserecht auf den privaten Schlüssel und trägt den Fingerabdruck
  in `appsettings.json` ein (`Web:CertificateThumbprint`, Port in
  `Web:HttpsPort`). **Nach einem Zertifikatswechsel** das Skript mit dem neuen
  Fingerabdruck ausführen und den Dienst neu starten.
- **Ohne Zertifikat startet der Dienst nicht**, weil in der Oberfläche
  Postfach-Kennwörter eingegeben werden. Nur für einen Testserver:
  `.\Set-MailRouterHttps.ps1 -ServiceAccount … -AllowHttp` (HTTP auf Port 5080).
- **Firewall:** `-OpenFirewall` legt die eingehende Regel „MailRouter
  Weboberfläche“ für den Port an.
- **Kerberos:** für den DNS-Namen, unter dem die Oberfläche erreichbar ist, einen
  SPN auf dem Dienstkonto eintragen, z. B.
  `setspn -S HTTP/mailrouter.example.org DOMAENE\svc-mailrouter`. Gibt es für den
  Namen gar keinen SPN, fällt die Anmeldung auf NTLM zurück. Gehört der Name
  aber schon einem anderen Konto, scheitert sie (siehe nächster Abschnitt).

### Server, auf dem schon ein IIS läuft

- **Port:** Kestrel und IIS können sich Port 443 nicht teilen. MailRouter
  bekommt einen eigenen Port, z. B.
  `.\Set-MailRouterHttps.ps1 … -Port 8443 -OpenFirewall`; die Oberfläche ist
  dann unter `https://<name>:8443` erreichbar.
- **Zertifikat:** Das Zertifikat des IIS lässt sich mitnutzen, wenn der Name, unter
  dem MailRouter aufgerufen wird, darin steht. Wird es im IIS erneuert, bekommt
  MailRouter das nicht mit: `Set-MailRouterHttps.ps1` mit dem neuen
  Fingerabdruck ausführen.
- **Nicht den Rechnernamen des Servers verwenden.** Für den Rechnernamen stellt
  die Domäne Kerberos-Tickets für das Computerkonto aus, mit dem auch der IIS
  arbeitet. Das Dienstkonto von MailRouter kann sie nicht lesen; die Anmeldung
  scheitert, auch wenn das Kennwort von Hand eingegeben wird. Ein SPN
  `HTTP/<rechnername>` auf dem Dienstkonto würde dafür die Windows-Anmeldung des
  IIS stören. Stattdessen:
  1. im DNS einen **A-Eintrag** (kein CNAME) für MailRouter anlegen, z. B.
     `mailrouter.example.org`, auf die IP des Servers,
  2. `setspn -S HTTP/mailrouter.example.org DOMAENE\svc-mailrouter`,
  3. ein Zertifikat mit diesem Namen einspielen und `Set-MailRouterHttps.ps1`
     mit seinem Fingerabdruck ausführen, Dienst neu starten.

  Bis dahin funktioniert auf dem Server selbst `https://localhost:<port>`
  (Anmeldung per NTLM, mit Zertifikatswarnung).
- **Administration:** wer Bereiche, AD-Gruppen und Postfächer verwalten darf,
  steht in `Web:AdminGroups` (AD-Gruppen im Format `DOMAENE\Gruppe`). Alle
  anderen Rechte vergibt die Administration in der Oberfläche: je Bereich
  AD-Gruppen mit der Rolle „Lesen“ oder „Regelverwaltung“.
- Die Oberfläche lässt sich nicht in fremde Seiten einbetten
  (`X-Frame-Options: DENY`, `frame-ancestors 'none'`).
- Die Schlüssel für den Sitzungsschutz liegen im Datenordner unter `keys`
  (per DPAPI verschlüsselt).

## Konfiguration (`appsettings.json`)

Es gilt die Datei im Datenordner, `C:\ProgramData\MailRouter\appsettings.json`.
Sie ersetzt die Vorlage im Programmordner vollständig; das Dienstkonto darf sie
nur lesen. Der Datenordner selbst steht in der Kommandozeile des Dienstes
(`--DataDirectory`, gesetzt von Schritt 4).

| Einstellung | Bedeutung |
| --- | --- |
| `PollInterval` | Abrufintervall, Standard 5 Minuten |
| `MaxAttempts` | Fehlversuche beim Umleiten, danach bleibt die Mail liegen (Standard 5) |
| `LogRetentionDays` | Aufbewahrung des Routing-Protokolls (Standard 7 Tage) |
| `AllowedTargetDomains` | Domains, an die umgeleitet werden darf |
| `Smtp` | Exchange-Empfangsconnector für das Umleiten. `Smtp:Host` leer = noch kein Connector; dann arbeiten nur Testmodus und Simulation |
| `Ai.Enabled` | Globaler KI-Schalter |
| `Ai.Endpoint`, `Ai.Model` | Open WebUI: `https://<server>/api/chat/completions` und Modell-ID |
| `Ai.UseProxy` | `true` (Vorgabe): Proxy aus den Windows-Interneteinstellungen des Dienstkontos. `false`: Open WebUI direkt ansprechen, wenn der Proxy die interne Adresse nicht erreicht |
| `Mailboxes[]` | Nur für die **einmalige Übernahme** beim ersten Start (solange die Datenbank keine Postfächer hat). Danach werden Postfächer und Regeln in der Weboberfläche gepflegt. |
| `WorkerEnabled` | Abholung an (Standard). Aus = nur Weboberfläche |
| `Web:AdminGroups` | AD-Gruppen mit Zugriff auf die Administration |
| `Web:CertificateThumbprint`, `Web:HttpsPort` | Zertifikat und Port der Oberfläche (setzt `Set-MailRouterHttps.ps1`) |
| `Web:AllowHttp` | Nur Testserver: HTTP auf Port 5080 ohne Zertifikat |
| `ConnectionStrings:MailRouter` | Datenbankdatei; ein Name ohne Pfad liegt im Datenordner |

Je Postfach (in der Oberfläche unter Administration bzw. Regeln, bei der
Übernahme aus `Mailboxes[]` gleichnamig):

| Einstellung | Bedeutung |
| --- | --- |
| `Enabled` | Postfach wird abgefragt |
| `DryRun` | Testmodus: nur auswerten und protokollieren, nichts umleiten, verschieben oder löschen |
| `Simulation` | Simulation: nicht versenden, sondern im Postfach in Ordner je Regel verschieben (siehe unten). Ist zugleich `DryRun` gesetzt, gilt der Testmodus |
| `AiEnabled` | KI-Regeln aktiv (aus = nur normale Regeln) |
| `RulesEnabled` | Regelbasis aktiv (aus = alles an die Auffangadresse) |
| `CatchAllAddress` | Ziel der Auffangregel |
| `Imap.DeleteMode` | `MoveToDeletedItems` (Standard) oder `Permanent` |
| `Imap.DeletedItemsFolder` | Ordnername, falls der Server keinen Papierkorb meldet; deutsches Exchange: „Gelöschte Elemente“ |
| `Imap.SimulationFolder` | Ordner der Simulation auf oberster Ebene des Postfachs (Standard „Simulation“) |
| `Rules[]` | Regelbasis, siehe [architektur.md](architektur.md#regeln) |

Änderungen an Postfächern und Regeln in der Oberfläche werden ab dem nächsten
Durchlauf ohne Neustart übernommen. Änderungen an `Smtp` und `Ai` brauchen einen Neustart des
Dienstes. Ungültige Postfächer bzw. Regeln werden übersprungen und im
Ereignisprotokoll gemeldet.

## Betriebsarten je Postfach

Jedes Postfach hat eine Betriebsart. Sie wird in der Administration am
Postfach oder auf der Regelseite umgestellt und gilt ab dem nächsten Durchlauf.

| Betriebsart | Was geschieht mit einer Mail | Braucht SMTP |
| --- | --- | --- |
| Testmodus | Regeln prüfen und protokollieren; die Mail bleibt unverändert im Posteingang. Jede Mail wird nur einmal bewertet; „Testmodus neu starten“ auf der Regelseite bewertet beim nächsten Durchlauf alle Mails im Posteingang neu (bereits umgeleitete ausgenommen) | nein |
| Simulation | Regeln prüfen, protokollieren und die Mail im Postfach in einen Ordner je Regel und Ziel verschieben; nichts wird versendet | nein |
| Umleiten | Per SMTP an die Ziele umleiten, Original löschen | ja |

### Simulation ohne Exchange-Connector

Solange es den Empfangsconnector für den Versand noch nicht gibt, bleibt
`Smtp:Host` leer. Der Dienst startet trotzdem und verarbeitet Postfächer im
Testmodus und in der Simulation. „Umleiten“ lässt sich in der Oberfläche dann
nicht einstellen; ein Postfach, das schon auf „Umleiten“ steht, wird
übersprungen und meldet „Umleiten braucht einen SMTP-Server“, statt Mails nach
mehreren Fehlversuchen aufzugeben.

In der Simulation legt der Dienst die Ordner selbst an:

```text
Simulation
├── <Name der Regel>
│   └── <Zieladresse>            (bei mehreren Zielen mit Komma getrennt)
└── Auffangregel
    └── <Auffangadresse>
```

- Der Ordner „Simulation“ liegt auf oberster Ebene des Postfachs, neben dem
  Posteingang. Der Name ist je Postfach einstellbar.
- Zeichen, die in Ordnernamen nicht gehen (vor allem das Trennzeichen des
  Servers, bei Exchange `/`), werden durch `_` ersetzt.
- Das Dienstkonto braucht dafür nur die Rechte, die es für die Abholung ohnehin
  hat (Vollzugriff auf das Postfach).
- Im Routing-Protokoll stehen diese Mails mit Status „Simuliert“ bzw.
  „Simuliert (Auffangregel)“, mit Regel, Zielen und KI-Antwort wie im
  Echtbetrieb.
- Klappt das Verschieben nicht, wird es wie eine Umleitung wiederholt und nach
  `MaxAttempts` Fehlversuchen aufgegeben.

**Umstieg auf Umleiten:** `Smtp` eintragen, Dienst neu starten, Betriebsart
umstellen. Mails in den Simulationsordnern bleiben dort liegen und werden
nicht nachträglich versendet. Sollen einzelne doch zugestellt werden, in Outlook
zurück in den Posteingang ziehen; der Dienst verarbeitet sie dann beim nächsten
Durchlauf nach den aktuellen Regeln.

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

Die Verschlüsselung ist an den **Server** gebunden, nicht an das Dienstkonto:
Die Werte sind auf einem anderen Rechner wertlos, auf diesem Server aber für
jeden Prozess entschlüsselbar, der die Dateien lesen kann. Deshalb liegen
`appsettings.json` und die Datenbank im Datenordner, den außer SYSTEM,
Administratoren und dem Dienstkonto niemand lesen darf. Ein Wechsel des
Dienstkontos oder seines Kennworts macht die Werte nicht unlesbar.

## Datensicherung

In die Sicherung gehört der Datenordner `C:\ProgramData\MailRouter`
(`appsettings.json`, `mailrouter.db`, `keys`). Wird der Server neu aufgesetzt,
lassen sich die verschlüsselten Zugangsdaten nicht mehr lesen: IMAP-Passwörter
in der Oberfläche neu eingeben, `ApiKeyProtected` und `PasswordProtected` mit
`protect` neu erzeugen.

## Erster Einsatz

1. In der Administration mit **„KI-Verbindung testen“** prüfen, ob Open WebUI
   antwortet. Das Ergebnis nennt Endpunkt, Modell, ob über den Proxy verbunden
   wurde, und bei Fehlern einen Hinweis (Schlüssel, Adresse, Proxy, Zertifikat).
2. Einen Bereich anlegen, die AD-Gruppen des Bereichs zuordnen und das Postfach
   anlegen (neue Postfächer starten im Testmodus). Vor dem Speichern mit
   **„IMAP-Verbindung testen“** prüfen: Verbindung, Anmeldung, Ordner und Anzahl
   der Mails, je nach Betriebsart auch Papierkorb bzw. Simulationsordner. Im
   Postfach wird dabei nichts verändert; ohne neues Passwort gilt das
   gespeicherte.
3. Regeln anlegen und mit dem Regeltest an Beispieltexten prüfen.
4. Einige Tage laufen lassen und im Routing-Protokoll prüfen, ob die Regeln
   richtig greifen und die Konfidenzwerte passen.
5. Optional auf „Simulation“ stellen: Die Mails werden dann in Ordner je Regel
   und Ziel verschoben, sodass der Bereich die Verteilung in Outlook ansehen
   kann. Das geht auch ohne Exchange-Connector.
6. Auf der Regelseite die Betriebsart auf „Umleiten“ stellen. Mails, die im
   Testmodus ausgewertet wurden und noch im Posteingang liegen, werden dann
   normal umgeleitet.

## Überwachung

- **Windows-Ereignisprotokoll** (Quelle „MailRouter“): Zusammenfassung je
  Durchlauf, Verbindungsfehler, ungültige Konfiguration.
- **Weboberfläche:** Übersicht je Postfach (letzter Durchlauf, Fehler, Anteil
  Auffangregel) und Routing-Protokoll mit den geprüften Regeln je Mail. Status:
  Umgeleitet, Auffangregel, Testmodus, Simuliert, Zurückgestellt (KI nicht erreichbar),
  Fehler (wird erneut versucht), Fehlgeschlagen, Schleife.

## Fehlersuche

Erster Schritt ist immer `.\Test-MailRouter.ps1`; es nennt den Abschnitt, der
nicht stimmt. Meldungen des Dienstes stehen im Ereignisprotokoll „Anwendung“
(Quelle „MailRouter“, Startfehler unter „.NET Runtime“).

| Anzeichen | Ursache und Abhilfe |
| --- | --- |
| Dienst startet nicht, Meldung „kein Zertifikat eingestellt“ | Schritt 3 fehlt: `Set-MailRouterHttps.ps1` |
| Dienst startet nicht, Fehler 1069 „Anmeldung fehlgeschlagen“ | Kennwort des Dienstkontos falsch oder geändert, oder das Recht „Anmelden als Dienst“ fehlt (GPO): Schritt 4 bzw. Schritt 2 erneut ausführen |
| „Zum Zertifikat … fehlt der private Schlüssel“ | Das Dienstkonto darf den privaten Schlüssel nicht lesen: Schritt 3 erneut ausführen |
| Dienst startet nicht nach einer Änderung an `appsettings.json` (Fehler 1053) | JSON fehlerhaft (Komma, Anführungszeichen) oder beim Bearbeiten `CertificateThumbprint` bzw. `HttpsPort` überschrieben; `Test-MailRouter.ps1 -Until B` prüft beides, `Set-MailRouterHttps.ps1` setzt die Werte neu |
| Seiten mit Regeln oder der Administration zeigen einen Fehler, `Test-MailRouter.ps1` meldet „Ai:ApiKeyProtected lässt sich nicht entschlüsseln“ | Bei `ApiKeyProtected` steht der Schlüssel im Klartext oder ein Wert von einem anderen Server. Auf diesem Server `MailRouter.Service.exe protect "<Schlüssel>"` ausführen und die Ausgabe eintragen |
| Browser fragt nach Benutzername und Kennwort | Adresse liegt nicht in der Zone „Lokales Intranet“, oder der SPN fehlt |
| Anmeldung scheitert über den Servernamen, über `localhost` klappt sie | Der Name gehört in Kerberos einem anderen Konto (meist dem Computerkonto, z. B. wegen IIS); im Systemprotokoll Ereignis 4 von Security-Kerberos. Eigenen Namen mit SPN einrichten, siehe [Server mit IIS](#server-auf-dem-schon-ein-iis-läuft) |
| Angemeldet, aber keine Postfächer sichtbar | Die Person ist in keiner zugeordneten AD-Gruppe; eine neue Gruppenmitgliedschaft wirkt erst nach erneuter Windows-Anmeldung |
| Browser warnt vor dem Zertifikat | Name in der Adresse steht nicht im Zertifikat, oder die Arbeitsplätze vertrauen der ausstellenden Stelle nicht |
| Postfach „Konfiguration ungültig“ in der Übersicht | Ziel außerhalb von `AllowedTargetDomains` oder unvollständige Regel; Text steht in der Übersicht und im Ereignisprotokoll |

## Probe-Installation in CI

Der Job „Windows (Probe-Installation)“ führt bei jedem Pull Request alle
Schritte auf einem Windows-Runner aus: lokales Dienstkonto ohne Adminrechte,
selbst signiertes Zertifikat, echter Dienst, `Test-MailRouter.ps1` nach jedem
Schritt, danach ein Update. Er prüft auch, dass der Dienst ohne Zertifikat
nicht startet und dass die Datenbank im Datenordner landet. Nicht abgedeckt
sind AD-Gruppen, Kerberos, gMSA und Exchange; das bleibt für die Abnahme auf
dem Server.
