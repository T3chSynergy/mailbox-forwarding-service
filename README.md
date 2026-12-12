# mailbox-forwarding-service

Windows-Dienst, der E-Mails per IMAP aus einem oder mehreren
Funktionspostfächern abholt und anhand von Regeln an die zuständigen
Funktionspostfächer oder Personen weiterleitet. Über eine Weboberfläche verwalten
die Bereiche die Regeln für ihre Postfächer selbst und sehen, wie jede Mail
geroutet wurde.

> **Status:** Bereit für einen Pilot im Testmodus oder in der Simulation
> (ohne Exchange-Connector, Mails landen in Ordnern je Regel). Der Windows-Dienst holt ab,
> wertet Regeln (mit KI) aus, leitet um, löscht das Original und schreibt das
> Routing-Protokoll. In der Weboberfläche (Windows-Anmeldung) pflegen die
> Bereiche ihre Regeln, testen sie und sehen das Protokoll; die Administration
> verwaltet Bereiche, AD-Gruppen und Postfächer. Entscheidungen, Umsetzungsplan
> und offene Fragen:
> [docs/architektur.md](docs/architektur.md), Einrichtung:
> [docs/betrieb.md](docs/betrieb.md).

## Worum geht es?

Viele Anfragen landen in zentralen Funktionspostfächern und müssen von Hand an
die zuständigen Stellen verteilt werden. Dieser Dienst übernimmt das Verteilen:

- **Abholen per IMAP** aus einem oder mehreren Quellpostfächern.
- **Umleiten nach Regeln** an Funktionspostfächer oder Personen. Regeln können
  eine **KI** (internes Open WebUI) zum Mailtext befragen, z. B. nach dem
  Anfangsbuchstaben des Nachnamens der antragstellenden Person. Die KI liefert
  ein festes Ergebnis mit Konfidenzwert, die Regel leitet darauf basierend um
  (z. B. „K“ ab 80 % → `sachbearbeiter-k@…`). Was keine Regel zuordnen kann, geht
  an ein Auffangpostfach. Die KI ist abschaltbar.
- **Selbstverwaltung je Bereich.** Jeder Bereich pflegt die Regeln für seine
  eigenen Postfächer in der Weboberfläche, ohne Zugriff auf die anderer Bereiche.
- **Nachvollziehbarkeit.** Ein Routing-Protokoll zeigt je Mail, welche Regel
  gegriffen hat und wohin sie weitergeleitet wurde.

## Weboberfläche

Regelbasis eines Postfachs mit Schaltern und Regeltest: Die Beispielmail wird
von der KI dem Anfangsbuchstaben „K“ zugeordnet und an die zuständige Stelle
geleitet (alle Daten sind Beispiele).

![Regelbasis mit Regeltest](docs/bilder/regeln.png)

<details>
<summary>Regel-Editor mit KI-Frage und Zuordnungstabelle</summary>

![Regel-Editor](docs/bilder/regel-editor.png)

</details>

## Funktionsweise

```text
Funktionspostfach            mailbox-forwarding-service                 Ziel
antraege@…    ──►  abholen (IMAP) ──► Regeln prüfen ──► umleiten (SMTP) ──►  sachbearbeiter-k@…
info@…        ──►        │           (KI + Zuordnung)       │          ──►  Auffangpostfach
                         └──── Routing-Protokoll ◄──────────┘
                                       ▲
                          Weboberfläche (Regeln, Protokoll)
```

## Betrieb

- Läuft als **Windows-Dienst** unter einem eigenen Dienstkonto, Mailserver ist
  Exchange On-Premises.
- Alle 5 Minuten werden die Quellpostfächer abgefragt. Postfächer und Regeln
  stehen in der Datenbank und werden in der Weboberfläche gepflegt; Änderungen
  gelten ab dem nächsten Durchlauf.
- Die Weboberfläche läuft im selben Dienst über HTTPS mit Windows-Anmeldung.
  Rechte kommen aus AD-Gruppen je Bereich.
- Programm und Daten sind getrennt: Konfiguration, Datenbank und Schlüssel
  liegen unter `C:\ProgramData\MailRouter`, lesbar nur für das Dienstkonto und
  Administratoren.
- Die Installation besteht aus einzelnen Skripten (Programm, Datenordner,
  HTTPS, Dienst) und einer Abnahme, die jeden Schritt prüft.
- Zugangsdaten werden **nicht im Repository** gespeichert, auf dem Server per
  DPAPI verschlüsselt (siehe [SECURITY.md](SECURITY.md)).
- Einrichtung, Exchange-Voraussetzungen und Konfiguration:
  [docs/betrieb.md](docs/betrieb.md).

## Entwicklung

Voraussetzung ist das [.NET 10 SDK](https://dotnet.microsoft.com/download).

```bash
dotnet build MailRouter.slnx
dotnet test --solution MailRouter.slnx
dotnet format MailRouter.slnx          # Formatierung nach .editorconfig
```

Die Ende-zu-Ende-Tests (zustellen, per IMAP abholen, per SMTP umleiten,
löschen) brauchen einen Test-Mailserver. In der CI läuft er automatisch; lokal:

```bash
docker run -d -p 3025:3025 -p 3143:3143 \
  -e GREENMAIL_OPTS="-Dgreenmail.setup.test.smtp -Dgreenmail.setup.test.imap -Dgreenmail.hostname=0.0.0.0 -Dgreenmail.auth.disabled" \
  greenmail/standalone:2.1.5
MAILROUTER_TEST_MAILSERVER=localhost dotnet test --solution MailRouter.slnx
```

Ohne `MAILROUTER_TEST_MAILSERVER` werden nur diese Tests übersprungen.

Die Weboberfläche lokal starten (ohne Windows-Anmeldung, mit einer festen
Testperson aus `appsettings.Development.json`, ohne Abholung):

```bash
ASPNETCORE_ENVIRONMENT=Development dotnet run --project src/MailRouter.Service
# danach http://localhost:5080 öffnen
```

| Ordner | Inhalt |
| --- | --- |
| `src/MailRouter.Core` | Fachmodell und Regel-Engine, ohne Abhängigkeit zu IMAP, Datenbank oder Web |
| `src/MailRouter.Infrastructure` | KI-Anbindung (Open WebUI), IMAP-Abholung, SMTP-Umleitung, Verarbeitung je Postfach, Datenbank (SQLite, EF Core), Anwendungsfälle der Oberfläche mit Rechteprüfung |
| `src/MailRouter.Service` | Windows-Dienst: Abrufschleife, Weboberfläche (Blazor Server, Windows-Anmeldung), Konfiguration, Verschlüsselung von Zugangsdaten |
| `tests/` | Unit- und Ende-zu-Ende-Tests (xUnit v3) |
| `deploy/windows` | Installationsskripte für den Windows-Dienst (ein Skript je Schritt) und Abnahme |

## Mitarbeit

Jeder Pull Request wird automatisch per GitHub Actions geprüft (Markdown, YAML,
Workflow-Dateien, Datei-Hygiene und Suche nach versehentlich eingecheckten
Geheimnissen). Dieselben Prüfungen lassen sich lokal ausführen:

```bash
pip install pre-commit
pre-commit install          # prüft künftig automatisch vor jedem Commit
pre-commit run --all-files  # einmalig alle Dateien prüfen
```

Zusätzlich baut der CI-Job „Build, Format & Tests (.NET)“ die Lösung, prüft die
Formatierung und führt alle Tests aus. Zwei Windows-Jobs prüfen die
Installationsskripte (PSScriptAnalyzer) und spielen die Installation als Dienst
unter einem lokalen Konto komplett durch.

## Lizenz

[MIT](LICENSE)
