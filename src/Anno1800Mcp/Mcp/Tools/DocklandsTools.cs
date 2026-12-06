using System.ComponentModel;
using Anno1800Mcp.Core;
using ModelContextProtocol.Server;

namespace Anno1800Mcp.Mcp.Tools;

/// <summary>Speicherstadt: Verträge lesen (Hook-DLL, alle Sessions).</summary>
[McpServerToolType]
public sealed class DocklandsTools(AppServices services)
{
    private GameData Data => services.GameData;

    [McpServerTool(Name = "docklands_trades", ReadOnly = true)]
    [Description("Aktive Verträge aller Speicherstädte aus dem Speicher (Hook-DLL, auch nicht aktive Sessions): je Vertrag "
        + "Händler, Exportware und -menge, Kurs, Importware und -menge (Mengen wie im Speicherstadt-Fenster). Erster Aufruf "
        + "sucht die Speicherstädte im Speicher (~6 s), danach schnell.")]
    public async Task<string> DocklandsTrades(
        [Description("Nur diese Insel (Name oder AreaID). Leer = alle Speicherstädte.")] string? island = null,
        [Description("Speicherstädte neu suchen (nach Spielstand-Wechsel passiert das automatisch).")] bool rescan = false,
        CancellationToken ct = default)
    {
        services.Log.Add("MCP", $"docklands_trades {island}");
        try
        {
            var states = await services.Docklands.ReadAsync(rescan, ct);
            var (islands, _, _) = await services.Islands.GetAsync(false, ct);
            int? onlyArea = island is null ? null : IslandDirectory.Resolve(islands, island).AreaId;
            var list = states.Where(s => onlyArea is null || s.AreaId == onlyArea).Select(s => new
            {
                island = islands.FirstOrDefault(i => i.AreaId == s.AreaId)?.Label ?? $"Area {s.AreaId}",
                areaId = s.AreaId,
                contracts = s.Contracts.Select(c => new
                {
                    slot = c.Index,
                    trader = Data.Name(c.Trader),
                    export = $"{c.ExportAmount} {Data.Name(c.ExportGood)}",
                    rate = Math.Round(c.Rate, 4),
                    import = $"{c.ImportAmount} {Data.Name(c.ImportGood)}",
                    exportGood = c.ExportGood,
                    exportAmount = c.ExportAmount,
                    importGood = c.ImportGood,
                    importAmount = c.ImportAmount,
                }),
            }).ToList();
            return ToolJson.Serialize(new
            {
                docklands = list.Count,
                list,
                note = list.Count == 0 ? "Keine Speicherstadt gefunden." : null,
            });
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or IOException or InvalidDataException or TimeoutException)
        {
            return ToolJson.Serialize(new { ok = false, error = ex.Message });
        }
    }

    [McpServerTool(Name = "docklands_set_trade", Destructive = false, Idempotent = true)]
    [Description("Ändert einen bestehenden Speicherstadt-Vertrag über die Befehle des Spiels (ts.Contracts.Set…, Signaturen aus "
        + "textsourcelist.json): Händler, Exportware, Importware und Menge. Menge entweder für Export ODER Import angeben – das "
        + "Spiel rechnet die andere Seite über den Kurs aus (Kurs hängt vom Warenpaar ab). Neue Verträge anlegen geht aus "
        + "technischen Gründen nicht (nur vorhandene Plätze, siehe docklands_trades) – der Nutzer legt sie im Speicherstadt-Fenster "
        + "an, danach kann das Tool sie umstellen. Nur mit dem Haken „Schreib-Werkzeuge erlauben“ in der App.")]
    public async Task<string> DocklandsSetTrade(
        [Description("Insel mit der Speicherstadt (Name oder AreaID).")] string island,
        [Description("Vertragsplatz (slot aus docklands_trades, ab 0).")] int slot,
        [Description("Händler (Name, z. B. 'Tattershire Farms', oder Text-GUID). Leer = unverändert.")] string? trader = null,
        [Description("Exportware (Name oder GUID). Leer = unverändert.")] string? exportGood = null,
        [Description("Importware (Name oder GUID). Leer = unverändert.")] string? importGood = null,
        [Description("Exportmenge (Importmenge folgt über den Kurs).")] int? exportAmount = null,
        [Description("Importmenge (Exportmenge folgt über den Kurs). Nicht zusammen mit exportAmount.")] int? importAmount = null,
        CancellationToken ct = default)
    {
        services.Log.Add("MCP", $"docklands_set_trade {island} #{slot}");
        try
        {
            if (!services.Build.Enabled)
                throw new InvalidOperationException("Schreib-Werkzeuge sind in der App ausgeschaltet (Reiter Status → Haken setzen).");
            if (exportAmount is not null && importAmount is not null)
                throw new ArgumentException("Nur exportAmount ODER importAmount angeben – die andere Seite rechnet das Spiel aus.");
            if (exportAmount is <= 0 || importAmount is <= 0) throw new ArgumentException("Mengen müssen größer 0 sein.");
            var (islands, _, _) = await services.Islands.GetAsync(false, ct);
            var info = IslandDirectory.Resolve(islands, island);
            var before = (await services.Docklands.ReadAsync(false, ct)).FirstOrDefault(s => s.AreaId == info.AreaId)
                ?? throw new InvalidOperationException($"{info.Label} hat keine Speicherstadt.");
            if (slot < 0 || slot >= before.Contracts.Count)
                throw new ArgumentException(slot < 0
                    ? $"Platz {slot} gibt es nicht (Plätze ab 0)."
                    : $"Platz {slot} ist kein bestehender Vertrag ({before.Contracts.Count} Verträge, Plätze 0–{before.Contracts.Count - 1}). "
                      + NewContractHint);

            // areaId ist für diese Setter ein rdint16 (laut textsourcelist.json)
            var a = info.AreaId > short.MaxValue ? info.AreaId - 65536 : info.AreaId;
            var steps = new List<(string Name, string Call, Func<DocklandsContract, bool> Done)>();
            if (trader is not null) { var t = ResolveTrader(trader); steps.Add(("Händler", $"SetTraderGUID({a}, {slot}, {t})", c => c.Trader == t)); }
            if (exportGood is not null) { var g = Data.ResolveProduct(exportGood); steps.Add(("Exportware", $"SetExportGoodGUID({a}, {slot}, {g})", c => c.ExportGood == g)); }
            if (importGood is not null) { var g = Data.ResolveProduct(importGood); steps.Add(("Importware", $"SetImportGoodGUID({a}, {slot}, {g})", c => c.ImportGood == g)); }
            if (exportAmount is { } ea) steps.Add(("Exportmenge", $"SetExportAmount({a}, {slot}, {ea})", c => c.ExportAmount == ea));
            if (importAmount is { } ia) steps.Add(("Importmenge", $"SetImportAmount({a}, {slot}, {ia})", c => c.ImportAmount == ia));
            if (steps.Count == 0) throw new ArgumentException("Nichts zu ändern.");

            // Die Setter schicken Befehle über den Spieltakt; schnell hintereinander überschreiben sie sich (nur der erste
            // kam an). Darum einzeln: Befehl senden, im Speicher warten, bis er wirkt, dann der nächste.
            var current = before.Contracts[slot];
            var notes = new List<string>();
            foreach (var (name, call, done) in steps)
            {
                if (done(current)) continue;
                await services.Lua.CallAsync($"(function() ts.Contracts.{call} return true end)()", TimeSpan.FromSeconds(5), ct);
                var until = DateTime.UtcNow + TimeSpan.FromSeconds(4);
                var applied = false;
                while (DateTime.UtcNow < until)
                {
                    await Task.Delay(250, ct);
                    var now = (await services.Docklands.ReadAsync(false, ct)).FirstOrDefault(s => s.AreaId == info.AreaId);
                    if (now is null || slot >= now.Contracts.Count) throw new InvalidOperationException($"Vertrag {slot} ist verschwunden.");
                    current = now.Contracts[slot];
                    if (done(current)) { applied = true; break; }
                }
                if (!applied) notes.Add($"{name}: vom Spiel nicht übernommen (ungültige Kombination oder Grenze?)");
            }

            var after = (await services.Docklands.ReadAsync(false, ct)).FirstOrDefault(s => s.AreaId == info.AreaId);
            object Show(DocklandsContract c) => new { trader = Data.Name(c.Trader), export = $"{c.ExportAmount} {Data.Name(c.ExportGood)}", rate = Math.Round(c.Rate, 4), import = $"{c.ImportAmount} {Data.Name(c.ImportGood)}" };
            return ToolJson.Serialize(new
            {
                ok = true,
                island = info.Label,
                slot,
                before = Show(before.Contracts[slot]),
                after = after is not null && slot < after.Contracts.Count ? Show(after.Contracts[slot]) : null,
                notes = notes.Count > 0 ? notes : null,
            });
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or IOException or InvalidDataException or TimeoutException)
        {
            return ToolJson.Serialize(new { ok = false, error = ex.Message });
        }
    }

    private const string NewContractHint =
        "Neue Verträge anlegen ist aus technischen Gründen nicht möglich: Die Skript-Schnittstelle des Spiels kann nur "
        + "bestehende Verträge ändern oder den letzten löschen, ein Befehl zum Anlegen fehlt. Bitte den Vertrag im "
        + "Speicherstadt-Fenster mit beliebigen Waren anlegen – danach stellt dieses Tool ihn komplett um.";

    private int ResolveTrader(string trader)
    {
        if (int.TryParse(trader, out var g)) return g;
        var hits = Data.AllNames().Where(n => n.Template == "DocklandsTrader"
            && (string.Equals(n.De, trader, StringComparison.OrdinalIgnoreCase) || string.Equals(n.En, trader, StringComparison.OrdinalIgnoreCase)))
            .Select(n => n.Guid).Distinct().ToList();
        return hits.Count == 1 ? hits[0] : throw new ArgumentException($"Händler '{trader}' nicht eindeutig gefunden ({hits.Count} Treffer).");
    }
}
