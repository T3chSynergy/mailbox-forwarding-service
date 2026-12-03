# Architektur und Umsetzungsplan

> **Status:** Vorschlag zur Abstimmung. Nichts davon ist festgelegt, bevor die
> [offenen Fragen](#offene-fragen) geklärt sind.

## Ziel

Ein Windows-Dienst holt E-Mails per IMAP aus einem oder mehreren
**Quellpostfächern** (Funktionspostfächern) ab und leitet sie anhand von
**Regeln** an zuständige Funktionspostfächer oder Personen weiter. Über eine
**Weboberfläche** verwalten die einzelnen **Bereiche** die Regeln für *ihre*
Postfächer selbst und sehen im **Routing-Protokoll**, wie jede Mail geroutet
wurde.

## Technologie (Vorschlag)

| Baustein | Vorschlag | Begründung |
| --- | --- | --- |
| Sprache / Laufzeit | **C# / .NET 10 (LTS)** | Windows-Dienst, Windows-Anmeldung (Kerberos/NTLM) und AD-Gruppen sind in .NET eingebaut. |
| IMAP / SMTP | **MailKit** | Ausgereifteste .NET-Bibliothek für IMAP, SMTP und OAuth2 (falls Exchange Online). |
| Weboberfläche | **ASP.NET Core mit Blazor Server** | Eine Codebasis, keine separate JavaScript-Toolchain, gut für Formulare und Tabellen. |
| Anmeldung | **Windows-Anmeldung (Negotiate)** + AD-Gruppen | Kein eigenes Passwort, Single Sign-on im Intranet. Alternativ Entra ID (OIDC). |
| Datenbank | **SQL Server** (Produktiv), **SQLite** (Entwicklung/Test) | Über Entity Framework Core austauschbar. |
| Tests | xUnit, für IMAP/SMTP ein Test-Mailserver im Container (z. B. GreenMail) | Regel-Engine und Abholung lassen sich ohne echtes Exchange testen. |

Alternative wäre Python (FastAPI + imapclient, Dienst über NSSM). Das geht, aber
Windows-Dienst und Windows-Anmeldung müssten dann nachgebaut werden.

## Überblick

```text
                 ┌──────────────────── MailRouter (Windows-Dienst) ────────────────────┐
Quellpostfächer  │  Abholung (IMAP)  ──►  Regel-Engine  ──►  Zustellung (SMTP)          │  Ziel-Postfächer
 (IMAP)     ──►  │        │                    │                    │                   │  ──►  / Personen
                 │        └──── Verschieben nach "Verarbeitet" / "Fehler" ◄──┘           │
                 │                             │                                          │
                 │                     Routing-Protokoll                                  │
                 │                             ▼                                          │
                 │   Weboberfläche  ◄──►   Datenbank (Regeln, Postfächer, Protokoll)      │
                 └───────────────────────────────────────────────────────────────────────┘
                          ▲
                 Mitarbeitende der Bereiche (Windows-Anmeldung, AD-Gruppen)
```

Abholung und Weboberfläche laufen zunächst in **einem** Dienst (einfacher
Betrieb). Der Code ist so geschnitten, dass sich beides später in zwei Dienste
trennen lässt (z. B. Weboberfläche im IIS), ohne die Logik zu ändern.

### Projektstruktur

```text
src/
  MailRouter.Core/            Fachmodell und Regel-Engine (keine Abhängigkeit zu IMAP, DB, Web)
  MailRouter.Infrastructure/  EF Core, IMAP-Abholung, SMTP-Zustellung, Zugangsdaten
  MailRouter.Service/         Host: Windows-Dienst mit Hintergrund-Worker und Weboberfläche
tests/
  MailRouter.Core.Tests/
  MailRouter.Infrastructure.Tests/
deploy/
  Install-MailRouter.ps1      Dienst einrichten/aktualisieren
```

## Fachmodell

| Begriff | Bedeutung |
| --- | --- |
| **Bereich** | Organisationseinheit (z. B. Vertrieb, Personal). Ist einer oder mehreren AD-Gruppen zugeordnet. |
| **Quellpostfach** | Postfach, das abgeholt wird: Server, Konto, Ordner, Abrufintervall, gehört genau einem Bereich. |
| **Regel** | Gehört zu einem Quellpostfach. Hat eine Reihenfolge, Bedingungen und Aktionen. |
| **Bedingung** | z. B. Absender, Absender-Domain, Empfänger (An/Cc), Betreff, Text, Header, Anhang vorhanden; jeweils „enthält“, „ist gleich“, „beginnt mit“ oder regulärer Ausdruck. Mehrere Bedingungen mit UND bzw. ODER. |
| **Aktion** | Weiterleiten an eine oder mehrere Adressen; optional „weitere Regeln nicht mehr prüfen“. |
| **Standardregel** | Greift, wenn keine andere Regel passt (z. B. an die Teamleitung oder liegen lassen). |
| **Routing-Eintrag** | Protokoll je Mail: Zeitpunkt, Quellpostfach, Message-ID, Absender, Betreff, getroffene Regel, Ziele, Status, Fehlermeldung. |
| **Änderungsprotokoll** | Wer hat wann welche Regel angelegt, geändert, gelöscht. |

## Ablauf der Weiterleitung

1. Für jedes aktive Quellpostfach in festem Intervall (oder per IMAP IDLE) neue
   Mails im Eingangsordner lesen.
2. **Doppelte Verarbeitung verhindern:** Mail über Message-ID und IMAP-UID in der
   Datenbank vormerken, bevor weitergeleitet wird.
3. **Schleifenschutz:** Mails mit eigenem Kennzeichnungs-Header
   (`X-MailRouter-Hop`), Abwesenheitsnotizen und Unzustellbarkeitsberichte
   (`Auto-Submitted`, `Return-Path: <>`) werden nicht weitergeleitet. Ziele dürfen
   keine Quellpostfächer sein.
4. Regeln des Postfachs der Reihe nach auswerten.
5. Mail per SMTP an die Ziele senden (Methode siehe offene Fragen).
6. Original in den Ordner **„Verarbeitet“** verschieben, bei Fehlern in
   **„Fehler“** (mit Wiederholversuchen bei vorübergehenden Fehlern).
7. Routing-Eintrag schreiben.

**Testmodus je Postfach:** Regeln werden ausgewertet und protokolliert, aber
nichts versendet oder verschoben. So können Bereiche neue Regeln gefahrlos
ausprobieren. Zusätzlich gibt es in der Oberfläche einen **Regeltest**, der eine
Beispielmail (Absender, Betreff, Text) gegen die Regeln prüft.

## Weboberfläche und Berechtigungen

| Rolle | Darf |
| --- | --- |
| **Administration** | Bereiche und Quellpostfächer anlegen, Zugangsdaten hinterlegen, alles sehen. |
| **Regelverwaltung (je Bereich)** | Regeln der Postfächer des eigenen Bereichs anlegen, ändern, sortieren, testen; Protokoll des eigenen Bereichs sehen. |
| **Lesen (je Bereich)** | Routing-Protokoll des eigenen Bereichs sehen. |

Rollen werden über AD-Gruppen vergeben, die Zuordnung „AD-Gruppe → Bereich und
Rolle“ pflegt die Administration in der Oberfläche. Jede Datenabfrage ist
serverseitig auf die Bereiche der angemeldeten Person beschränkt.

Seiten:

- **Übersicht:** Postfächer des eigenen Bereichs, Status der letzten Abholung, Fehler.
- **Regeln:** Liste je Postfach mit Reihenfolge (Drag & Drop), Editor, Regeltest.
- **Routing-Protokoll:** Filter nach Zeitraum, Postfach, Absender, Betreff, Regel, Status.
- **Administration:** Bereiche, AD-Gruppen, Quellpostfächer, Systemstatus.

## Betrieb und Sicherheit

- Läuft als **Windows-Dienst** unter einem eigenen Dienstkonto.
- **Zugangsdaten der Postfächer** liegen nicht im Repository und nicht im
  Klartext in der Datenbank (Verschlüsselung per Windows DPAPI oder Windows
  Credential Manager; bei Exchange Online OAuth2 mit App-Registrierung).
- Das Routing-Protokoll speichert **Metadaten** (Absender, Betreff, Ziele), aber
  **keine Mailinhalte**. Aufbewahrungsdauer ist einstellbar (Vorschlag: 90 Tage)
  und wird automatisch bereinigt (Datenschutz).
- Logs ohne Zugangsdaten und ohne Mailinhalte.

## Umsetzungsplan

| Phase | Inhalt | Ergebnis |
| --- | --- | --- |
| 0 | Repository auf das neue Projekt umstellen, .NET-Lösung anlegen, Build/Tests in CI | Leeres, prüfbares Grundgerüst |
| 1 | Fachmodell, Regel-Engine, Unit-Tests | Regeln lassen sich gegen Beispielmails auswerten |
| 2 | IMAP-Abholung, SMTP-Zustellung, Schleifenschutz, Routing-Protokoll, Testmodus; Integrationstests gegen Test-Mailserver | Dienst leitet für ein per Konfiguration eingetragenes Postfach weiter |
| 3 | Weboberfläche: Anmeldung, Bereiche/Rollen, Regel-Editor, Regeltest, Routing-Protokoll | Bereiche verwalten ihre Regeln selbst |
| 4 | Administration: Postfächer und Zugangsdaten in der Oberfläche, Änderungsprotokoll, Aufbewahrung | Betrieb ohne Konfigurationsdateien |
| 5 | Installationsskript, Betriebsdoku, Pilot mit einem Postfach im Testmodus | Produktiver Einsatz |

## Offene Fragen

1. **Mailserver:** Exchange On-Premises, Exchange Online (Microsoft 365) oder ein
   anderer IMAP-Server? Bei Exchange Online geht IMAP nur noch mit OAuth2; dann
   wäre auch die Microsoft Graph API statt IMAP eine Option.
2. **Weiterleitungsart:**
   - *Umleiten* (Original bleibt erhalten, Antworten gehen direkt an den
     ursprünglichen Absender),
   - *Weiterleiten als Anhang* (Absender ist das Funktionspostfach) oder
   - *Weiterleiten im Text* (klassisches „WG:“)?
3. **Was passiert mit dem Original** im Quellpostfach: in „Verarbeitet“
   verschieben, als gelesen markieren oder löschen?
4. **Mehrere Treffer:** Nur die erste passende Regel (wie Outlook-Regeln mit
   „keine weiteren Regeln“) oder an alle passenden Ziele?
5. **Keine Regel passt:** Liegen lassen, an eine Standardadresse oder in einen
   Ordner „Nicht zugeordnet“?
6. **Anmeldung an der Weboberfläche:** Windows-Anmeldung im Intranet (AD) oder
   Entra ID / Microsoft-365-Konto? Gibt es schon AD-Gruppen je Bereich?
7. **Datenbank:** Steht ein SQL Server zur Verfügung, oder soll es zunächst
   SQLite (eine Datei, kein Server) sein?
8. **Regelkriterien:** Reichen Absender, Empfänger, Betreff, Text, Header und
   Anhang? Braucht es Zeitfenster (z. B. Vertretung, Wochenende) oder
   Verteilung im Wechsel (Round-Robin)?
9. **Mengengerüst:** Wie viele Quellpostfächer und Mails pro Tag ungefähr? Wie
   schnell muss weitergeleitet werden (Minuten oder Sekunden)?
10. **Aufbewahrung des Protokolls:** Wie lange dürfen bzw. sollen Absender und
    Betreff gespeichert werden? Muss der Datenschutz eingebunden werden?
11. **Stack:** Passt C#/.NET, oder gibt es eine Vorgabe (z. B. Python wie bei
    anderen Projekten)?
