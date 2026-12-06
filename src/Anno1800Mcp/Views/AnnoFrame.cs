using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace Anno1800Mcp.Views;

/// <summary>
/// Rahmen mit einer Anno-Textur als Hintergrund. Slice = 9-Slice-Ränder in Texturpixeln (wie CSS border-image):
/// Ecken bleiben unverzerrt, Kanten und Mitte werden gestreckt. Cover = Bild füllend zuschneiden (Hintergründe).
/// Fehlt die Textur (Spiel-Assets noch nicht entpackt), werden Fallback/FallbackBorder gezeichnet.
/// </summary>
public sealed class AnnoFrame : Decorator
{
    public static readonly StyledProperty<string?> TextureProperty = AvaloniaProperty.Register<AnnoFrame, string?>(nameof(Texture));
    public static readonly StyledProperty<Thickness> SliceProperty = AvaloniaProperty.Register<AnnoFrame, Thickness>(nameof(Slice));
    public static readonly StyledProperty<bool> CoverProperty = AvaloniaProperty.Register<AnnoFrame, bool>(nameof(Cover));
    public static readonly StyledProperty<IBrush?> FallbackProperty = AvaloniaProperty.Register<AnnoFrame, IBrush?>(nameof(Fallback));
    public static readonly StyledProperty<IBrush?> FallbackBorderProperty = AvaloniaProperty.Register<AnnoFrame, IBrush?>(nameof(FallbackBorder));
    public static readonly StyledProperty<double> FallbackRadiusProperty = AvaloniaProperty.Register<AnnoFrame, double>(nameof(FallbackRadius), 4);
    public static readonly StyledProperty<double> TextureOpacityProperty = AvaloniaProperty.Register<AnnoFrame, double>(nameof(TextureOpacity), 1);

    public string? Texture { get => GetValue(TextureProperty); set => SetValue(TextureProperty, value); }
    public Thickness Slice { get => GetValue(SliceProperty); set => SetValue(SliceProperty, value); }
    public bool Cover { get => GetValue(CoverProperty); set => SetValue(CoverProperty, value); }
    public IBrush? Fallback { get => GetValue(FallbackProperty); set => SetValue(FallbackProperty, value); }
    public IBrush? FallbackBorder { get => GetValue(FallbackBorderProperty); set => SetValue(FallbackBorderProperty, value); }
    public double FallbackRadius { get => GetValue(FallbackRadiusProperty); set => SetValue(FallbackRadiusProperty, value); }
    public double TextureOpacity { get => GetValue(TextureOpacityProperty); set => SetValue(TextureOpacityProperty, value); }

    static AnnoFrame()
    {
        AffectsRender<AnnoFrame>(TextureProperty, SliceProperty, CoverProperty, FallbackProperty, FallbackBorderProperty, TextureOpacityProperty);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        AnnoTextures.Changed += InvalidateVisual;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        AnnoTextures.Changed -= InvalidateVisual;
        base.OnDetachedFromVisualTree(e);
    }

    public override void Render(DrawingContext ctx)
    {
        var area = new Rect(Bounds.Size);
        if (area.Width < 1 || area.Height < 1) return;
        var bmp = Texture is { } name ? AnnoTextures.Get(name) : null;
        if (bmp is null)
        {
            if (Fallback is not null || FallbackBorder is not null)
                ctx.DrawRectangle(Fallback, FallbackBorder is null ? null : new Pen(FallbackBorder, 1.5), area.Deflate(0.75), FallbackRadius, FallbackRadius);
            return;
        }
        using var _ = ctx.PushOpacity(TextureOpacity);
        if (Cover)
        {
            var scale = Math.Max(area.Width / bmp.Size.Width, area.Height / bmp.Size.Height);
            double w = bmp.Size.Width * scale, h = bmp.Size.Height * scale;
            using (ctx.PushClip(area))
                ctx.DrawImage(bmp, new Rect((area.Width - w) / 2, (area.Height - h) / 2, w, h));
            return;
        }
        DrawNineSlice(ctx, bmp, area, Slice);
    }

    private static void DrawNineSlice(DrawingContext ctx, Bitmap bmp, Rect dst, Thickness s)
    {
        double sw = bmp.Size.Width, sh = bmp.Size.Height;
        if (s == default) { ctx.DrawImage(bmp, new Rect(0, 0, sw, sh), dst); return; }
        // Zielränder = Quellränder, bei kleinen Zielflächen anteilig verkleinern
        var fx = Math.Min(1, dst.Width / Math.Max(s.Left + s.Right, 1));
        var fy = Math.Min(1, dst.Height / Math.Max(s.Top + s.Bottom, 1));
        double l = s.Left * fx, r = s.Right * fx, t = s.Top * fy, b = s.Bottom * fy;
        double[] sx = [0, s.Left, sw - s.Right, sw], sy = [0, s.Top, sh - s.Bottom, sh];
        double[] dx = [dst.X, dst.X + l, dst.Right - r, dst.Right], dy = [dst.Y, dst.Y + t, dst.Bottom - b, dst.Bottom];
        for (var row = 0; row < 3; row++)
            for (var col = 0; col < 3; col++)
            {
                var src = new Rect(sx[col], sy[row], sx[col + 1] - sx[col], sy[row + 1] - sy[row]);
                var dest = new Rect(dx[col], dy[row], dx[col + 1] - dx[col], dy[row + 1] - dy[row]);
                if (src.Width <= 0 || src.Height <= 0 || dest.Width <= 0 || dest.Height <= 0) continue;
                ctx.DrawImage(bmp, src, dest);
            }
    }
}
