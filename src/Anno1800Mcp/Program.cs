using Avalonia;

namespace Anno1800Mcp;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        var code = BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        // Oberfläche ist zu → Prozess sicher beenden, auch wenn noch ein Vordergrund-Thread lebt (sonst bleibt er
        // unsichtbar stehen, und das Herunterfahren von Windows löst „Application is already shutting down“ aus)
        Environment.Exit(code);
    }

    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .LogToTrace();
}
