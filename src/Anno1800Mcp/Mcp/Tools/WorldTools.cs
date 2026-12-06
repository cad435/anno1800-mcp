using System.ComponentModel;
using Anno1800Mcp.Core;
using ModelContextProtocol.Server;

namespace Anno1800Mcp.Mcp.Tools;

/// <summary>
/// Werkzeuge auf Basis der Hook-DLL (Speicher lesen, deterministischer Leseweg aus docs/Hook_Konzept.md):
/// Welt-Überblick und 2D-Export einer Insel mit Gebäuden, Straßen und Schienen.
/// </summary>
[McpServerToolType]
public sealed class WorldTools(AppServices services)
{
    private static readonly TimeSpan CacheAge = TimeSpan.FromSeconds(30);

    [McpServerTool(Name = "world_overview", ReadOnly = true)]
    [Description("Liest den Weltzustand direkt aus dem Spielspeicher (Hook-DLL, ~6 s): alle Sessions mit Kartengröße und "
        + "Straßen-Tiles, alle besiedelten Inseln (AreaID, Name, Anzahl Gebäude, Schienen-Tiles). Die AreaID ist die Eingabe "
        + "für island_export. Funktioniert für alle Sessions, auch nicht aktive.")]
    public async Task<string> WorldOverview(
        [Description("Neu aus dem Spiel lesen statt eines bis zu 30 s alten Abzugs.")] bool refresh = false,
        CancellationToken ct = default)
    {
        services.Log.Add("MCP", "world_overview");
        try
        {
            var world = await services.World.GetAsync(refresh ? TimeSpan.Zero : CacheAge, ct);
            var byArea = world.Objects.GroupBy(o => o.AreaId).ToDictionary(g => g.Key, g => g.Count());
            var sized = world.Objects.Where(o => services.GameData.Building(o.Guid) is not null)
                .GroupBy(o => o.AreaId).ToDictionary(g => g.Key, g => g.Count());
            var sessions = world.Sessions.Values.OrderBy(s => s.SessionId).Select(s => new
            {
                sessionId = s.SessionId,
                guid = s.Guid,
                name = services.GameData.Name(s.Guid),
                mapSize = $"{s.Width}x{s.Height}",
                streetTiles = s.Tiles.Count(b => b is 0x0A or 0x0B or 0x0C or 0x0D or 0x0F),
                islands = byArea.Where(kv => WorldSnapshot.Session(kv.Key) == s.SessionId && WorldSnapshot.AreaIndex(kv.Key) >= 1)
                    .OrderByDescending(kv => kv.Value)
                    .Select(kv => new
                    {
                        areaId = kv.Key,
                        island = WorldSnapshot.Island(kv.Key),
                        name = services.IslandNames.Get(kv.Key),
                        objects = kv.Value,
                        buildings = sized.GetValueOrDefault(kv.Key),
                        railTiles = world.Rails.TryGetValue(kv.Key, out var r) ? r.Count : 0,
                    }),
            });
            return ToolJson.Serialize(new
            {
                time = world.Time,
                objects = world.Objects.Count,
                sessions,
                hint = "Inselnamen kommen aus der Lua-Bridge (nur für bereits besuchte Sessions bekannt). buildings = Objekte mit "
                    + "bekannter Grundfläche; Areas mit vielen objects, aber 0 buildings sind keine Siedlungen (z. B. Deko/NPC). "
                    + "Eigene Siedlungen sind nicht immer Area-Index 1 (Enbesa: Index 2).",
            });
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or InvalidDataException or TimeoutException)
        {
            return ToolJson.Serialize(new { ok = false, error = ex.Message });
        }
    }

    [McpServerTool(Name = "island_export", ReadOnly = true)]
    [Description("2D-Export einer Insel aus dem Spielspeicher: PNG, Textkarte (1 Zeichen = 1 Tile, für Agenten), JSON "
        + "(Gebäude mit Position/Größe, Straßen, Schienen) und Anno-Designer-Layout (.ad). Straßen und Schienen kommen aus "
        + "dem Raster der Session bzw. der Schienenmenge der Insel. Liefert die Dateipfade; mit includeMap auch die Textkarte.")]
    public async Task<string> IslandExport(
        [Description("AreaID der Insel (aus world_overview). Alternativ islandName.")] int? areaId = null,
        [Description("Inselname (Teilstring, z. B. 'Saint'), wenn areaId fehlt.")] string? islandName = null,
        [Description("Zielordner. Standard: %LOCALAPPDATA%\\Anno1800Mcp\\exports")] string? outputDir = null,
        [Description("Textkarte direkt in der Antwort mitliefern (kann groß sein, ~60 000 Zeichen bei einer Hauptinsel).")] bool includeMap = false,
        [Description("Neu aus dem Spiel lesen statt eines bis zu 30 s alten Abzugs.")] bool refresh = false,
        CancellationToken ct = default)
    {
        services.Log.Add("MCP", $"island_export area={areaId?.ToString() ?? "-"} name={islandName ?? "-"}");
        try
        {
            var world = await services.World.GetAsync(refresh ? TimeSpan.Zero : CacheAge, ct);
            int aid;
            if (areaId is { } given) aid = given;
            else if (!string.IsNullOrWhiteSpace(islandName))
                aid = IslandDirectory.Resolve((await services.Islands.GetAsync(false, ct)).Islands, islandName).AreaId;
            else throw new ArgumentException("areaId oder islandName angeben (siehe islands_list).");
            var name = services.IslandNames.Get(aid);
            var session = world.Sessions.TryGetValue(WorldSnapshot.Session(aid), out var g) ? services.GameData.Name(g.Guid) : $"Session {WorldSnapshot.Session(aid)}";
            var dir = outputDir ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Anno1800Mcp", "exports");
            var prefix = Safe($"{DateTime.Now:yyyy-MM-dd_HHmmss}_{session}_{name ?? "Insel " + WorldSnapshot.Island(aid)}_area{aid}");
            var result = IslandExporter.Export(world, services.GameData, aid, name, dir, prefix);
            services.Log.Add("MCP", $"island_export -> {result.Png}");
            return ToolJson.Serialize(new
            {
                ok = true,
                sessionName = session,
                result,
                map = includeMap ? File.ReadAllText(result.Text) : null,
            });
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or IOException or InvalidDataException or TimeoutException)
        {
            return ToolJson.Serialize(new { ok = false, error = ex.Message });
        }
    }

    private static string Safe(string s)
    {
        var bad = Path.GetInvalidFileNameChars();
        return new string(s.Select(c => bad.Contains(c) || c == ' ' ? '_' : c).ToArray());
    }
}
