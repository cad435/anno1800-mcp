using System.ComponentModel;
using Anno1800Mcp.Core;
using ModelContextProtocol.Server;

namespace Anno1800Mcp.Mcp.Tools;

[McpServerToolType]
public sealed class GameTools(AppServices services)
{
    [McpServerTool(Name = "game_status", ReadOnly = true)]
    [Description("Zustand von Anno 1800: läuft das Spiel, ist die Lua-Bridge verbunden, Installationsordner, neueste Spielstände.")]
    public string GameStatus()
    {
        services.Log.Add("MCP", "game_status");
        var s = services.Game.GetStatus();
        return ToolJson.Serialize(new
        {
            s.Running,
            s.ProcessId,
            s.StartedAt,
            s.InstallDir,
            s.ExeFound,
            bridge = new
            {
                s.BridgeConnected,
                s.BridgeState,
                dir = services.Paths.BridgeDir,
                mod = services.BridgeMod.GetState(),
                hint = s.BridgeConnected ? null : "Bridge-Mod in der App-GUI per Knopf installieren, dann Spielstand laden.",
            },
            s.NewestSaves,
        });
    }

    [McpServerTool(Name = "saves_list", ReadOnly = true)]
    [Description("Listet Spielstände (.a7s) aller Profile, neueste zuerst.")]
    public string SavesList(
        [Description("Nur dieses Profil (Ordnername, z. B. 'MeinProfil'). Leer = alle.")] string? profile = null,
        [Description("Autosaves mit ausgeben.")] bool includeAutosaves = false,
        [Description("Maximale Anzahl.")] int limit = 30)
    {
        services.Log.Add("MCP", $"saves_list profile={profile ?? "*"}");
        var saves = services.Game.ListSaves()
            .Where(x => profile is null || x.Profile.Equals(profile, StringComparison.OrdinalIgnoreCase))
            .Where(x => includeAutosaves || !x.File.StartsWith("Autosave", StringComparison.OrdinalIgnoreCase))
            .Take(Math.Clamp(limit, 1, 500))
            .ToList();
        return ToolJson.Serialize(saves);
    }
}
