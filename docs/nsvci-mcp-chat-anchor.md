# Import-Protokoll und der Chat-Anker

Jeder **echte** Import in TIA (`apply=true`) – egal ob durch den Bediener im GUI
oder durch eine KI über `nsvci mcp` – wird dauerhaft protokolliert in:

```
<Master-Ordner>\.nsvci\import-log.jsonl
```

Eine JSON-Zeile pro Import, mit Zeitpunkt, Akteur (Bediener/KI), Ursprung,
Projekt/PLC, Dateien, Master-Commit und Compile-Ergebnis. Im GUI zeigt der
Link **Import-Log** das Protokoll an (neueste zuerst). Das Protokoll ist reine
Nachvollziehbarkeit, keine Revisionssicherheit: der Ursprung wird von der KI
selbst deklariert.

## Woher der Import kam

Für KI-Importe setzt das Modell beim `nsvci_import` ein Pflicht-Feld `origin` –
ein kurzer Klartext (Projekt + Chat-Thema + was geändert wurde). Das allein
reicht schon, um grob nachzuvollziehen, woher eine Änderung kam.

## Der Chat-Anker (optional)

Damit man vom Logeintrag **zurück zum exakten Chat** springen kann, kann die KI
zusätzlich `sessionId` und `transcript` (den Pfad zur Chat-Transkript-Datei)
mitgeben. Der MCP-Server bekommt diese Information aber nicht von selbst – Claude
Code gibt sie dem Server nicht. Einzig ein **SessionStart-Hook** kann sie in den
Kontext des Modells legen, das sie dann als Argumente weiterreicht.

### Einrichtung (Claude Code, Windows)

In die `settings.json` von Claude Code (benutzer- oder projektweit):

```json
{
  "hooks": {
    "SessionStart": [
      {
        "hooks": [
          {
            "type": "command",
            "command": "powershell -NoProfile -Command \"$j=[Console]::In.ReadToEnd()|ConvertFrom-Json; Write-Output ('nsvci: when you call nsvci_import, also pass sessionId=' + $j.session_id + ' and transcript=' + $j.transcript_path + ' so the import links back to this chat.')\""
          }
        ]
      }
    ]
  }
}
```

Der Hook liest die SessionStart-Eingabe (`session_id`, `transcript_path`) und
gibt einen Satz aus, der dem Modell sagt, diese Werte beim Import mitzugeben.

### Hinweise

- **Opt-in.** Ohne den Hook bleiben `sessionId`/`transcript` leer; der Eintrag
  hat dann nur den Klartext-`origin` (kein maschineller Sprung zum Chat).
- Der **Transkriptpfad ist pro Rechner lokal** – er zeigt auf die
  Chat-Datei auf dem Rechner, auf dem der Import lief.
- Das Modell deklariert den Ursprung selbst; der Hook liefert nur die Werte.
