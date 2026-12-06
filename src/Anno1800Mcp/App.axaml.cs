using Anno1800Mcp.Core;
using Anno1800Mcp.Mcp;
using Anno1800Mcp.ViewModels;
using Anno1800Mcp.Views;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;

namespace Anno1800Mcp;

public partial class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var services = new AppServices();
            var host = new McpHost(services);
            var vm = new MainWindowViewModel(services, host);
            desktop.MainWindow = new MainWindow { DataContext = vm };
            // Beim Beenden: MCP-Server auf einem Hintergrund-Thread stoppen, höchstens 3 s warten (nie auf dem UI-Thread
            // blockierend auf ein await warten – das war ein Deadlock, der den Prozess ohne Fenster weiterlaufen ließ)
            desktop.Exit += (_, _) =>
            {
                try { Task.Run(host.StopAsync).Wait(TimeSpan.FromSeconds(3)); } catch { }
            };
            _ = vm.StartAsync();
        }
        base.OnFrameworkInitializationCompleted();
    }
}
