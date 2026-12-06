using System.Globalization;
using Anno1800Mcp.Core.Graphs;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;

namespace Anno1800Mcp.Views;

/// <summary>
/// Zeichnet einen Arbeitsgraphen mit Federmodell: Knoten stoßen sich ab, Verbindungen halten sie (Federn),
/// "Direction" zieht Knoten nach links/rechts/oben/unten, der erste Knoten ist fest (Anker, damit nichts wegschwimmt).
/// Maus: Hintergrund ziehen = verschieben, Rad = zoomen, Knoten ziehen = umsetzen, Doppelklick = einpassen.
/// Aussehen im Anno-Stil: Pergament (Spieltextur, falls entpackt), dunkelbraune Schrift, Icons in hellen Medaillons.
/// </summary>
public sealed class GraphCanvas : Control
{
    public static readonly StyledProperty<GraphDoc?> DocProperty = AvaloniaProperty.Register<GraphCanvas, GraphDoc?>(nameof(Doc));

    public GraphDoc? Doc
    {
        get => GetValue(DocProperty);
        set => SetValue(DocProperty, value);
    }

    /// <summary>Liefert das Bild eines Knotens (Icon-Datei oder Spiel-Icon zur GUID), null = nur Medaillon.</summary>
    public Func<GraphNode, Bitmap?>? IconResolver { get; set; }

    /// <summary>Hintergrundbild (Pergament aus dem Spiel), null = Pergamentfarbe.</summary>
    public Bitmap? Background { get; set; }

    // Physik
    private const double Radius = 26;
    private const double Repulsion = 12000;
    private const double SpringK = 0.03;
    private const double SpringLength = 150;
    private const double DirectionPull = 1.2;
    private const double Damping = 0.8;
    private const double MaxSpeed = 40;

    // Anno-Farben (Vorbild: Anno-UI, Warenrechner schwubbe.de)
    private static readonly Color Parchment = Color.FromRgb(236, 217, 172);
    private static readonly Color Ink = Color.FromRgb(0x4f, 0x31, 0x0f);
    private static readonly Color InkLight = Color.FromRgb(120, 86, 46);
    private static readonly Color Purple = Color.FromRgb(88, 52, 110);
    private static readonly Color Gold = Color.FromRgb(0xff, 0xe3, 0x9f);
    private static readonly Color SourceGreen = Color.FromRgb(70, 120, 55);
    private static readonly Color SinkRed = Color.FromRgb(150, 55, 40);

    private sealed class Body
    {
        public Point P;
        public Vector V;
    }

    private readonly Dictionary<string, Body> _bodies = [];
    private readonly DispatcherTimer _timer;
    private readonly Random _rng = new(1);
    private double _zoom = 1;
    private Vector _pan;
    private int _quiet;
    private string? _dragNode;
    private Point _lastPointer;
    private bool _panning;
    private string? _graphName;
    private bool _fitPending;   // Einpassen nachholen, sobald der Reiter eine Größe hat

    public GraphCanvas()
    {
        ClipToBounds = true;
        Focusable = true;
        _timer = new DispatcherTimer(TimeSpan.FromMilliseconds(33), DispatcherPriority.Render, (_, _) => Tick());
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != DocProperty) return;
        var doc = Doc;
        var newGraph = doc?.Name != _graphName;
        _graphName = doc?.Name;
        if (newGraph) _bodies.Clear();
        Sync();
        if (newGraph && doc is not null)
        {
            // anderer Graph: Layout sofort durchrechnen und einpassen, statt aus dem Nichts zu animieren
            Simulate(400);
            FitToContent();
        }
        Wake();
    }

    /// <summary>Layout neu beginnen (alle Positionen verwerfen) und einpassen.</summary>
    public void Relayout()
    {
        _bodies.Clear();
        Sync();
        Simulate(400);
        FitToContent();
        Wake();
    }

    /// <summary>Ansicht so setzen, dass alle Knoten (mit Beschriftung) sichtbar sind.</summary>
    public void FitToContent()
    {
        if (_bodies.Count == 0 || Bounds.Width < 10 || Bounds.Height < 10) { _fitPending = _bodies.Count > 0; _zoom = 1; _pan = default; InvalidateVisual(); return; }
        _fitPending = false;
        double minX = _bodies.Values.Min(b => b.P.X) - Radius - 70, maxX = _bodies.Values.Max(b => b.P.X) + Radius + 70;
        double minY = _bodies.Values.Min(b => b.P.Y) - Radius - 30, maxY = _bodies.Values.Max(b => b.P.Y) + Radius + 34;
        _zoom = Math.Clamp(Math.Min(Bounds.Width / (maxX - minX), Bounds.Height / (maxY - minY)), 0.15, 1.6);
        _pan = new Vector(-(minX + maxX) / 2 * _zoom, -(minY + maxY) / 2 * _zoom);
        InvalidateVisual();
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        if (_fitPending && e.NewSize.Width >= 10 && e.NewSize.Height >= 10) FitToContent();
    }

    /// <summary>Simulation ohne Animation vorausrechnen (für Export und Graphwechsel).</summary>
    public void Simulate(int maxSteps)
    {
        for (var i = 0; i < maxSteps; i++)
            if (PhysicsStep() < 0.05 * Math.Max(_bodies.Count, 1)) break;
    }

    /// <summary>Animation anhalten (z. B. für eine Kopie, die nur exportiert wird).</summary>
    public void Stop() => _timer.Stop();

    private void Wake()
    {
        _quiet = 0;
        if (!_timer.IsEnabled) _timer.Start();
        InvalidateVisual();
    }

    private void Sync()
    {
        var doc = Doc;
        if (doc is null) { _bodies.Clear(); return; }
        var ids = doc.Nodes.Select(n => n.Id).ToHashSet();
        foreach (var gone in _bodies.Keys.Where(k => !ids.Contains(k)).ToList()) _bodies.Remove(gone);
        foreach (var n in doc.Nodes)
        {
            if (_bodies.ContainsKey(n.Id)) continue;
            // Neuer Knoten: neben einen schon platzierten Nachbarn setzen, sonst neben den Anker
            var neighbor = doc.Edges.Where(e => e.From == n.Id || e.To == n.Id)
                .Select(e => e.From == n.Id ? e.To : e.From)
                .FirstOrDefault(_bodies.ContainsKey);
            var basePoint = neighbor is not null ? _bodies[neighbor].P : _bodies.Count == 0 ? new Point(0, 0) : _bodies.Values.First().P;
            var shift = n.Direction switch
            {
                "left" => new Vector(-SpringLength, 0),
                "right" => new Vector(SpringLength, 0),
                "up" => new Vector(0, -SpringLength),
                "down" => new Vector(0, SpringLength),
                _ => default,
            };
            var jitter = new Vector(_rng.NextDouble() * 60 - 30, _rng.NextDouble() * 60 - 30);
            _bodies[n.Id] = new Body { P = _bodies.Count == 0 ? new Point(0, 0) : basePoint + shift + jitter };
        }
    }

    private void Tick()
    {
        var energy = PhysicsStep();
        _quiet = energy < 0.15 * Math.Max(_bodies.Count, 1) ? _quiet + 1 : 0;
        if ((_quiet > 30 && _dragNode is null) || Doc is null) _timer.Stop();
        InvalidateVisual();
    }

    /// <summary>Ein Simulationsschritt; liefert die Summe der Geschwindigkeiten (Maß für Unruhe).</summary>
    private double PhysicsStep()
    {
        var doc = Doc;
        if (doc is null || doc.Nodes.Count == 0) return 0;
        var anchor = doc.Nodes[0].Id;
        var nodes = doc.Nodes.Where(n => _bodies.ContainsKey(n.Id)).ToList();
        var force = nodes.ToDictionary(n => n.Id, _ => new Vector());

        // Abstoßung zwischen allen Knoten
        for (var i = 0; i < nodes.Count; i++)
            for (var j = i + 1; j < nodes.Count; j++)
            {
                var d = _bodies[nodes[i].Id].P - _bodies[nodes[j].Id].P;
                var dist2 = Math.Max(d.X * d.X + d.Y * d.Y, 100);
                var dist = Math.Sqrt(dist2);
                var f = d / dist * (Repulsion / dist2);
                force[nodes[i].Id] += f;
                force[nodes[j].Id] -= f;
            }
        // Federn entlang der Verbindungen
        foreach (var e in doc.Edges)
        {
            if (!_bodies.TryGetValue(e.From, out var a) || !_bodies.TryGetValue(e.To, out var b) || e.From == e.To) continue;
            var d = b.P - a.P;
            var dist = Math.Max(Math.Sqrt(d.X * d.X + d.Y * d.Y), 1);
            var f = d / dist * (SpringK * (dist - SpringLength));
            force[e.From] += f;
            force[e.To] -= f;
        }
        // Richtungszug
        foreach (var n in nodes)
            force[n.Id] += n.Direction switch
            {
                "left" => new Vector(-DirectionPull, 0),
                "right" => new Vector(DirectionPull, 0),
                "up" => new Vector(0, -DirectionPull),
                "down" => new Vector(0, DirectionPull),
                _ => default,
            };

        double energy = 0;
        foreach (var n in nodes)
        {
            var body = _bodies[n.Id];
            if (n.Id == anchor || n.Id == _dragNode) { body.V = default; continue; }
            body.V = (body.V + force[n.Id]) * Damping;
            var speed = Math.Sqrt(body.V.X * body.V.X + body.V.Y * body.V.Y);
            if (speed > MaxSpeed) body.V = body.V / speed * MaxSpeed;
            body.P += body.V;
            energy += speed;
        }
        return energy;
    }

    // ---------------------------------------------------------------- Zeichnen
    private Matrix View => Matrix.CreateScale(_zoom, _zoom) * Matrix.CreateTranslation(Bounds.Width / 2 + _pan.X, Bounds.Height / 2 + _pan.Y);

    public override void Render(DrawingContext ctx)
    {
        var area = new Rect(Bounds.Size);
        if (Background is { } bg)
        {
            // Pergament füllend (wie background-size: cover)
            var scale = Math.Max(area.Width / bg.Size.Width, area.Height / bg.Size.Height);
            var w = bg.Size.Width * scale;
            var h = bg.Size.Height * scale;
            ctx.DrawImage(bg, new Rect((area.Width - w) / 2, (area.Height - h) / 2, w, h));
        }
        else ctx.FillRectangle(new SolidColorBrush(Parchment), area);

        var doc = Doc;
        if (doc is null || doc.Nodes.Count == 0)
        {
            ctx.DrawText(Text("Kein Graph ausgewählt. Der Agent legt Graphen mit graph_update an.", 14, new SolidColorBrush(Ink)), new Point(18, 16));
            return;
        }
        var balance = GraphStore.Balance(doc);
        var inkBrush = new SolidColorBrush(Ink);
        var labelBack = new SolidColorBrush(Color.FromArgb(170, 250, 240, 215));
        using (ctx.PushTransform(View))
        {
            var flowPen = new Pen(new SolidColorBrush(InkLight), 2);
            var effectPen = new Pen(new SolidColorBrush(Purple), 1.8, new DashStyle([5, 3], 0));
            var recipePen = new Pen(new SolidColorBrush(Color.FromArgb(170, InkLight.R, InkLight.G, InkLight.B)), 1.3);
            flowPen = new Pen(new SolidColorBrush(Ink), 2.4);
            foreach (var e in doc.Edges)
            {
                if (!_bodies.TryGetValue(e.From, out var a) || !_bodies.TryGetValue(e.To, out var b) || e.From == e.To) continue;
                var d = b.P - a.P;
                var len = Math.Sqrt(d.X * d.X + d.Y * d.Y);
                if (len < 1) continue;
                var u = d / len;
                Point p1 = a.P + u * (Radius + 2), p2 = b.P - u * (Radius + 4);
                var pen = e.IsFlow ? flowPen : e.IsRecipe ? recipePen : effectPen;
                ctx.DrawLine(pen, p1, p2);
                var n = new Vector(-u.Y, u.X);
                var head = new StreamGeometry();
                using (var g = head.Open())
                {
                    g.BeginFigure(p2, true);
                    g.LineTo(p2 - u * 11 + n * 5.5);
                    g.LineTo(p2 - u * 11 - n * 5.5);
                    g.EndFigure(true);
                }
                ctx.DrawGeometry(pen.Brush, null, head);
                var label = string.Join(" ", new[] { e.Label, e.Value is null ? null : Num(e.Value.Value) + (e.Unit is null ? "" : " " + e.Unit) }.Where(s => s is not null))
                    + (e.Max is { } max ? $" (max. {Num(max)})" : "");
                if (label.Length > 0)
                {
                    var t = Text(label, e.IsRecipe ? 9.5 : 10.5, e.IsFlow || e.IsRecipe ? inkBrush : new SolidColorBrush(Purple));
                    var mid = a.P + d / 2;
                    var r = new Rect(mid.X - t.Width / 2 - 3, mid.Y - t.Height - 3, t.Width + 6, t.Height + 2);
                    ctx.DrawRectangle(labelBack, null, r, 3, 3);
                    ctx.DrawText(t, new Point(r.X + 3, r.Y + 1));
                }
            }
            foreach (var node in doc.Nodes)
            {
                if (!_bodies.TryGetValue(node.Id, out var body)) continue;
                var ring = node.Direction switch
                {
                    "left" => SourceGreen,
                    "right" => SinkRed,
                    _ => InkLight,
                };
                var isAnchor = node.Id == doc.Nodes[0].Id;
                // Medaillon: heller Grund, farbiger Ring (Richtung), Anker in Lila mit Goldrand
                ctx.DrawEllipse(new SolidColorBrush(Color.FromArgb(60, 0, 0, 0)), null, body.P + new Vector(2, 3), Radius, Radius);
                ctx.DrawEllipse(new SolidColorBrush(isAnchor ? Purple : Color.FromRgb(250, 242, 220)),
                    new Pen(new SolidColorBrush(isAnchor ? Gold : ring), isAnchor ? 3 : 2.5), body.P, Radius, Radius);
                if (IconResolver?.Invoke(node) is { } icon)
                    ctx.DrawImage(icon, new Rect(body.P.X - Radius * 0.82, body.P.Y - Radius * 0.82, Radius * 1.64, Radius * 1.64));

                var name = Text(node.Label ?? node.Id, 11.5, inkBrush, FontWeight.SemiBold);
                var nr = new Rect(body.P.X - name.Width / 2 - 4, body.P.Y + Radius + 3, name.Width + 8, name.Height + 2);
                ctx.DrawRectangle(labelBack, null, nr, 3, 3);
                ctx.DrawText(name, new Point(nr.X + 4, nr.Y + 1));

                var b = balance[node.Id];
                var info = node.Value is not null ? Num(node.Value.Value) + (node.Unit is null ? "" : " " + node.Unit) : null;
                if (b.InCount > 0 && b.OutCount > 0 && Math.Abs(b.In - b.Out) > 1e-9)
                    info = (info is null ? "" : info + "  ") + "Δ " + Num(b.In - b.Out);
                if (info is not null)
                {
                    var t = Text(info, 10.5, new SolidColorBrush(b.In - b.Out < -1e-9 && b.InCount > 0 && b.OutCount > 0 ? SinkRed : Ink));
                    var ir = new Rect(body.P.X - t.Width / 2 - 4, body.P.Y - Radius - t.Height - 5, t.Width + 8, t.Height + 2);
                    ctx.DrawRectangle(labelBack, null, ir, 3, 3);
                    ctx.DrawText(t, new Point(ir.X + 4, ir.Y + 1));
                }
            }
        }
        // Titel oben links
        var title = Text(doc.Name, 16, inkBrush, FontWeight.Bold);
        ctx.DrawText(title, new Point(14, 10));
        if (doc.Description is { } desc)
            ctx.DrawText(Text(desc, 11.5, new SolidColorBrush(InkLight)), new Point(14, 12 + title.Height));
    }

    private static FormattedText Text(string s, double size, IBrush brush, FontWeight weight = FontWeight.Normal) =>
        new(s, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            new Typeface(new FontFamily("Palatino Linotype, Georgia, serif"), FontStyle.Normal, weight), size, brush);

    private static string Num(double v) => v.ToString("0.##", CultureInfo.GetCultureInfo("de-DE"));

    // ---------------------------------------------------------------- Export
    /// <summary>Graph als PNG rendern (eigene Kopie der Ansicht, eingepasst). Muss im UI-Thread laufen.</summary>
    public static void RenderToPng(GraphDoc doc, Func<GraphNode, Bitmap?>? icons, Bitmap? background, string path, int width, int height)
    {
        var canvas = new GraphCanvas { IconResolver = icons, Background = background };
        canvas.Measure(new Size(width, height));
        canvas.Arrange(new Rect(0, 0, width, height));
        canvas.Doc = doc;   // rechnet das Layout vor und passt ein
        canvas.Stop();
        canvas.Simulate(600);
        canvas.FitToContent();
        using var rtb = new RenderTargetBitmap(new PixelSize(width, height), new Vector(96, 96));
        rtb.Render(canvas);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        rtb.Save(path);
    }

    // ---------------------------------------------------------------- Maus
    private Point ToWorld(Point screen) => View.Invert().Transform(screen);

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (e.ClickCount == 2) { FitToContent(); return; }
        var pos = e.GetPosition(this);
        var world = ToWorld(pos);
        _dragNode = _bodies.FirstOrDefault(kv =>
        {
            double dx = kv.Value.P.X - world.X, dy = kv.Value.P.Y - world.Y;
            return dx * dx + dy * dy <= Radius * Radius;
        }).Key;
        _panning = _dragNode is null;
        _lastPointer = pos;
        e.Pointer.Capture(this);
        if (_dragNode is not null) Wake();
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var pos = e.GetPosition(this);
        if (_dragNode is not null && _bodies.TryGetValue(_dragNode, out var body))
        {
            body.P = ToWorld(pos);
            Wake();
        }
        else if (_panning)
        {
            _pan += pos - _lastPointer;
            InvalidateVisual();
        }
        _lastPointer = pos;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        _dragNode = null;
        _panning = false;
        e.Pointer.Capture(null);
        Wake();
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        var pos = e.GetPosition(this);
        var before = ToWorld(pos);
        _zoom = Math.Clamp(_zoom * (e.Delta.Y > 0 ? 1.15 : 1 / 1.15), 0.15, 5);
        var after = View.Transform(before);
        _pan += pos - after;
        InvalidateVisual();
    }
}
