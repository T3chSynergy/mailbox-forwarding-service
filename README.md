# mailbox-forwarding-service

Windows-Dienst, der E-Mails per IMAP aus einem oder mehreren
Funktionspostfächern abholt und anhand von Regeln an die zuständigen
Funktionspostfächer oder Personen weiterleitet. Über eine Weboberfläche verwalten
die Bereiche die Regeln für ihre Postfächer selbst und sehen, wie jede Mail
geroutet wurde.

> **Status:** Frühe Planungsphase. Es gibt noch keinen lauffähigen Code. Den
> Architekturvorschlag, den Umsetzungsplan und die offenen Fragen beschreibt
> [docs/architektur.md](docs/architektur.md).

## Worum geht es?

Viele Anfragen landen in zentralen Funktionspostfächern und müssen von Hand an
die zuständigen Stellen verteilt werden. Dieser Dienst übernimmt das Verteilen:

- **Abholen per IMAP** aus einem oder mehreren Quellpostfächern.
- **Weiterleiten nach Regeln**, z. B. nach Absender, Empfänger, Betreff oder
  Inhalt, an Funktionspostfächer oder Personen.
- **Selbstverwaltung je Bereich.** Jeder Bereich pflegt die Regeln für seine
  eigenen Postfächer in der Weboberfläche, ohne Zugriff auf die anderer Bereiche.
- **Nachvollziehbarkeit.** Ein Routing-Protokoll zeigt je Mail, welche Regel
  gegriffen hat und wohin sie weitergeleitet wurde.

## Funktionsweise

```text
Funktionspostfach            mailbox-forwarding-service                 Ziel
info@…        ──►  abholen (IMAP) ──► Regeln prüfen ──► senden (SMTP)  ──►  vertrieb@…
bewerbung@…   ──►        │                                  │          ──►  Person
                         └──── Routing-Protokoll ◄──────────┘
                                       ▲
                          Weboberfläche (Regeln, Protokoll)
```

## Betrieb

- Läuft als **Windows-Dienst** unter einem eigenen Dienstkonto.
- Zugangsdaten werden **nicht im Repository** gespeichert (siehe
  [SECURITY.md](SECURITY.md)).

## Mitarbeit

Jeder Pull Request wird automatisch per GitHub Actions geprüft (Markdown, YAML,
Workflow-Dateien, Datei-Hygiene und Suche nach versehentlich eingecheckten
Geheimnissen). Dieselben Prüfungen lassen sich lokal ausführen:

```bash
pip install pre-commit
pre-commit install          # prüft künftig automatisch vor jedem Commit
pre-commit run --all-files  # einmalig alle Dateien prüfen
```

Sobald die Programmiersprache festgelegt ist, werden Build, Linter und Tests dafür
in `.pre-commit-config.yaml` bzw. `.github/workflows/pr-checks.yml` ergänzt.

## Lizenz

[MIT](LICENSE)
