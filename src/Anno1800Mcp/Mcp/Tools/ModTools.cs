using System.ComponentModel;
using Anno1800Mcp.Core;
using ModelContextProtocol.Server;

namespace Anno1800Mcp.Mcp.Tools;

[McpServerToolType]
public sealed class ModTools(AppServices services)
{
    private const string SourceDescription =
        "Datenquelle: 'live' (aktuelle state.json + mod-loader.log) oder ein Snapshot-Name aus mods_snapshots, z. B. '2025-05-25_225136'.";

    [McpServerTool(Name = "mods_snapshots", ReadOnly = true)]
    [Description("Archivierte Mod-Stände (je Mod-Loader-Lauf ein Snapshot aus mod-loader.log + mod.io state.json), neueste zuerst.")]
    public string Snapshots()
    {
        services.Log.Add("MCP", "mods_snapshots");
        return ToolJson.Serialize(services.Snapshots.List().Select(s => new
        {
            s.Name,
            s.RunStartedAt,
            mods = services.ModsFor(s.Name).ReadLastRun()?.Mods.Count,
        }));
    }

    [McpServerTool(Name = "mods_restore_plan", ReadOnly = true)]
    [Description("Welche Mods müssen (wieder) installiert werden, um den Stand eines Mod-Loader-Laufs zu erreichen? "
        + "Gruppiert nach mod.io-Mod, mit Link und Installationsstatus.")]
    public string RestorePlan([Description(SourceDescription)] string source = "live")
    {
        services.Log.Add("MCP", $"mods_restore_plan source={source}");
        var plan = services.ModsFor(source).BuildRestorePlan();
        return ToolJson.Serialize(new
        {
            source,
            plan.ReferenceRun,
            missing = plan.Missing,
            required = plan.Required,
            subscribedButNotLoaded = plan.SubscribedButNotLoaded,
            hint = "Neu abonnieren/herunterladen am einfachsten im Spiel über den Mod-Browser (mod.io).",
        });
    }

    [McpServerTool(Name = "mods_last_run", ReadOnly = true)]
    [Description("Einzelne Mods, die der Mod-Loader beim Lauf geladen hat (Name, Version, ModID, Pfad, mod.io-ID), plus Anzahl Warnungen/Fehler.")]
    public string LastRun([Description(SourceDescription)] string source = "live")
    {
        services.Log.Add("MCP", $"mods_last_run source={source}");
        var run = services.ModsFor(source).ReadLastRun();
        return run is null ? "Kein mod-loader.log gefunden." : ToolJson.Serialize(run);
    }

    [McpServerTool(Name = "mods_subscriptions", ReadOnly = true)]
    [Description("mod.io-Abos von Anno 1800 mit Version, Link, Größe und ob die Dateien auf der Platte liegen.")]
    public string Subscriptions([Description(SourceDescription)] string source = "live")
    {
        services.Log.Add("MCP", $"mods_subscriptions source={source}");
        return ToolJson.Serialize(services.ModsFor(source).ReadSubscriptions());
    }

    [McpServerTool(Name = "mods_local", ReadOnly = true)]
    [Description("Manuell installierte Mods in 'Documents\\Anno 1800\\mods' und '<Installation>\\mods' (aus modinfo.json).")]
    public string Local()
    {
        services.Log.Add("MCP", "mods_local");
        return ToolJson.Serialize(services.Mods.ReadLocalMods());
    }
}
