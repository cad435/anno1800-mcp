using System.Text;
using System.Text.Json;

namespace Anno1800Mcp.Core;

/// <summary>Eine bekannte Insel (Area) mit Gebäuden.</summary>
public sealed record KnownIsland(
    int AreaId, int Session, int Island, int AreaIndex, int SessionGuid, string SessionName, string? Name,
    int Buildings, int RailTiles, bool? Own, bool Active)
{
    public string Label => Name ?? $"Insel {Island} ({SessionName})";
}

/// <summary>
/// Verzeichnis der Inseln: welche Areas Gebäude haben (Speicher-Abzug der Hook-DLL), wem sie gehören und wie sie heißen
/// (Lua-Bridge, Namen nur in der aktiven Session live, sonst aus dem Namens-Cache). Ergebnis einige Minuten gecacht,
/// damit Einzelabfragen klein und schnell bleiben.
/// </summary>
public sealed class IslandDirectory(WorldService world, LuaLibrary lua, GameData data, IslandNames names, ActivityLog log)
{
    private static readonly TimeSpan CacheAge = TimeSpan.FromMinutes(5);
    private readonly SemaphoreSlim _gate = new(1, 1);
    private (DateTime At, List<KnownIsland> List, WorldSnapshot World, string? LuaError)? _cache;

    public async Task<(List<KnownIsland> Islands, WorldSnapshot World, string? LuaError)> GetAsync(bool refresh, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (!refresh && _cache is { } c && DateTime.UtcNow - c.At < CacheAge) return (c.List, c.World, c.LuaError);
            var snap = await world.GetAsync(refresh ? TimeSpan.Zero : CacheAge, ct);

            // Kandidaten: Areas mit Gebäuden bekannter Grundfläche (Area-Index ≥ 1; Index 0 = Natur)
            var candidates = snap.Objects
                .Where(o => WorldSnapshot.AreaIndex(o.AreaId) >= 1 && data.Building(o.Guid) is not null)
                .GroupBy(o => o.AreaId)
                .Select(g => (Aid: g.Key, Count: g.Count(), Samples: Samples(g, data)))
                .ToList();

            Dictionary<int, JsonElement> owners = [];
            string? luaError = null;
            try
            {
                var arg = "{" + string.Join(",", candidates.Select(x => $"{{aid={x.Aid},objs={{{string.Join(",", x.Samples)}}}}}")) + "}";
                var r = await lua.RunJobAsync($"g_McpLib.areaOwners({arg})", TimeSpan.FromSeconds(30), ct);
                if (r.ValueKind == JsonValueKind.Array)
                    foreach (var e in r.EnumerateArray()) owners[e.GetProperty("aid").GetInt32()] = e.Clone();
            }
            catch (Exception ex) when (ex is InvalidOperationException or TimeoutException)
            {
                luaError = ex.Message;  // ohne Bridge: Besitz unbekannt, Namen nur aus dem Cache
            }

            var list = new List<KnownIsland>();
            foreach (var (aid, count, _) in candidates)
            {
                var session = WorldSnapshot.Session(aid);
                var sessionGuid = snap.Sessions.TryGetValue(session, out var g) ? g.Guid : 0;
                bool? own = null;
                var active = false;
                if (owners.TryGetValue(aid, out var o))
                {
                    own = o.TryGetProperty("owner", out var ownerId) && ownerId.ValueKind == JsonValueKind.Number
                        ? o.TryGetProperty("own", out var ow) && ow.ValueKind == JsonValueKind.True
                        : null;   // Stichprobe nicht gefunden: Besitz unbekannt
                    active = o.TryGetProperty("active", out var ac) && ac.ValueKind == JsonValueKind.True;
                    if (o.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String) names.Remember(aid, n.GetString());
                }
                list.Add(new KnownIsland(aid, session, WorldSnapshot.Island(aid), WorldSnapshot.AreaIndex(aid), sessionGuid,
                    sessionGuid != 0 ? data.Name(sessionGuid) : $"Session {session}", names.Get(aid), count,
                    snap.Rails.TryGetValue(aid, out var rails) ? rails.Count : 0, own, active));
            }
            list = list.OrderBy(i => i.Session).ThenByDescending(i => i.Buildings).ToList();
            _cache = (DateTime.UtcNow, list, snap, luaError);
            log.Add("Inseln", $"{list.Count} Areas mit Gebäuden, davon eigene: {list.Count(i => i.Own == true)}" + (luaError is null ? "" : " (Lua: " + luaError + ")"));
            return (list, snap, luaError);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Stichproben für die Besitzerprüfung: bevorzugt Gebäude, die ein Spieler baut (Kontor/Lager, Wohnhaus, Fabrik) –
    /// Abbau-Slots, Ölquellen, Ruinen u. Ä. gehören niemandem bzw. sind per Lua nicht abfragbar.
    /// </summary>
    private static List<int> Samples(IEnumerable<WorldObject> objs, GameData data)
    {
        static int Rank(GameData d, int guid)
        {
            var t = d.Template(guid) ?? "";
            if (t.Contains("Warehouse", StringComparison.Ordinal) || t.Contains("Kontor", StringComparison.Ordinal)) return 0;
            if (t.Contains("Residence", StringComparison.Ordinal)) return 1;
            if (d.Factory(guid) is not null) return 2;
            return 3;
        }
        return objs.OrderBy(o => Rank(data, o.Guid)).Take(3).Select(o => (int)(o.Oid & 0xFFFFFFFF)).ToList();
    }

    /// <summary>Insel per AreaID oder Name (Teilstring, Groß/klein egal). Bei Mehrdeutigkeit Fehler mit Kandidaten.</summary>
    public static KnownIsland Resolve(IReadOnlyList<KnownIsland> islands, string island)
    {
        if (int.TryParse(island, out var aid))
            return islands.FirstOrDefault(i => i.AreaId == aid)
                ?? throw new ArgumentException($"AreaID {aid} hat keine Gebäude oder ist unbekannt. Siehe islands_list.");
        var exact = islands.Where(i => string.Equals(i.Name, island, StringComparison.OrdinalIgnoreCase)).ToList();
        if (exact.Count == 1) return exact[0];
        var hits = islands.Where(i => i.Label.Contains(island, StringComparison.OrdinalIgnoreCase)).ToList();
        return hits.Count switch
        {
            1 => hits[0],
            0 => throw new ArgumentException($"Keine Insel mit '{island}'. Namen sind nur für besuchte Sessions bekannt; "
                + "sonst AreaID oder 'Insel <Nr> (<Session>)' aus islands_list verwenden."),
            _ => throw new ArgumentException("Mehrdeutig: " + string.Join(", ", hits.Select(h => $"{h.Label} = {h.AreaId}"))),
        };
    }

    /// <summary>Objekt-IDs der Wohnhäuser und Produktionsgebäude einer Area (für den gezielten Lua-Scan).</summary>
    public static List<int> ScanTargets(WorldSnapshot snap, GameData data, int areaId) =>
        snap.Objects.Where(o => o.AreaId == areaId && IsScanTarget(data, o.Guid)).Select(o => (int)(o.Oid & 0xFFFFFFFF)).ToList();

    private static bool IsScanTarget(GameData data, int guid) =>
        data.Factory(guid) is not null || (data.Template(guid)?.Contains("Residence", StringComparison.Ordinal) ?? false);

    /// <summary>Lua-Tabelle für g_McpLib.scanAreas: { {aid=, objs={…}, session=, island=, sessionGuid=, active=, name=}, … }</summary>
    public static string ScanAreasArgument(IEnumerable<KnownIsland> islands, WorldSnapshot snap, GameData data)
    {
        var sb = new StringBuilder("{");
        foreach (var i in islands)
        {
            sb.Append($"{{aid={i.AreaId},session={i.Session},island={i.Island},sessionGuid={i.SessionGuid},active={(i.Active ? "true" : "false")}");
            if (i.Name is not null) sb.Append(",name=").Append(LuaString(i.Name));
            sb.Append(",objs={").Append(string.Join(",", ScanTargets(snap, data, i.AreaId))).Append("}},");
        }
        return sb.Append('}').ToString();
    }

    private static string LuaString(string s) => "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", "\\n") + "\"";
}
