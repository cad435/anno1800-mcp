using Anno1800Mcp.Core.Graphs;
using Anno1800Mcp.ViewModels;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Threading;

namespace Anno1800Mcp.Views;

public partial class MainWindow : Window
{
    private readonly Dictionary<string, Bitmap?> _bitmaps = [];
    private Bitmap? _parchment;

    public MainWindow()
    {
        InitializeComponent();
        GraphView.IconResolver = ResolveIcon;
    }

    /// <summary>Bild eines Knotens (Spiel-Icon zur GUID oder Datei), gecacht.</summary>
    private Bitmap? ResolveIcon(GraphNode node) =>
        DataContext is MainWindowViewModel vm && vm.IconPathFor(node) is { } path ? LoadBitmap(path) : null;

    private Bitmap? LoadBitmap(string path)
    {
        if (!_bitmaps.TryGetValue(path, out var bmp))
        {
            try { bmp = new Bitmap(path); } catch { bmp = null; }
            _bitmaps[path] = bmp;
        }
        return bmp;
    }

    /// <summary>Oberflächen-Texturen aus dem Spiel laden, sobald die App sie entpackt hat (Anno-Stil der ganzen App).</summary>
    private void ApplyTextures(MainWindowViewModel vm)
    {
        AnnoTextures.Load(vm.UiDir);
        _parchment ??= AnnoTextures.Get("background");
        GraphView.Background = _parchment;
        GraphView.InvalidateVisual();
    }

    [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    /// <summary>Windows-11-Titelleiste im Anno-Stil: dunkel wie das Ornamentband, goldene Schrift (DWM, Bedienung bleibt nativ).</summary>
    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000) || TryGetPlatformHandle()?.Handle is not { } hwnd) return;
        int caption = 0x00161A1C;   // COLORREF 0x00BBGGRR: #1C1A16
        int text = 0x009FE3FF;      // #FFE39F
        int border = 0x006AA8C8;    // #C8A86A
        DwmSetWindowAttribute(hwnd, 35, ref caption, sizeof(int));   // DWMWA_CAPTION_COLOR
        DwmSetWindowAttribute(hwnd, 36, ref text, sizeof(int));      // DWMWA_TEXT_COLOR
        DwmSetWindowAttribute(hwnd, 34, ref border, sizeof(int));    // DWMWA_BORDER_COLOR
    }

    private void Relayout_Click(object? sender, RoutedEventArgs e) => GraphView.Relayout();

    private void Fit_Click(object? sender, RoutedEventArgs e) => GraphView.FitToContent();

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (DataContext is not MainWindowViewModel vm) return;
        vm.BringToFrontRequested += () =>
        {
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            Activate();
            Topmost = true;   // kurz nach vorn, ohne dauerhaft oben zu bleiben
            Topmost = false;
        };
        vm.AssetsUpdated += () => ApplyTextures(vm);
        ApplyTextures(vm);
        // PNG-Export für das MCP-Tool graph_snapshot (Rendern im UI-Thread)
        vm.SetGraphRenderer((doc, path, width, height) => Dispatcher.UIThread.InvokeAsync(
            () => GraphCanvas.RenderToPng(doc, ResolveIcon, _parchment, path, width, height)).GetTask());
    }

    private async void CopyCommand_Click(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainWindowViewModel vm && Clipboard is { } cb)
            await cb.SetTextAsync(vm.ClaudeAddCommand);
    }
}
