using System.ComponentModel;
using System.Text.Json;
using Anno1800Mcp.Core;
using ModelContextProtocol.Server;

namespace Anno1800Mcp.Mcp.Tools;

[McpServerToolType]
public sealed class LuaTools(AppServices services)
{
    [McpServerTool(Name = "lua_eval", Destructive = true, OpenWorld = false)]
    [Description("Führt Lua-Code (Anno-1800-Lua 5.3) im laufenden Spiel über den Bridge-Mod aus und gibt das Ergebnis als JSON zurück. "
        + "Werte mit 'return' zurückgeben, z. B. 'return ts.Selection.Object.GUID'. Zugriff auf die volle Spiel-API "
        + "(ts = TextSources.TextSourceRoots, session, game, console …). ACHTUNG: Code kann den Spielstand verändern "
        + "(Cheats, Befehle) – für Abfragen nur lesende Ausdrücke verwenden. Tabellen werden bis Tiefe 8 serialisiert, "
        + "userdata als '<userdata: …>'-String.")]
    public async Task<string> LuaEval(
        [Description("Lua-Code. Rückgabe per return (mehrere Werte werden zu einer Liste).")] string code,
        [Description("Timeout in Sekunden (Spieltick ~100 ms; pausiertes Spiel antwortet nicht).")] double timeoutSeconds = 5,
        CancellationToken ct = default)
    {
        var shortCode = code.Length > 80 ? code[..80] + "…" : code;
        services.Log.Add("MCP", $"lua_eval {shortCode.ReplaceLineEndings(" ")}");
        try
        {
            var r = await services.Bridge.EvalAsync(code, TimeSpan.FromSeconds(Math.Clamp(timeoutSeconds, 0.5, 60)), ct);
            return ToolJson.Serialize(new
            {
                ok = r.Ok,
                result = r.Result,
                error = r.Error,
                luaMs = r.Ms,
                roundTripMs = Math.Round(r.RoundTripMs),
            });
        }
        catch (Exception ex) when (ex is InvalidOperationException or TimeoutException)
        {
            return ToolJson.Serialize(new { ok = false, error = ex.Message });
        }
    }
}
