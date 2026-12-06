using System.Net;
using Anno1800Mcp.Core;
using Anno1800Mcp.Mcp.Tools;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Protocol;

namespace Anno1800Mcp.Mcp;

/// <summary>MCP-Server als HTTP-Endpunkt (Streamable HTTP) auf localhost, läuft im GUI-Prozess.</summary>
public sealed class McpHost(AppServices services)
{
    public const int Port = 41800;
    public const string ServerName = "anno1800";

    private WebApplication? _app;

    public string Url => $"http://127.0.0.1:{Port}/mcp";
    public string ClaudeAddCommand => $"claude mcp add --transport http {ServerName} {Url}";
    public bool IsRunning => _app is not null;

    public async Task StartAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.ConfigureKestrel(o => o.Listen(IPAddress.Loopback, Port));
        builder.Logging.ClearProviders();

        builder.Services.AddSingleton(services);
        builder.Services
            .AddMcpServer(o => o.ServerInfo = new Implementation
            {
                Name = ServerName,
                Version = typeof(McpHost).Assembly.GetName().Version?.ToString(3) ?? "0.1.0",
            })
            .WithHttpTransport(o => o.Stateless = true)
            .WithTools<GameTools>()
            .WithTools<ModTools>()
            .WithTools<LuaTools>()
            .WithTools<EconomyTools>()
            .WithTools<FinanceTools>()
            .WithTools<WorldTools>()
            .WithTools<IslandTools>()
            .WithTools<GraphTools>()
            .WithTools<BuildTools>()
            .WithTools<RateTools>()
            .WithTools<IslandAnalysisTools>()
            .WithTools<DocklandsTools>()
            .WithTools<RouteTools>();

        var app = builder.Build();
        app.MapMcp("/mcp");
        await app.StartAsync();
        _app = app;
        services.Log.Add("MCP", $"Server läuft: {Url}");
    }

    public async Task StopAsync()
    {
        if (_app is null) return;
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            // ConfigureAwait(false): nicht auf den UI-Thread zurück – der wartet beim Beenden blockierend (sonst Deadlock,
            // Prozess hing nach dem Schließen ohne Fenster weiter und stürzte beim Windows-Herunterfahren ab)
            await _app.StopAsync(cts.Token).ConfigureAwait(false);
        }
        catch { }
        try { await _app.DisposeAsync().ConfigureAwait(false); } catch { }
        _app = null;
    }
}
