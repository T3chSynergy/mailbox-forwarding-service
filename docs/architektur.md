# Architektur und Umsetzungsplan

> **Status:** Grundsatzentscheidungen sind getroffen (siehe
> [Entscheidungen](#entscheidungen)). Regel-Engine mit KI-Schritt, Abholung,
> Umleitung, Löschen, Routing-Protokoll, Windows-Dienst und Weboberfläche
> (Anmeldung, Rollen, Regel-Editor mit Regeltest, Protokoll, Administration)
> sind umgesetzt. Als Nächstes steht der Pilot an. Noch offen ist der Punkt
> unter [Offene Fragen](#offene-fragen).

## Ziel

Ein Windows-Dienst holt E-Mails per IMAP aus einem oder mehreren
**Quellpostfächern** (Funktionspostfächern) ab und leitet sie anhand einer
**Regelbasis** an zuständige Funktionspostfächer oder Personen um. Die Regeln
werden überwiegend von einer **KI** ausgewertet, z. B. „Mit welchem Buchstaben
beginnt der Nachname der antragstellenden Person?“. Die KI liefert dazu nur ein
**festes Ergebnis mit Konfidenzwert**; die Regel ordnet es dann **ohne KI** einem
Ziel zu, z. B. „K“ ab 80 % Konfidenz → `sachbearbeiter-k@…`. Über eine **Weboberfläche**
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
| Original im Quellpostfach | Wird nach dem Umleiten **in den Papierkorb („Gelöschte Elemente“) verschoben**, sonst bleibt es liegen. Endgültiges Löschen ist je Postfach einstellbar, aber nicht vorgesehen. |
| Erlaubte Ziel-Domains | Werden **vom Betrieb vorgegeben** und in `appsettings.json` eingetragen (`AllowedTargetDomains`); Regeln mit anderen Zielen lassen sich nicht speichern. |
| AD-Gruppen | Werden **je Bereich vorgegeben** und von der Administration in der Oberfläche zugeordnet; Administrationsgruppen in `Web:AdminGroups`. |
| Regelkriterien | Überwiegend **KI-gestützt**: Die KI liefert ein **festes Ergebnis** (Buchstabe, Auswahl oder Ja/Nein) und einen **Konfidenzwert**, die Regel entscheidet darauf basierend. Ergänzend einfache Bedingungen (Absender, Betreff …). |
| KI | Internes Sprachmodell über **Open WebUI** |
| An die KI geht | **Nur der Mailtext.** Anlagen werden nicht ausgewertet (Datenschutz und Performance), auch Absender und Betreff gehen nicht an die KI. |
| KI ausschaltbar | **Global und je Quellpostfach.** Ist die KI aus, werden nur KI-Regeln übersprungen; normale Regeln arbeiten weiter, der Rest geht an die Auffangregel. |
| Regelbasis abschaltbar | **Je Quellpostfach.** Ist die Regelbasis deaktiviert, gehen alle Mails direkt an die Auffangregel. |
| Anmeldung Weboberfläche | **Windows-Anmeldung (Active Directory)**, Rollen über AD-Gruppen |
| Datenbank | **SQLite** (eine Datei, kein Server). Über Entity Framework Core später auf SQL Server umstellbar. |
| Mengengerüst | ca. **1.000 Mails pro Tag**, Umleitung innerhalb von **15 Minuten** reicht |
| Protokoll | Nur **kurz aufbewahren** (Vorschlag: 7 Tage), um zu sehen, ob das System läuft und ob Regeln angepasst werden müssen |

## Technologie

| Baustein | Wahl |
| --- | --- |
| IMAP / SMTP | **MailKit** |
| KI | Internes **Open WebUI** über dessen OpenAI-kompatible Schnittstelle (`/api/chat/completions`). Endpunkt, Modell und API-Schlüssel sind Konfiguration; jede andere OpenAI-kompatible Schnittstelle funktioniert ebenso. |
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
  MailRouter.Core/            Fachmodell und Regel-Engine (keine Abhängigkeit zu IMAP, DB, Web)    ✓
  MailRouter.Infrastructure/  KI-Anbindung, IMAP-Abholung, SMTP-Umleitung, Verarbeitung, EF Core  ✓
  MailRouter.Service/         Host: Windows-Dienst mit Abrufschleife und Weboberfläche          ✓
tests/
  MailRouter.Core.Tests/                                                                        ✓
  MailRouter.Infrastructure.Tests/   inkl. Ende-zu-Ende gegen Test-Mailserver                   ✓
  MailRouter.Service.Tests/          Weboberfläche (Anmeldung, Seiten, Regel-Editor)            ✓
deploy/windows/               Installation in einzelnen Schritten und Abnahme                   ✓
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

Die KI beantwortet **nur eine Frage** zum **Mailtext** und muss mit einem
**festen Ergebnis** aus einer vorgegebenen Menge antworten, zusammen mit einem
**Konfidenzwert von 0 bis 100**. Welches Ziel daraus folgt, entscheidet die Regel
**ohne KI** über eine Zuordnungstabelle. So bleibt nachvollziehbar und steuerbar,
wohin umgeleitet wird, und die KI kann keine beliebigen Adressen wählen.

| Antworttyp | Erlaubte Ergebnisse | Beispiel-Frage | Beispiel-Zuordnungen |
| --- | --- | --- | --- |
| **Buchstabe** | A–Z | Mit welchem Buchstaben beginnt der Nachname der antragstellenden Person? | Bereich `A-C` → sb-a-c@…, `K` → sachbearbeiter-k@… |
| **Ja/Nein** (Kennzeichen) | Ja, Nein | Enthält die Mail eine Rechnung? | `Ja` → buchhaltung@… |
| **Auswahl** | frei festgelegte Liste | Worum geht es? (Antrag / Beschwerde / Sonstiges) | `Beschwerde` → beschwerden@… |

Jede KI-Regel hat eine **Mindest-Konfidenz** (Standard 80). Die Regel gilt als
**nicht getroffen** (weiter mit der nächsten Regel bzw. der Auffangregel), wenn

- die KI keine Antwort findet oder etwas außerhalb der erlaubten Ergebnisse
  antwortet,
- die Konfidenz unter der Mindest-Konfidenz liegt oder
- keine Zuordnung zum Ergebnis passt.

Ist die **KI nicht erreichbar**, wird die Mail **nicht** an die Auffangregel
gegeben, sondern bleibt liegen und wird beim nächsten Durchlauf erneut geprüft.
Sonst würde ein Ausfall alle Mails ins Auffangpostfach schieben. Wer bewusst
ohne KI arbeiten will, **schaltet sie aus** (global oder je Postfach); dann
arbeiten nur noch die normalen Regeln, alles andere geht an die Auffangregel.
Zusätzlich lässt sich je Postfach die **ganze Regelbasis deaktivieren**; dann
gehen alle Mails direkt an die Auffangregel.

Technisch fordert der Dienst die Antwort als JSON mit festem Schema an
(`antwort` aus der erlaubten Liste, `konfidenz` 0–100, kurze `begruendung`),
Temperatur 0. Antworten außerhalb der Liste werden verworfen. Der Mailtext wird
auf 8.000 Zeichen gekürzt und ausdrücklich als Daten gekennzeichnet; da die KI
nur aus festen Ergebnissen wählen kann, führt eine manipulierte Mail
schlimmstenfalls zu einer Umleitung an ein anderes Ziel desselben Bereichs.

Beispielkonfiguration für Open WebUI (der API-Schlüssel kommt aus den
Einstellungen eines eigenen Dienstkontos in Open WebUI und wird verschlüsselt
gespeichert, nie im Repository):

```json
{
  "Ai": {
    "Enabled": true,
    "Endpoint": "https://openwebui.intern.example/api/chat/completions",
    "Model": "<Modell-ID aus Open WebUI>",
    "MaxBodyCharacters": 8000
  }
}
```

## Ablauf der Umleitung

1. Alle **5 Minuten** werden die aktiven Quellpostfächer per IMAP abgefragt
   (1.000 Mails pro Tag, 15 Minuten Toleranz; IMAP IDLE ist nicht nötig).
2. **Doppelte Verarbeitung verhindern:** Der Verarbeitungsstand jeder Mail
   (Message-ID, Status, Fehlversuche) steht in der Datenbank.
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
7. Bei Fehlern bleibt das Original im Posteingang und wird beim nächsten
   Durchlauf erneut versucht; nach 5 Fehlversuchen wird es nicht mehr
   angefasst (Status „Fehlgeschlagen“ im Protokoll). War die Umleitung
   erfolgreich, nur das Löschen nicht, wird beim nächsten Durchlauf nur noch
   gelöscht, nicht erneut umgeleitet.
8. Routing-Eintrag schreiben.

**Testmodus je Postfach:** Regeln werden ausgewertet und protokolliert, aber
nichts umgeleitet oder gelöscht. So kann ein Bereich neue Regeln gefahrlos
ausprobieren.

**Simulation je Postfach:** Wie der Echtbetrieb, nur dass Schritt 5 und 6
ersetzt werden: Statt per SMTP umzuleiten und zu löschen, verschiebt der Dienst
die Mail per IMAP nach `Simulation/<Regel>/<Ziel>` im selben Postfach. Dafür
ist kein SMTP-Server nötig; so lässt sich die Verarbeitung schon betreiben,
bevor es den Exchange-Connector für den Versand gibt (siehe
[betrieb.md](betrieb.md#betriebsarten-je-postfach)).

Zusätzlich gibt es in der Oberfläche einen **Regeltest**: Text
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
| **Lesen (je Bereich)** | Übersicht, Regeln und Routing-Protokoll des eigenen Bereichs sehen, Regeltest ausführen. |

Rollen werden über **AD-Gruppen** vergeben; die Zuordnung „AD-Gruppe → Bereich
und Rolle“ pflegt die Administration in der Oberfläche. Wer zur Administration
gehört, steht in `appsettings.json` (`Web:AdminGroups`), damit man sich nicht
selbst aussperren kann. Jede Datenabfrage und jede Änderung ist serverseitig auf
die Bereiche der angemeldeten Person beschränkt (nicht nur in der Oberfläche
ausgeblendet). Jede Änderung wird mit Person und Zeit im Änderungsprotokoll
festgehalten.

Technik: Blazor Server im selben Prozess wie der Windows-Dienst, Anmeldung per
Negotiate (Kerberos/NTLM). Postfächer, Regeln (als JSON je Regel), Bereiche,
AD-Gruppen, globaler KI-Schalter und Änderungsprotokoll stehen in der
SQLite-Datenbank. Postfächer aus `appsettings.json` werden beim ersten Start
einmalig übernommen.

Seiten:

- **Übersicht:** Postfächer des eigenen Bereichs, letzte Abholung, Fehler der
  letzten Tage, Anteil Auffangregel (Hinweis, dass Regeln nachgeschärft werden
  sollten).
- **Regeln:** Regelbasis je Postfach mit Reihenfolge, Schalter (Testmodus,
  Regelbasis, KI), Editor für Vorfilter, KI-Frage und Zuordnungstabelle (mit
  Vorlage „für jeden Buchstaben“), Regeltest für die ganze Regelbasis oder eine
  einzelne, auch ungespeicherte Regel. Der Regeltest fragt die echte KI, leitet
  aber nichts um.
- **Routing-Protokoll:** Zeitpunkt, Postfach, Absender, Betreff, getroffene
  Regel, KI-Ergebnis mit Konfidenz, Ziel, Status; filterbar. Zu jeder Mail ist
  sichtbar, welche Regeln geprüft wurden und warum sie (nicht) gegriffen haben.
- **Änderungen:** wer hat wann was an Regeln, Schaltern oder Zuordnungen
  geändert.
- **Administration:** Bereiche, AD-Gruppen mit Rolle, Quellpostfächer mit
  IMAP-Zugang (Passwort verschlüsselt), globaler KI-Schalter. Die
  KI-Anbindung selbst (Adresse, Modell, Schlüssel) bleibt in
  `appsettings.json`.

## Betrieb und Sicherheit

- Läuft als **Windows-Dienst** unter einem eigenen Dienstkonto.
- **Zugangsdaten** (Postfächer, KI-Schlüssel) liegen nicht im Repository und
  nicht im Klartext in der Datenbank (Verschlüsselung per Windows DPAPI).
- **Programm und Daten getrennt:** Das Programm liegt unter
  `C:\Program Files\MailRouter` (Dienstkonto nur lesend), Konfiguration,
  Datenbank und Schlüssel unter `C:\ProgramData\MailRouter` (nur SYSTEM,
  Administratoren und Dienstkonto).
- Die Weboberfläche läuft nur über **HTTPS**; ohne Zertifikat startet der
  Dienst nicht (Ausnahme für Testserver einstellbar).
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
| 1 | Fachmodell, Regel-Engine mit Vorfilter, KI-Frage (festes Ergebnis + Konfidenz) und Zuordnungstabelle, KI-Schalter, Schleifenschutz, Regelprüfung; KI-Anbindung (Open WebUI) | ✓ erledigt |
| 2 | IMAP-Abholung, Umleitung per SMTP, Löschen, Wiederholversuche, Routing-Protokoll (SQLite) mit automatischer Bereinigung, Testmodus, Windows-Dienst, Installationsskript, Betriebsdoku; Ende-zu-Ende-Tests gegen Test-Mailserver | ✓ erledigt |
| 3 | Weboberfläche: Anmeldung, Bereiche/Rollen, Postfächer und Regeln in der Datenbank, Regel-Editor, Regeltest, Routing-Protokoll | ✓ erledigt |
| 4 | Administration in der Oberfläche, Änderungsprotokoll | ✓ erledigt |
| 5 | Pilot mit einem Postfach im Testmodus | als Nächstes |

## Offene Fragen

1. **Sonderfälle bei Buchstaben** wie „Sch“ oder „St“ als eigene Zuständigkeit?
   Das ginge mit dem Antworttyp „Auswahl“ (A, B, …, Sch, St, …, Z).
