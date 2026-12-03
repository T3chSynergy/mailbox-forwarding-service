# Architektur und Umsetzungsplan

> **Status:** Grundsatzentscheidungen sind getroffen (siehe
> [Entscheidungen](#entscheidungen)). Die Regel-Engine mit KI-Schritt ist
> umgesetzt; Abholung, Umleitung und Weboberfläche folgen. Noch offen sind die
> Punkte unter [Offene Fragen](#offene-fragen).

## Ziel

Ein Windows-Dienst holt E-Mails per IMAP aus einem oder mehreren
**Quellpostfächern** (Funktionspostfächern) ab und leitet sie anhand einer
**Regelbasis** an zuständige Funktionspostfächer oder Personen um. Die Regeln
werden überwiegend von einer **KI** ausgewertet, z. B. „Ermittle den Nachnamen
der antragstellenden Person“; das Ergebnis wird dann **ohne KI** einem Ziel
zugeordnet, z. B. „K“ → `sachbearbeiter-k@…`. Über eine **Weboberfläche**
verwalten die einzelnen **Bereiche** die Regeln für *ihre* Postfächer selbst und
sehen im **Routing-Protokoll**, wie Mails geroutet wurden.

## Entscheidungen

| Thema | Entscheidung |
| --- | --- |
| Sprache / Laufzeit | **C# / .NET 10 (LTS)** |
| Mailserver | **Exchange On-Premises**, Abholung per IMAP, Versand per SMTP |
| Weiterleitungsart | **Umleiten**: Die Mail kommt unverändert beim Ziel an, Antworten gehen direkt an den ursprünglichen Absender. |
| Regelauswertung | **Regelbasis, die erste passende Regel gewinnt.** |
| Keine Regel passt | **Auffangregel**: Umleitung an ein festgelegtes Funktionspostfach je Quellpostfach. |
| Original im Quellpostfach | Wird **gelöscht, wenn es umgeleitet wurde**, sonst bleibt es liegen. |
| Regelkriterien | Überwiegend **KI-gestützt**, ergänzt um einfache Bedingungen (Absender, Betreff …). |
| Anmeldung Weboberfläche | **Windows-Anmeldung (Active Directory)**, Rollen über AD-Gruppen |
| Datenbank | **SQLite** (eine Datei, kein Server). Über Entity Framework Core später auf SQL Server umstellbar. |
| Mengengerüst | ca. **1.000 Mails pro Tag**, Umleitung innerhalb von **15 Minuten** reicht |
| Protokoll | Nur **kurz aufbewahren** (Vorschlag: 7 Tage), um zu sehen, ob das System läuft und ob Regeln angepasst werden müssen |

## Technologie

| Baustein | Wahl |
| --- | --- |
| IMAP / SMTP | **MailKit** |
| KI | Beliebiges Sprachmodell mit **OpenAI-kompatibler Schnittstelle** (z. B. Open WebUI, Ollama, vLLM, Azure OpenAI). Endpunkt, Modell und Schlüssel sind Konfiguration. |
| Weboberfläche | **ASP.NET Core mit Blazor Server**, Windows-Anmeldung (Negotiate) |
| Datenbank | **SQLite** mit Entity Framework Core |
| Tests | xUnit v3; für IMAP/SMTP ein Test-Mailserver im Container (z. B. GreenMail) |

## Überblick

```text
Quellpostfächer ─► Abholung (IMAP) ─► Regel-Engine ─► Umleitung (SMTP) ─► Ziel-Postfächer / Personen
                         │                 │                  │
                         │          KI (Frage → Antwort)      │
                         │                                    ▼
                         └──── Original löschen ◄──── erfolgreich umgeleitet
                                           │
                                 Routing-Protokoll (SQLite)
                                           ▲
                 Weboberfläche (Regeln je Bereich, Protokoll, Regeltest) ◄── Windows-Anmeldung
```

Abholung und Weboberfläche laufen in **einem** Windows-Dienst. Der Code ist so
geschnitten, dass sich beides später trennen lässt.

### Projektstruktur

```text
src/
  MailRouter.Core/            Fachmodell und Regel-Engine (keine Abhängigkeit zu IMAP, DB, Web)   ✓
  MailRouter.Infrastructure/  KI-Anbindung ✓, IMAP-Abholung, SMTP-Umleitung, EF Core
  MailRouter.Service/         Host: Windows-Dienst mit Hintergrund-Worker und Weboberfläche
tests/
  MailRouter.Core.Tests/                                                                       ✓
  MailRouter.Infrastructure.Tests/                                                             ✓
deploy/
  Install-MailRouter.ps1      Dienst einrichten/aktualisieren
```

## Regeln

Jedes Quellpostfach hat eine **Regelbasis**. Die Regeln werden der Reihe nach
geprüft, **die erste passende Regel gewinnt**. Passt keine, greift die
**Auffangregel** des Postfachs.

Eine Regel besteht aus:

1. **Vorfilter (optional, ohne KI):** einfache Bedingungen wie „Absender endet
   auf `@beispiel.de`“ oder „Betreff enthält ‚Antrag‘“. Mehrere Bedingungen mit
   UND bzw. ODER. Spart KI-Aufrufe und macht Regeln gezielter.
2. **Entweder feste Ziele** (klassische Regel) **oder eine KI-Frage mit
   Zuordnungstabelle.**

### KI-Regeln

Die KI beantwortet **nur eine Frage**, z. B. „Wie lautet der Nachname der
antragstellenden Person?“. Welches Ziel daraus folgt, entscheidet eine
**Zuordnungstabelle ohne KI**. So bleibt nachvollziehbar und steuerbar, wohin
umgeleitet wird, und die KI kann keine beliebigen Adressen wählen.

| Antworttyp | Beispiel-Frage | Beispiel-Zuordnungen |
| --- | --- | --- |
| **Text** | Nachname der antragstellenden Person? | Buchstabenbereich `A-C` → sb-a-c@…, beginnt mit `Sch` → sb-sch@…, beginnt mit `K` → sb-k@… |
| **Auswahl** | Worum geht es? (Antrag / Beschwerde / Rechnung) | ist gleich `Rechnung` → buchhaltung@… |
| **Ja/Nein** | Enthält die Mail eine Rechnung? | ist gleich `Ja` → buchhaltung@… |

Zuordnungen werden ebenfalls der Reihe nach geprüft (also `Sch` vor `S`
eintragen). Groß-/Kleinschreibung spielt keine Rolle, Umlaute zählen als
Grundbuchstabe (Ö → O, ß → SS).

Die Regel gilt als **nicht getroffen** (weiter mit der nächsten Regel bzw. der
Auffangregel), wenn

- die KI keine eindeutige Antwort findet,
- die Antwort bei „Auswahl“ bzw. „Ja/Nein“ keine erlaubte Möglichkeit ist oder
- keine Zuordnung zur Antwort passt.

Ist die **KI nicht erreichbar**, wird die Mail **nicht** an die Auffangregel
gegeben, sondern bleibt liegen und wird beim nächsten Durchlauf erneut geprüft.
Sonst würde ein KI-Ausfall alle Mails ins Auffangpostfach schieben.

Die KI bekommt Absender, Betreff, Namen der Anhänge und den Mailtext (gekürzt
auf 8.000 Zeichen). Der Mailtext wird ausdrücklich als Daten gekennzeichnet; da
die KI nur aus der Zuordnungstabelle auswählen kann, führt eine manipulierte
Mail schlimmstenfalls zu einer Umleitung an ein anderes Ziel desselben Bereichs.

## Ablauf der Umleitung

1. Alle **5 Minuten** werden die aktiven Quellpostfächer per IMAP abgefragt
   (1.000 Mails pro Tag, 15 Minuten Toleranz; IMAP IDLE ist nicht nötig).
2. **Doppelte Verarbeitung verhindern:** Mail über Message-ID in der Datenbank
   vormerken, bevor umgeleitet wird.
3. **Schleifenschutz:** Bei jeder Umleitung wird die Kopfzeile
   `X-MailRouter-Hop` hochgezählt; ab 3 Umleitungen bleibt die Mail liegen und
   wird als Fehler protokolliert. Ketten wie „zentral → Bereich → Person“ sind
   damit möglich. Abwesenheitsnotizen und Unzustellbarkeitsberichte gehen ohne
   KI direkt an die Auffangadresse.
4. Regelbasis auswerten (siehe oben).
5. **Umleiten per SMTP:** Die Originalmail wird unverändert an die Ziele
   gesendet, mit `Resent-From`/`Resent-To`/`Resent-Date` nach RFC 5322. Absender
   und Antwortadresse bleiben die des ursprünglichen Absenders.
6. **Original löschen**, sobald die Umleitung erfolgreich war (auch bei der
   Auffangregel). Vorschlag: In „Gelöschte Elemente“ verschieben statt endgültig
   löschen, damit Exchange es noch einige Tage aufbewahrt.
7. Bei Fehlern bleibt das Original im Posteingang, es wird erneut versucht; nach
   mehreren Fehlversuchen wird die Mail markiert und nicht mehr angefasst.
8. Routing-Eintrag schreiben.

**Testmodus je Postfach:** Regeln werden ausgewertet und protokolliert, aber
nichts umgeleitet oder gelöscht. So kann ein Bereich neue Regeln gefahrlos
ausprobieren. Zusätzlich gibt es in der Oberfläche einen **Regeltest**: Text
einer Beispielmail einfügen (oder `.eml` hochladen) und sehen, welche Regel
greift und was die KI antwortet.

### Hinweise für Exchange On-Premises

- Der **IMAP4-Dienst** muss auf dem Exchange-Server aktiv sein.
- Zugriff auf Funktionspostfächer über ein Dienstkonto mit **Vollzugriff**;
  Anmeldung per IMAP dann als `DOMÄNE\dienstkonto\funktionspostfach`.
- Für das **Umleiten** sendet der Dienst Mails mit fremdem Absender. Dafür
  braucht es einen **eigenen Empfangsconnector** für den Server des Dienstes mit
  dem Recht `ms-Exch-SMTP-Accept-Any-Sender` (oder eine vergleichbare
  Relay-Freigabe, nur intern).

## Weboberfläche und Berechtigungen

| Rolle | Darf |
| --- | --- |
| **Administration** | Bereiche und Quellpostfächer anlegen, KI-Anbindung und Zugangsdaten pflegen, alles sehen. |
| **Regelverwaltung (je Bereich)** | Regeln der Postfächer des eigenen Bereichs anlegen, ändern, sortieren, testen; Protokoll des eigenen Bereichs sehen. |
| **Lesen (je Bereich)** | Routing-Protokoll des eigenen Bereichs sehen. |

Rollen werden über **AD-Gruppen** vergeben; die Zuordnung „AD-Gruppe → Bereich
und Rolle“ pflegt die Administration in der Oberfläche. Jede Datenabfrage ist
serverseitig auf die Bereiche der angemeldeten Person beschränkt.

Seiten:

- **Übersicht:** Postfächer des eigenen Bereichs, letzte Abholung, Fehler der
  letzten Tage, Anteil Auffangregel (Hinweis, dass Regeln nachgeschärft werden
  sollten).
- **Regeln:** Regelbasis je Postfach mit Reihenfolge, Editor für Vorfilter,
  KI-Frage und Zuordnungstabelle, Regeltest.
- **Routing-Protokoll:** Zeitpunkt, Postfach, Absender, Betreff, getroffene
  Regel, KI-Antwort, Ziel, Status; filterbar.
- **Administration:** Bereiche, AD-Gruppen, Quellpostfächer, KI-Anbindung,
  Systemstatus.

## Betrieb und Sicherheit

- Läuft als **Windows-Dienst** unter einem eigenen Dienstkonto.
- **Zugangsdaten** (Postfächer, KI-Schlüssel) liegen nicht im Repository und
  nicht im Klartext in der Datenbank (Verschlüsselung per Windows DPAPI).
- Das Routing-Protokoll speichert **Metadaten und die KI-Antwort**, aber keine
  Mailinhalte. Einträge werden nach **7 Tagen** automatisch gelöscht
  (einstellbar).
- Umleitungsziele sind auf **erlaubte Domains** beschränkt; das Quellpostfach
  selbst ist als Ziel nicht erlaubt.
- Logs ohne Zugangsdaten und ohne Mailinhalte.

## Umsetzungsplan

| Phase | Inhalt | Stand |
| --- | --- | --- |
| 0 | Repository umstellen, .NET-Lösung, Build/Format/Tests in CI | ✓ erledigt |
| 1 | Fachmodell, Regel-Engine mit Vorfilter, KI-Frage und Zuordnungstabelle, Schleifenschutz, Regelprüfung; KI-Anbindung (OpenAI-kompatibel) | ✓ erledigt |
| 2 | IMAP-Abholung, Umleitung per SMTP, Löschen, Wiederholversuche, Routing-Protokoll (SQLite), Testmodus; Integrationstests gegen Test-Mailserver | als Nächstes |
| 3 | Windows-Dienst und Weboberfläche: Anmeldung, Bereiche/Rollen, Regel-Editor, Regeltest, Routing-Protokoll | |
| 4 | Administration in der Oberfläche, Änderungsprotokoll, automatische Bereinigung | |
| 5 | Installationsskript, Betriebsdoku, Pilot mit einem Postfach im Testmodus | |

## Offene Fragen

1. **Welche KI?** Welches Sprachmodell soll die Mails lesen, und wo läuft es?
   Da Anträge personenbezogene Daten enthalten, ist ein **intern betriebenes
   Modell** (z. B. über euer Open WebUI oder Ollama) naheliegend. Technisch geht
   jede OpenAI-kompatible Schnittstelle.
2. **Anhänge:** Steht der Name der antragstellenden Person oft nur in einem
   angehängten PDF (Antragsformular)? Dann muss der Text aus PDFs mit an die KI
   gehen; bei gescannten PDFs bräuchte es zusätzlich Texterkennung (OCR).
3. **Buchstabenverteilung:** Gibt es Sonderfälle wie „Sch“ oder „St“ als eigene
   Bereiche, und zählen Umlaute zum Grundbuchstaben (Ö wie O)? Beides ist
   vorbereitet.
4. **Löschen:** Reicht es, das Original in „Gelöschte Elemente“ zu verschieben,
   oder soll es endgültig gelöscht werden?
5. **Erlaubte Ziel-Domains:** Nur die eigene Domain, oder auch externe Adressen?
6. **AD-Gruppen:** Gibt es schon Gruppen je Bereich, die für die Rollen genutzt
   werden können?
