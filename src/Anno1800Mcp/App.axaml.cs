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
            desktop.Exit += (_, _) => host.StopAsync().GetAwaiter().GetResult();
            _ = vm.StartAsync();
        }
        base.OnFrameworkInitializationCompleted();
    }
}
