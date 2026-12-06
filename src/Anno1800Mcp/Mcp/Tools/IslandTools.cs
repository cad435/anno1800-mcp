using System.ComponentModel;
using System.Text.Json;
using Anno1800Mcp.Core;
using ModelContextProtocol.Server;

namespace Anno1800Mcp.Mcp.Tools;

/// <summary>Kleine, gezielte Insel-Abfragen: Liste der bekannten Inseln und Details zu einer Insel (per Name oder AreaID).</summary>
[McpServerToolType]
public sealed class IslandTools(AppServices services)
{
    private GameData Data => services.GameData;

    [McpServerTool(Name = "islands_list", ReadOnly = true)]
    [Description("Kurze Liste der bekannten Inseln: Name, AreaID, Session, Anzahl Gebäude, eigene Insel ja/nein, Schienen. "
        + "Schnell und klein (Speicher-Abzug + Besitzerprüfung, 5 min gecacht). Namen/AreaIDs daraus für island_info, "
        + "island_storage und island_export verwenden.")]
    public async Task<string> IslandsList(
        [Description("Nur eigene Inseln (Standard). false = auch KI/Händler/NPC-Areas mit Gebäuden.")] bool ownOnly = true,
        [Description("Nur diese Session (Name oder Teil davon, z. B. 'Neue Welt', 'Enbesa').")] string? session = null,
        [Description("Mindestzahl Gebäude; kleinere Inseln (Außenposten, Ölplattformen …) werden nur gezählt. 0 = alle.")] int minBuildings = 50,
        [Description("Neu aus dem Spiel lesen statt Cache.")] bool refresh = false,
        CancellationToken ct = default)
    {
        services.Log.Add("MCP", $"islands_list own={ownOnly} session={session ?? "*"}");
        try
        {
            var (islands, _, luaError) = await services.Islands.GetAsync(refresh, ct);
            var matching = islands
                .Where(i => !ownOnly || (luaError is null ? i.Own == true : i.Own != false))   // ohne Bridge: Besitz unbekannt, alle zeigen
                .Where(i => session is null || i.SessionName.Contains(session, StringComparison.OrdinalIgnoreCase))
                .ToList();
            var small = matching.Where(i => i.Buildings < minBuildings).ToList();
            var list = matching.Where(i => i.Buildings >= minBuildings)
                .Select(i => new
                {
                    name = i.Label,
                    areaId = i.AreaId,
                    session = i.SessionName,
                    buildings = i.Buildings,
                    own = i.Own,
                    railTiles = i.RailTiles > 0 ? i.RailTiles : (int?)null,
                    activeSession = i.Active ? true : (bool?)null,
                })
                .ToList();
            return ToolJson.Serialize(new
            {
                count = list.Count,
                islands = list,
                smallerIslands = small.Count > 0
                    ? $"{small.Count} weitere mit < {minBuildings} Gebäuden ({string.Join(", ", small.GroupBy(i => i.SessionName).Select(g => $"{g.Key}: {g.Count()}"))}) – minBuildings=0 zeigt alle"
                    : null,
                note = luaError is null
                    ? null
                    : "Lua-Bridge nicht erreichbar → Besitz unbekannt (own = null), Namen nur aus dem Cache. " + luaError,
            });
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or InvalidDataException or TimeoutException)
        {
            return ToolJson.Serialize(new { ok = false, error = ex.Message });
        }
    }

    [McpServerTool(Name = "island_info", ReadOnly = true)]
    [Description("Details zu EINER Insel (Name oder AreaID, auch in nicht aktiven Sessions): Einwohner je Stufe mit "
        + "Zufriedenheit/Auszug, Produktionsgebäude mit Produktivität und Problemen (Lager voll, kein Lagerhaus in Reichweite, "
        + "fehlende Fruchtbarkeit, pausiert), Gebäude nach Art, Straßen- und Schienen-Tiles. Liest nur die Gebäude dieser Insel.")]
    public async Task<string> IslandInfo(
        [Description("Inselname (Teilstring) oder AreaID, siehe islands_list.")] string island,
        [Description("Produktionsgebäude einzeln je Typ auflisten (sonst nur die mit Problemen).")] bool allFactories = false,
        CancellationToken ct = default)
    {
        services.Log.Add("MCP", $"island_info {island}");
        try
        {
            var (islands, snap, _) = await services.Islands.GetAsync(false, ct);
            var info = IslandDirectory.Resolve(islands, island);

            // Gebäude nach Art (Speicher) und Straßen im Bereich der Insel (Session-Raster)
            var objs = snap.Objects.Where(o => o.AreaId == info.AreaId).ToList();
            var kinds = objs.GroupBy(o => IslandExporter.KindOf(Data.Template(o.Guid) ?? "?").Text)
                .OrderByDescending(g => g.Count()).ToDictionary(g => g.Key, g => g.Count());
            int streetTiles = 0;
            if (snap.Sessions.TryGetValue(info.Session, out var grid) && objs.Count > 0)
            {
                int x0 = (int)objs.Min(o => o.X) - 10, x1 = (int)objs.Max(o => o.X) + 10;
                int z0 = (int)objs.Min(o => o.Z) - 10, z1 = (int)objs.Max(o => o.Z) + 10;
                for (var z = z0; z <= z1; z++)
                    for (var x = x0; x <= x1; x++)
                        if (grid.At(x, z) is 0x0A or 0x0B or 0x0C or 0x0D or 0x0F) streetTiles++;
            }

            // Wohnhäuser + Fabriken gezielt per Lua lesen
            object? economy = null;
            string? luaError = null, dataFrom = null;
            try
            {
                var targets = IslandDirectory.ScanTargets(snap, Data, info.AreaId);
                var scan = await services.Lua.RunJobAsync($"g_McpLib.scanObjects({info.AreaId}, {{{string.Join(",", targets)}}})",
                    TimeSpan.FromSeconds(60), ct);
                if (scan.TryGetProperty("skipped", out _))
                {
                    // Nicht aktive Session: Lua darf dort keine Gebäude lesen → Stand vom letzten Besuch
                    var cached = services.Economy.Get(info.AreaId);
                    if (cached is null)
                        luaError = $"{info.SessionName} ist nicht die aktive Session; Einwohner/Produktion sind nur dort live lesbar "
                            + "und für diese Insel noch nicht gespeichert. Einmal in die Session wechseln.";
                    else
                    {
                        var el = JsonDocument.Parse(cached.ToJsonString()).RootElement;
                        economy = Economy(el, allFactories);
                        dataFrom = $"Stand {cached["cachedAt"]} (letzter Besuch von {info.SessionName})";
                    }
                }
                else
                {
                    services.Economy.Store(info.AreaId, scan);
                    economy = Economy(scan, allFactories);
                    dataFrom = "live";
                }
            }
            catch (Exception ex) when (ex is InvalidOperationException or TimeoutException)
            {
                luaError = ex.Message;
            }

            return ToolJson.Serialize(new
            {
                island = info.Label,
                areaId = info.AreaId,
                session = info.SessionName,
                own = info.Own,
                buildings = info.Buildings,
                streetTiles,
                railTiles = info.RailTiles,
                buildingKinds = kinds,
                economyData = dataFrom,
                economy,
                note = luaError,
            });
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or IOException or InvalidDataException or TimeoutException)
        {
            return ToolJson.Serialize(new { ok = false, error = ex.Message });
        }
    }

    private object Economy(JsonElement scan, bool allFactories)
    {
        static IEnumerable<JsonElement> Arr(JsonElement e, string p) =>
            e.TryGetProperty(p, out var a) && a.ValueKind == JsonValueKind.Array ? a.EnumerateArray() : [];
        static int I(JsonElement e, string p) => e.TryGetProperty(p, out var v) && v.ValueKind == JsonValueKind.Number ? (int)v.GetDouble() : 0;
        static double D(JsonElement e, string p) => e.TryGetProperty(p, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : 0;

        var tiers = Arr(scan, "residences").Where(r => I(r, "houses") > 0).OrderBy(r => I(r, "level")).Select(r => new
        {
            tier = Data.Name(I(r, "level")),
            houses = I(r, "houses"),
            residents = I(r, "residents"),
            capacity = I(r, "max"),
            happinessAvg = Math.Round(D(r, "happinessSum") / I(r, "houses"), 1),
            movingOut = I(r, "movingOut"),
            money = Math.Round(D(r, "money")),
        }).ToList();
        var factories = Arr(scan, "factories").Select(f => new
        {
            building = Data.Name(I(f, "guid")),
            count = I(f, "count"),
            productivityAvgPercent = I(f, "count") == 0 ? 0 : Math.Round(D(f, "prodSum") / I(f, "count") * 100),
            fullOutputStorage = I(f, "fullOutput"),
            noWarehouseInRange = I(f, "noWarehouse"),
            missingFertility = I(f, "noFertility"),
            paused = I(f, "paused"),
        }).ToList();
        var problems = factories.Where(f => f.fullOutputStorage + f.noWarehouseInRange + f.missingFertility + f.paused > 0 || f.productivityAvgPercent < 50).ToList();
        int facCount = factories.Sum(f => f.count);
        return new
        {
            residents = tiers.Sum(t => t.residents),
            tiers,
            productionBuildings = facCount,
            productivityAvgPercent = facCount == 0 ? 0 : Math.Round(factories.Sum(f => f.productivityAvgPercent * f.count) / facCount),
            factoriesWithProblems = problems.OrderByDescending(f => f.count),
            factories = allFactories ? factories.OrderByDescending(f => f.count) : null,
        };
    }
}
