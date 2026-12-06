# Idee: „CityFlow“, ein Zoning-Mod für Anno 1800

Stand: 2026-11-30, Ideenskizze, nichts davon gebaut. Eigenständiger Mod, unabhängig vom MCP-Server
(nutzt aber dieselbe Technik: Lua-Bridge + externe App).

## Vorbild

[Placemaker](https://github.com/jackwrichards/placemaker) für Cities: Skylines II: Fläche markieren,
Typ und Stil wählen, Vorschau, bauen (Straßen, Parkplätze, Parks, Läden). Getrennt in einen reinen Planer
(`Core/`, testbar ohne Spiel) und eine Spielschicht (`Game/`, Harmony-Patches, ECS).
Anno 1800 hat **keine** Code-Mod-Schnittstelle wie CS2. Die Spielschicht muss hier über die Lua-API
(und notfalls UI-Automation) laufen.

## Spielidee

1. Der Spieler legt eine **Zone** fest (Polygon auf der Insel) und darin einen **Kern**, z. B. einen Marktplatz.
2. Er gibt nur noch Ziele vor: „120 Häuser, davon 40 auf Handwerker upgraden“.
3. Der Mod **gießt** Straßen und Wohnhäuser in die Zone: Blockraster um den Kern, Hausgruppen passend zu
   den Einzugsbereichen.
4. **Sonderbauten** (Kirche, Wirtshaus, Schule, Varieté, Monumente …) setzt der Spieler weiter von Hand. Kommt
   einer dazu oder wird einer versetzt, **fließt die Stadt drumherum**: Häuser und Straßen ordnen sich neu,
   die **aktuellen Stufen bleiben erhalten**.
5. Einzugsbereiche (Markt, Wirtshaus, Kirche …) werden mitgeplant: Der Mod meldet Häuser außerhalb und schlägt
   Standorte vor.

## Wie das in Anno 1800 gehen könnte

| Baustein | Möglicher Weg | Stand |
|---|---|---|
| Zone + Ziele speichern | App (GUI) zeichnet die Zone auf einer Inselkarte. Speichern in der App, Zuordnung über AreaID | Idee |
| Bestand lesen | Lua-Bridge: Objekte der Area scannen (GUID, Typ, Stufe, Bewohner), schon im MCP-Projekt erprobt | **geht** (Scan ~40 ms/Insel) |
| Positionen/Raster lesen | Objektposition und -drehung, Tile-Belegung (Terrain, Küste, Fruchtbarkeit) | offen: Lua-Felder suchen, sonst Spielstand-Parser |
| Häuser/Straßen bauen | `session.executeBuildModeEvent`, `executeBuildStreetEvent` (Bau-Ereignisse) | offen: Signaturen unklar, erst erforschen |
| Häuser verschieben **mit Stufe** | Anno-1800-**Verschiebe-Modus** (`ts.BuildMode.IsMoveMode`, `CBuildModeObject.IsMove`). Verschieben behält Bewohner und Stufe | offen: per Event auslösbar? |
| Abriss | `session.killGameObject`, `destroySelectionNextGametick` | vorhanden, ungetestet |
| Upgraden | Spiel-Upgrade-Mechanik (Ware/Bedürfnisse), evtl. Blaupausen-Modus als „Platzhalter“ | offen |
| Planer | Reiner Algorithmus in der App (C#): Blockraster, Einzugsbereiche, Ringe um den Kern, Konfliktlösung | unabhängig vom Spiel baubar und testbar |

## Planer (Kern der Idee)

- Eingabe: Zonenpolygon, feste Objekte (Kern, Sonderbauten, Küste, Fremdgebäude), Ziele (Anzahl Häuser je Stufe).
- Raster: Anno-Tiles. Wohnhäuser 3×3, Straßen 1 Tile. Blöcke z. B. 2×N Häuser zwischen Straßen.
- Layout um den Kern: Ringe oder Achsen. Einzugsbereiche als harte Nebenbedingungen (jedes Haus im Radius von
  Markt/Wirtshaus/Kirche …).
- **Fließen** statt Neubau: Die Zuordnung „altes Haus → neue Position“ als Matching (minimaler Gesamtweg).
  Höhere Stufen bevorzugt nahe am Kern. Pro Haus genau ein Verschiebe-Vorgang, damit die Stufe bleibt.
- Ausführung in Schritten (wenige Häuser pro Tick), jederzeit abbrechbar, mit Vorschau und Undo-Liste.

## Risiken / offene Fragen

- Lassen sich Bau- und Verschiebe-Aktionen überhaupt per Lua auslösen, oder nur über Maus-/UI-Eingaben?
  Davon hängt alles ab. **Erster Spike:** ein Haus per Lua verschieben.
- Mehrspieler: Bau-Ereignisse müssen synchron laufen. Vorerst nur Einzelspieler.
- Kosten/Baumaterial: Verschieben ist in Anno kostenlos. Neubau kostet, und fehlendes Material bricht ab.
- Performance: viele Bauaktionen auf einmal → in kleinen Paketen über mehrere Ticks.

## Nächste Schritte (falls das Projekt startet)

1. Spike A: Position und Drehung eines Gebäudes per Lua lesen.
2. Spike B: ein Gebäude per Lua verschieben (Verschiebe-Modus/Build-Event), danach Stufe und Bewohner prüfen.
3. Spike C: ein Straßenstück per `executeBuildStreetEvent` bauen.
4. Erst wenn A–C gehen: Planer in C# (ohne Spiel testbar), danach GUI mit Zonen-Editor.
