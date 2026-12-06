# Direkter Hook – Konzept (Stand 2026-11-30)

Ziel: Was die Lua-Bridge nicht kann, liefert ein nativer Zugriff: **Positionen/Raster** (2D-Export),
**Bauen/Verschieben** (Layout zurückschreiben, „optimiere eine Stadt“), später Kamera (SpaceMouse).
Nur Einzelspieler. Der Kopierschutz der Exe wird nicht angefasst.

## Grundlagen aus den Referenzen

| Quelle | Übernommen |
|---|---|
| [xforce/anno1800-mod-loader](https://github.com/xforce/anno1800-mod-loader) | Einstieg über **Proxy-`python35.dll`** (Original → `python35_ubi.dll`, alle Exporte weitergeleitet, `python_forward.def`). In `DllMain` Import `GetProcAddress` umbiegen → Hooks setzen, sobald das Spiel initialisiert. Funktionen per **Byte-Signatur** finden (`meow_hook::pattern`), Detours mit `MH_STATIC_DETOUR`. |
| [egomeh/anno1800-scripting-api](https://github.com/egomeh/anno1800-scripting-api) | **Komponenten-Zugriff** `get_anno_component(obj, id)` = virtueller Aufruf `[vtable+0x18]`, IDs 0..2047. **Position** eines Objekts bei `+0x40` (x), `+0x48` (y), `+0x4C` (Drehung). Produktion: Ausgabe `+0x180`, Zykluszeit `+0x210`, Verbrauchsliste `+0x160/+0x168`. Insel: Name-ID `+0x140`, Besitz-Flag `+0x4e`. **Tick-Hook** (`SessionTickHook`): Anfragen werden im Spiel-Thread abgearbeitet (thread-sicher). Daten: `GameState`, `AssetNameDatabase`, `FunctionGUIDToName`, `FunctionMoveObjects`. Offsets gelten für Steam/Epic 2024 → für die Ubisoft-Version neu finden. |

## Befunde zur eigenen Exe (Ubisoft Connect, TimeDateStamp 1731334369)

- `python35.dll` wird fest importiert (141 Funktionen) → Proxy-Einstieg möglich.
- Geschützt: `.xtls` (82 MB, Entropie 6,5) vor `.text` (16 MB), dazu `.xcode/.xtext/.xpdata` → Anti-Tamper (vermutlich Denuvo).
  Normale Spiellogik liegt in `.text` und ist per Signatur auffindbar. Inline-Hooks gingen bei xforce. Risiko: überwachte
  Funktionen → Absturz. Gegenmittel: Hardware-Breakpoints (egomeh) oder VMT-Hooks statt Code-Patches.
- Viele Funktionsnamen als Log-Strings in der Exe (`rdgs::CAreaFestivalManager::StartFestival` …) → Funktionen über
  String-Querverweise finden statt über fremde Offsets.

## Ergebnisse 2026-11-30 (Proxy-DLL läuft, Positionen gefunden)

- Proxy-`python35.dll` (Stufe 1) läuft im Spiel, Pipe `\\.\pipe\anno1800mcp` antwortet (`ping/ptr/read`).
  Der Kopierschutz hat die getauschte DLL nicht beanstandet.
- Lua-Userdata von `session.getObjectByID` enthält **keinen Zeiger**, sondern ein Handle (+0x00) und einen Wert (+0x08).
- **Spielobjekt-Layout** (über OID-Speichersuche gefunden, an Haus und Holzfällerhütte bestätigt):

  | Offset | Inhalt |
  |---|---|
  | +0x00 | vtable = Exe-Basis + **0x510A730** (alle Spielobjekte gleich) |
  | +0x08 | GUID (u32) |
  | +0x28 | OID (u64, `AreaID<<32 \| ObjectID`) |
  | +0x40 / +0x44 / +0x48 | x / Höhe / z (float, Tile-Einheiten, Position = Gebäudemitte) |
  | +0x4C | Drehung (Bogenmaß, fast immer Vielfache von π/2) |

- **Welt-Schnappschuss** (`tools/world_snapshot.py`): Speicher nach der vtable durchsuchen → 80.720 Objekte, 291 Areas,
  alle Sessions, 50 s von außen (in der DLL deutlich schneller möglich). AreaIndex 0 = Natur-/Session-Ebene.
- **2D-Export** (`tools/island_export.py`): PNG + Anno-Designer-Layout (.ad v4). Größen aus Anno-Designer-Presets
  (`Guid` → `BuildBlocker`, 944 Anno-1800-Gebäude). Straßen sind **keine** Objekte (eigenes Raster, noch offen).

## Tile-Raster / Straßen (gefunden 2026-11-30 per Vorher-Nachher-Vergleich am Bankhaus)

- Straßen sind **keine Objekte**, sondern stehen in einem **Tile-Raster, 1 Byte pro Tile**.
- Raster in **Blöcken zu 16×16 Tiles**. Block-Datensatz = 272 Bytes: 16 Bytes Kopf + 256 Bytes Tiles (Zeile für Zeile,
  Tile (r, c) → x = Block-x·16 + c, z = Block-z·16 + r). Kopf: Bytes 8–11 Prüfsumme/Hash, Bytes 13–14 fortlaufende
  Block-ID (u16), Byte 15 Flags. Blöcke liegen in Pools, **nicht** in Kartenreihenfolge.
- **Zeigertabelle**: 128 Zeiger pro Zeile, jeder zeigt auf die Tiles (Datensatz + 16) eines Blocks, 0 = leer.
  Session Alte Welt (Saint Sére): Kartenblock = (Spalte − 32, Zeile + 43), kalibriert gegen alle Gebäudeflächen.
  Tabellenadresse bisher von Hand gefunden (Zeiger auf bekannte Blöcke) → muss noch automatisch gefunden werden.
- Tile-Werte: `0x0A` = **Feldweg** (frisch gebautes Feldweg-Stück am Bankhaus), `0x0B` = **Pflasterstraße**,
  `0x02`, `0x05`, `0x06`, `0x03`, `0x08` = Gebäude-/Belegungsarten (Bedeutung offen), `0x00` = frei.
- Werkzeuge: `tools/memdiff.py` (snap/after/capture/toggles), `tools/read_tilegrid.py` (Raster + Kalibrierung),
  `tools/island_export.py --grid` (Straßen im PNG/.txt/.json).

## Deterministischer Einstieg: Raster und Schienen aller Sessions (2026-11-30, gültig für Exe-TimeDateStamp 1731334369)

RTTI ist vorhanden, die Klassennamen sind aber **verschleiert** (`.?AVOMT` usw.). Kennung und vtable-Offset gelten
nur für diese Exe-Version; nach einem Spiel-Update neu suchen (`tools/find_owner.py`, `tools/npscan.py`).

**Straßen-/Belegungsraster, eins pro Session**

- Klasse `OMT` (vtable **Exe + 0x5072B88**), genau **eine Instanz pro Session** (5 Stück).
- `OMT + 0x30` → Objekt `OOC` (vtable Exe + 0x5070C00): `+0x08 u32 Session-GUID`, `+0x0C u16 Session-ID`
  (= Session-Teil der AreaID/OID).
- `OMT + 0x98` → **Rasterdeskriptor** (eigene 0x28-Byte-Heap-Allokation, ohne vtable):
  `+0x00 u32 Breite (Tiles)`, `+0x04 u32 Blöcke pro Zeile`, `+0x08 u32 Höhe (Tiles)`, `+0x0C u32 (0)`,
  `+0x10 Anfang / +0x18 Ende / +0x20 Kapazität` eines `std::vector<uint8_t(*)[256]>`.
  **Eintrag i = Kartenblock (i mod Blöcke/Zeile, i div Blöcke/Zeile)**, Zeiger auf 256 Tile-Bytes (Zeile für Zeile),
  0 = leerer Block. Prüfung: `Breite == Blöcke/Zeile·16` und `Einträge == Blöcke/Zeile · Höhe/16`.
- Kartengrößen sind **je Session verschieden** (Alte Welt 2048, Neue Welt 2368, Kap Trelawney 1920, Arktis 1920,
  Enbesa 2048) – deshalb scheiterte vorher das Raten einer festen Breite.
- Koordinaten: Tile (x, z) = `Tabelle[(z div 16)·Blöcke/Zeile + x div 16][(z mod 16)·16 + x mod 16]`, direkt in
  Objektkoordinaten (kein Versatz, keine Spiegelung). Gegenprobe: 100 % deckungsgleich mit dem früher
  per Bankhaus-Test kalibrierten Ausschnitt der Alten Welt (928×640 Tiles, 7329 Straßen-Tiles).
- Tile-Werte (Stand): `0x0A` Feldweg, `0x0B` Pflasterstraße, `0x0C`/`0x0D` weitere Straßenarten (selten),
  `0x0F` nur in der Arktis (vermutlich Arktis-Weg), `0x02/0x03/0x05/0x06/0x08` Belegungsarten.
  Das Raster enthält **nicht alle Gebäude** (Abdeckung der Gebäudeflächen 20–72 % je Insel; Felder/Zierelemente fehlen
  vermutlich) → Gebäude weiter aus den Objekten, Straßen aus dem Raster.
- **Irrtum korrigiert:** Das frühere „RGE + 0x180“ war kein RGE-Feld. `RGE` ist nur 0x28 Bytes groß (vtable +
  Vektor + 1 Feld); der Deskriptor der Alten Welt lag zufällig im Heap direkt dahinter. Der 98,8-%-Treffer in der
  Neuen Welt war eine Terrain-Pyramide (256×256 … 16×16, Zellen 8–128 Tiles), kein Straßenraster.

**Session-GUIDs (aus OOC, mit gamedata geprüft):** 180023 Alte Welt, 180025 Neue Welt, 110934 Kap Trelawney,
**180045 Arktis**, **112132 Enbesa**. Die Session-IDs werden pro Spielstand vergeben (hier: 2 Alte Welt, 3 Neue Welt,
4 Arktis, 5 Kap Trelawney, 6 Enbesa) → immer aus OOC lesen, nie fest annehmen.

**Schienen, eine Menge pro Inselbereich**

- Klasse `ONX` (vtable **Exe + 0x5070C50**), **eine Instanz pro Area** (306 im Testspiel): `+0x08 u16 AreaID`.
- `ONX + 0x108` → Container `QQU` (vtable Exe + 0x50D24D0; generische Klasse, 96 Instanzen insgesamt).
  `QQU + 0x70` Anfang, `+0x80` Ende eines Slot-Arrays mit **24-Byte-Slots**:
  `int32 x, int32 z, int16 x, int16 z, u16 0xFFFF, u16 0xFF7F, u32 0, u32 Flags` (Flags: Gleisform/Anschlüsse, offen).
  Unbelegte Slots sind 0. Gültig = Marker `FFFF/FF7F` und `int16 == int32`.
- Testspiel: Alte Welt Inseln 6/7/8/17 (256/512/128/512 Slots), Neue Welt Insel 3 (8 Slots).
- Die früheren „stehengebliebenen“ Schienen waren Reste in freigegebenem Speicher (Musterscan), nicht in der Menge.

**Finden der Instanzen:** ein Durchlauf über den privaten RW-Speicher nach den exakten vtable-Werten (OMT, ONX, Gebäude)
+ Feldprüfungen (OOC-vtable, Deskriptor-Konsistenz, QQU-vtable). Keine Musterheuristik, keine Kalibrierung.
Statische Wurzel aus der Exe (globaler Zeiger) noch nicht gesucht – wäre schneller als der Scan (~6 s in der DLL).

Werkzeuge: `tools/find_owner.py` (Besitzer per Zeigersuche + RTTI), `tools/npscan.py` (schneller Werte-Scan, numpy).

## Stufenplan

1. **Stufe 0 – nur lesen, ohne Injektion** (nächster Test):
   Lua `tostring(session.getObjectByID(oid))` liefert die Userdata-Adresse → App liest per `ReadProcessMemory`
   (nur `PROCESS_VM_READ`) den Objektzeiger und die Position bei `+0x40`. Werkzeug: `tools/memread.py`.
   Klappt das, sind **Positionen live** verfügbar → 2D-Export ohne Spielstand, ohne Spieldateien zu ändern.
2. **Stufe 1 – Proxy-DLL ohne Hooks**: `python35.dll`-Proxy (C++, VS 2026) lädt, protokolliert, öffnet eine Named Pipe
   `\\.\pipe\anno1800mcp` zur App. Ändert nichts am Spiel. Braucht Freigabe: Datei im Spielordner tauschen (mit Backup).
3. **Stufe 2 – Tick-Hook**: eine Spielfunktion pro Tick einhaken (Kandidat: Session-Tick, per Log-String/Signatur gesucht),
   Anfragen aus der Pipe im Spiel-Thread ausführen (Muster egomeh).
4. **Stufe 3 – Aktionen**: Bau-/Verschiebe-Funktionen finden (`FunctionMoveObjects`, Build-Mode-Manager) und gezielt aufrufen.
   Erst Einzelobjekt verschieben → Stufe/Bewohner prüfen (Spike B aus `docs/ideen/Zoning-Mod_CityFlow.md`).

## Sicherheitsregeln

- Spieldateien nur mit Freigabe ändern, immer mit Backup (`python35.dll` → `python35_ubi.dll`), Rückweg dokumentieren.
- Speicher zuerst nur lesen. Schreibende Aktionen nur im Testspiel, nie im Hauptspielstand ohne Sicherungskopie.
- Kein Mehrspieler mit aktivem Hook.
