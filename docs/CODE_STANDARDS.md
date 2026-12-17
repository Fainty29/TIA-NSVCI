# TiaNsvci — Code-Standards (C#, .NET Framework 4.8)

**Stand:** 2026-12-03 · vom Nutzer bestätigt 03.12. Grundlage: Aufbau und Stil von `TiaNsvci.Core`, `TiaNsvci.Cli`, `TiaNsvci.Core.Tests` und `HANDOFF.md` (Stand `dcd37b6`).

Gilt für jeden **neuen oder geänderten** Code. Bei Konflikt gilt `HANDOFF.md` vor diesem Dokument.

**Bestand:** Abweichungen in bestehendem Code nur beheben, wenn die Datei ohnehin geändert wird. Keine eigenen Aufräumrunden.

**Stufen:** **MUSS** = verbindlich. **SOLL** = Abweichung nur mit Grund (Kommentar oder Commit-Text).

## 1. Aufbau

| Projekt | Inhalt | Darf nicht |
|---|---|---|
| `TiaNsvci.Core` | Alle Logik: Vergleich, Import, Export, Compile, Git, HMI-Handler | WPF, Fenster, `MessageBox`, Dispatcher |
| `TiaNsvci.Cli` (`nsvci.exe`) | Argumente lesen, Core aufrufen, JSON ausgeben | Eigene Logik, die die GUI anders macht |
| `TiaNsvci` (WPF) | Fenster, Theme, Nutzungsstatistik | Openness-Logik, die nicht im Core liegt |
| `TiaNsvci.Core.Tests` | xUnit, ohne TIA | TIA, Netzwerk, echte Projekte |

- **MUSS:** Neue Logik kommt in den Core. GUI und CLI rufen denselben Dienst auf (`ImportService`, `ExportService`, `CompareService`, `CompileService`, `ExportGuard`). Kein zweiter Weg mit eigenem Verhalten.
- **MUSS:** Core bleibt UI-frei. Rückfragen an den Nutzer gibt der Core als Ergebnis zurück (z. B. `AtRisk`-Liste); GUI fragt, CLI verweigert mit Exit-Code.
- **SOLL:** Ein Dienst je Aufgabe, Name `<Thema>Service`, `<Thema>Handler` (HMI-Objektart) oder `<Thema>Guard`.

## 2. TIA-Openness

- **MUSS:** `TiaApiResolver.Register()` läuft vor jedem Zugriff auf Siemens-Typen. `Main` selbst referenziert keine Siemens-Typen (der JIT löst sie je Methode auf).
- **MUSS:** Jeder Schreibzugriff auf das TIA-Projekt (Import, Export ins Projekt, Versions-DB) läuft unter `OpennessWriteLock`. Ohne Sperre: abbrechen, nicht warten ohne Ende.
- **MUSS:** Anbinden nur über `TiaSession` (keine Annahme „erster Prozess“).
- **MUSS:** Import sperrt F-Bausteine, know-how-geschützte Bausteine, Instanz-DBs und die `ImportDenyList`. Einzige Ausnahme: Ein DB, der auf einem PLC-Datentyp (UDT) beruht, darf hinein, solange er im Projekt noch nicht existiert. Neue Importwege übernehmen diese Sperren aus `ImportService`.
- **MUSS:** Kein Export überschreibt Master-Dateien, die noch nicht in TIA sind. Neue Exportwege gehen über `ExportGuard`. `--force-origin` bzw. die GUI-Rückfrage sind die einzigen Ausnahmen.
- **MUSS:** Kein stilles Löschen im Master. Fehlt ein Baustein im Export (inkonsistent, nicht übersetzt), meldet das Werkzeug ihn, statt die Datei zu löschen.
- **SOLL:** Openness-Ausnahmen am Rand fangen (Dienst-Ebene), mit Objektpfad melden, nicht schlucken. `catch (Exception)` nur mit Meldung im Ergebnis oder Log.

## 3. CLI `nsvci`

- **MUSS:** Ausgabe auf stdout ist JSON (UTF-8 ohne BOM). Text für Menschen nur auf stderr.
- **MUSS:** Exit-Codes bleiben stabil: 0 ok · 1 Fehler (Compile/Import) · 2 verweigert (Guard, Sperre) · 3 keine TIA-Verbindung/kein Projekt · 4 falscher Aufruf.
- **MUSS:** Schreibende Befehle sind ohne `--apply` ein Probelauf und ändern nichts.
- **MUSS:** Änderungen an Befehlen, Optionen, JSON-Feldern oder Exit-Codes auch in der README (Abschnitt Command line) nachziehen.
- **SOLL:** Neue JSON-Felder nur anhängen, bestehende nicht umbenennen.

## 4. Namen und Stil

- **MUSS:** Typen, Methoden, Eigenschaften, Konstanten in PascalCase. Private Felder `_camelCase`. Lokale Variablen und Parameter camelCase.
- **MUSS:** Code, Bezeichner und Kommentare auf Englisch. Texte für den Nutzer (GUI, Log) auf Deutsch.
- **MUSS:** `Nullable` und `ImplicitUsings` bleiben aus (wie in den `.csproj`). `using`-Zeilen ausschreiben.
- **SOLL:** Klassen `sealed`, wenn nicht zum Ableiten gedacht. Reine Helfer `static`.
- **SOLL:** Methoden kurz halten; eine Methode, eine Aufgabe. Ab etwa 60 Zeilen aufteilen.
- **SOLL:** Keine neuen NuGet-Pakete ohne Rückfrage. net48 bleibt (Openness V20).

## 5. Kommentare

- **MUSS:** Kommentare erklären das **Warum**, nicht das Was. Vorbild: `OpennessWriteLock`, `ExportGuard` (Anlass mit konkretem Vorfall).
- **SOLL:** Über jeder öffentlichen Klasse ein kurzer Block: wozu, und welche Falle sie verhindert.
- **SOLL:** Keine auskommentierten Code-Reste. Git hat den Verlauf.

## 6. Tests

- **MUSS:** Logik ohne TIA (Reihenfolge, Routing, Guard-Entscheidung, Formatierung, Ergebnis-Modelle) bekommt xUnit-Tests in `TiaNsvci.Core.Tests`. `dotnet test` im Testordner muss grün sein.
- **MUSS:** Ein Fehler, der echte Daten gefährdet hat (Überschreiben, Löschen), bekommt einen Test, der ihn nachstellt.
- **SOLL:** Openness-Teile live gegen das Projekt prüfen und im HANDOFF unter „Geprüft“ / „Nicht geprüft“ festhalten.
- Bauen in einen Scratch-Ordner, wenn die laufende App `bin\Debug` sperrt.

## 7. Git und Doku

- **MUSS:** Commit-Präfix wie im Verlauf: `feat:`, `fix:`, `perf:`, `refactor:`, `docs:`, `chore:`. Text auf Englisch.
- **MUSS:** Nach jedem Commit `git push` (Branch `master`, GitHub privat).
- **MUSS:** Sichtbares Verhalten geändert → `HANDOFF.md` neuer Abschnitt „Neu (Datum)“: was, warum, geprüft, nicht geprüft.
- **SOLL:** Ein Commit je Thema.

## 8. Prüfliste für Reviews

1. Liegt neue Logik im Core und nutzen GUI und CLI denselben Weg?
2. Schreibt etwas ins TIA-Projekt ohne `OpennessWriteLock`?
3. Kann ein Export Master-Änderungen überschreiben oder Dateien löschen?
4. Sind Import-Sperren (F, Know-how, Instanz-DB, Deny-List) für neue Wege aktiv?
5. CLI: JSON nur auf stdout, Exit-Codes unverändert, Probelauf ohne `--apply`, README (Command line) nachgezogen?
6. Werden Ausnahmen gemeldet statt geschluckt?
7. Gibt es Tests für die TIA-freie Logik, und sind sie grün?
8. HANDOFF nachgezogen?
