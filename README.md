# mailbox-forwarding-service

Windows-Dienst, der E-Mails per IMAP aus einem oder mehreren
Funktionspostfächern abholt und anhand von Regeln an die zuständigen
Funktionspostfächer oder Personen weiterleitet. Über eine Weboberfläche verwalten
die Bereiche die Regeln für ihre Postfächer selbst und sehen, wie jede Mail
geroutet wurde.

> **Status:** In Entwicklung. Die Regel-Engine mit KI-Schritt steht; Abholung,
> Umleitung, Windows-Dienst und Weboberfläche folgen. Entscheidungen,
> Umsetzungsplan und offene Fragen: [docs/architektur.md](docs/architektur.md).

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
- Zugangsdaten werden **nicht im Repository** gespeichert (siehe
  [SECURITY.md](SECURITY.md)).

## Entwicklung

Voraussetzung ist das [.NET 10 SDK](https://dotnet.microsoft.com/download).

```bash
dotnet build MailRouter.slnx
dotnet test --solution MailRouter.slnx
dotnet format MailRouter.slnx          # Formatierung nach .editorconfig
```

| Ordner | Inhalt |
| --- | --- |
| `src/MailRouter.Core` | Fachmodell und Regel-Engine, ohne Abhängigkeit zu IMAP, Datenbank oder Web |
| `src/MailRouter.Infrastructure` | Anbindung an die KI (Open WebUI bzw. OpenAI-kompatible Schnittstelle), später IMAP, SMTP, Datenbank |
| `tests/` | Unit-Tests (xUnit v3) |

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
Formatierung und führt alle Tests aus.

## Lizenz

[MIT](LICENSE)
