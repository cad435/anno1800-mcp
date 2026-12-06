# Konzept Anno1800_MCP

## Ziel

Claude Code soll über MCP-Tools fragen können:
- Welche Inseln, Gebäude und Tiles gibt es, was liegt in welchem Lager / welches Item in welchem Gebäude?
- Welche Handelsrouten gibt es, welche Waren fließen wohin, wo staut es sich?
- Wie viele Einwohner je Stufe, welche Bedürfnisse sind (nicht) erfüllt, wo fehlt was?
- Welche Mods braucht ein Spielstand, und welche fehlen gerade?

## Architektur (Entscheidung 2026-11-29)

- **Live-Daten haben Vorrang.** Der Spielstand ist nur Ergänzung (Raster, vollständige Bestände).
- **Eigene GUI-Anwendung**, die neben dem Spiel läuft: Avalonia 12 + CommunityToolkit.Mvvm,
  `net10.0-windows` (wie BOMPanelizer/JlcBomMerger).
- Die GUI enthält den **MCP-Server als HTTP-Endpunkt** (Kestrel + `ModelContextProtocol.AspNetCore`,
  Streamable HTTP auf `127.0.0.1:<port>/mcp`). In Claude Code eintragen mit
  `claude mcp add --transport http anno1800 http://127.0.0.1:<port>/mcp`.
- Die GUI zeigt den Verbindungsstatus zum Spiel, die letzten Live-Daten und ein Log der MCP-Aufrufe.

```
Anno1800.exe ── Lua-Bridge-Mod (system.start-Schleife, ~100 ms Tick)
                   │  Datei-IPC: snapshot.json / cmd.lua → result.json
                   ▼
              Anno1800_MCP (GUI) ── assets.xml (GUID → Namen, Ketten, Bedürfnisse)
                   │            └─ Spielstand-Parser (optional)
                   ▼ HTTP /mcp
              Claude Code
```

## Datenquellen (nach Aufwand sortiert)

### 1. Statische Spieldaten: `assets.xml` (+ Mods)
- Liegt in den RDA-Archiven (`maindata\*.rda`), entpacken mit RDAExplorer/RdaConsole oder eigenem Reader.
- Mods per `annomod patch 1800 …` (jakobharder/anno1800-mod-loader) auf `assets.xml` anwenden.
- Liefert: GUID → Name, Produktionsketten, Bedürfnisse je Bevölkerungsstufe, Item-Effekte.
- Ohne die GUID-Auflösung sind alle anderen Daten nur Zahlen.

### 2. Spielstand-Parser (`.a7s`)
- `.a7s` = RDA-Container, darin FileDB-Binärdaten (anno-mods/FileDBReader, C#, mit Interpreter-Dateien).
- Vollständiger Zustand: Inseln, Raster, Gebäude, Lager, Items, Routen, Schiffe, Bevölkerung.
- Nur lesend, keine Hooks, nichts kann kaputtgehen. Verzögerung = Autosave-Intervall (bei dir 5 min).
- Aufwand: Struktur der Savegame-FileDB verstehen (Community hat Teile davon dokumentiert).

### 3. Live-Bridge per Lua-Mod
- Das Spiel hat eine interne Lua-API (`ts.*` TextSources, `session.*`, Konsole per Mod).
- Ein eigener Mod („MCP Bridge“) führt per Trigger regelmäßig ein Lua-Skript aus:
  - schreibt einen JSON-Snapshot per `io.open` in eine Datei → MCP-Server liest ihn
  - liest optional eine Befehlsdatei und führt sie aus → Tool `anno_lua_eval` (REPL)
- Vorteil: live, über den offiziellen Mod-Loader, keine Exe-Patches.
- **Bestätigt aus Community-Quellen** (Serpens66 SharedMods, `research/serp66-sharedmods/Documentation/lua/`):
  - Angepasstes **Lua 5.3**. `load()` geht (also echte Eval-Konsole), `io.open(…, "r")` liest Dateien,
    `os.clock`, `os.date`, `os.getenv` sind da.
  - `system.start(fn, name)` startet eine Koroutine, die bei **jedem Spieltick (~100 ms bei Normaltempo)**
    fortgesetzt wird → dauerhafte Bridge-Schleife möglich. Threads werden beim Verlassen des Spiels
    gestoppt (außer der Name enthält `NoStopGameLeft`).
  - Gestartet wird per `ActionExecuteScript` aus einem Trigger (z. B. beim Betreten einer Session).
- **Einschränkungen laut Doku:**
  - `session.*` sieht nur die aktive Session des lokalen Spielers.
  - `ts.GetGameObject(OID)` liest auch sessionübergreifend, aber nicht jedes Feld.
  - Listen- und Vektor-Rückgaben sind aus Lua nur über einen Umweg („Textembed“) erreichbar.
  - Werte direkt nach einem Schreibbefehl sind erst ein paar Ticks später gültig.
- Offen (im Spiel prüfen):
  - Läuft der Tick weiter, wenn das Spiel pausiert ist?
  - Wie kommt man an alle Gebäude/Lager aller Inseln (sessionübergreifend)?
  - Statistik-Daten (Produktion, Bevölkerung, Lager, Schiffe): welche `ts.*`-Wege gibt es?
  - Performance: wie groß darf ein Snapshot pro Tick sein, ohne das Spiel zu bremsen?
- Vorbild: Anno 117 hat einen offiziellen `/pipe`-Startparameter (Statistik-Daten über eine
  Named Pipe, anno-mods/anno117-game-connector). **Prüfen, ob die Anno-1800-Exe etwas Ähnliches hat.**

### 4. Notfalls: Speicher lesen / DLL-Hook
- Wie der alte xforce-Loader: Proxy-DLL + Signatur-Scan + Detours (meow-hook / MinHook).
- Nur falls 1–3 nicht reichen. Bricht bei Updates, viel Reverse Engineering.

## MCP-Server

- C# / .NET, stdio, offizielles `ModelContextProtocol`-SDK. Passt zu FileDBReader und RDA-Readern (beide C#).
- Erste Tool-Ideen:
  - `game_status`, `list_islands`, `island_overview` (Einwohner je Stufe, Bedürfniserfüllung)
  - `production_balance` (Insel/Ware: Produktion vs. Verbrauch)
  - `storage` (Insel), `building_items` (Gebäude → Items)
  - `trade_routes` (Routen, Waren, Schiffe, Leerlauf), `find_bottlenecks`
  - `lua_eval` (nur mit Live-Bridge)
  - `mods_required` (Spielstand → Mods), `mods_restore_plan` (Abgleich mit installiert)

## Mod-Wiederherstellung

Quellen, die schon vorhanden sind:
1. `mod-loader.log`: exakte Liste der beim letzten Start geladenen Mods (Name, Version, ModID, Pfad).
2. mod.io `state.json`: alle Abos mit Name, Version, `profile_url` und Download-Info.
3. Spielstand: speichert er die aktiven Mods? → beim Zerlegen prüfen.

Wiederherstellen: am einfachsten im Spiel über den mod.io-Browser neu abonnieren. Automatischer
Download geht über die mod.io-API, braucht aber einen API-Key oder ein Login des Users.

## Meilensteine

1. **M0** Projekt, Recherche ✅
2. **M1** GUI-Gerüst mit eingebautem HTTP-MCP-Server (testbar ohne Spiel), Mod-Wiederherstellung als erstes Tool
3. **M2** Lua-Bridge-Mod: Proof of Concept im laufenden Spiel (Snapshot + `lua_eval`); Exe auf eine Pipe o. Ä. untersuchen
4. **M3** Statische Daten: RDA lesen, `assets.xml`, GUID-Namen, Ketten, Bedürfnisse
5. **M4** Live-Tools: Inseln, Lager, Bevölkerung, Routen, Engpässe
6. **M5** Spielstand-Parser als Ergänzung (Raster, vollständige Bestände)
