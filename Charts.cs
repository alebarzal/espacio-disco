using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Immutable;

namespace EspacioDisco;

public static class Palette
{
    public static readonly Color Background = Color.FromRgb(0x1E, 0x20, 0x26);
    public static readonly Color SyntheticColor = Color.FromRgb(0x55, 0x5A, 0x66);
    public static readonly Color OthersColor = Color.FromRgb(0x43, 0x47, 0x51);

    public static double TopHue(int index) => (205 + index * 137.508) % 360;

    /// <summary>Color de un hijo directo de la carpeta visible (igual en anillos, bloques y lista).</summary>
    public static Color Top(Node n, int index) => ForNode(n, TopHue(index), 0);

    public static Color ForNode(Node n, double hue, int depth) => n.Kind switch
    {
        NodeKind.File => Shade(Categories.Colors[n.Category], depth),
        NodeKind.Synthetic => SyntheticColor,
        NodeKind.Others => OthersColor,
        _ => Hsl(hue, Math.Max(0.28, 0.62 - 0.07 * depth), Math.Min(0.78, 0.52 + 0.055 * depth)),
    };

    private static Color Shade(Color c, int depth)
    {
        double k = 1 - Math.Min(0.35, depth * 0.07);
        return Color.FromRgb((byte)(c.R * k), (byte)(c.G * k), (byte)(c.B * k));
    }

    public static Color Hsl(double h, double s, double l)
    {
        h = ((h % 360) + 360) % 360 / 360.0;
        double q = l < 0.5 ? l * (1 + s) : l + s - l * s, p = 2 * l - q;
        double Hue(double t)
        {
            if (t < 0) t += 1; if (t > 1) t -= 1;
            if (t < 1 / 6.0) return p + (q - p) * 6 * t;
            if (t < 0.5) return q;
            if (t < 2 / 3.0) return p + (q - p) * (2 / 3.0 - t) * 6;
            return p;
        }
        return Color.FromRgb((byte)(Hue(h + 1 / 3.0) * 255), (byte)(Hue(h) * 255), (byte)(Hue(h - 1 / 3.0) * 255));
    }

    public static IBrush Brush(Color c) => new ImmutableSolidColorBrush(c);
}

/// <summary>Barra horizontal redondeada (valor de 0 a 1).</summary>
public sealed class Bar : Control
{
    public static readonly StyledProperty<double> ValueProperty = AvaloniaProperty.Register<Bar, double>(nameof(Value));
    public static readonly StyledProperty<IBrush?> FillProperty = AvaloniaProperty.Register<Bar, IBrush?>(nameof(Fill));
    public static readonly StyledProperty<IBrush?> TrackProperty = AvaloniaProperty.Register<Bar, IBrush?>(nameof(Track),
        new ImmutableSolidColorBrush(Color.FromRgb(0x2E, 0x31, 0x3A)));

    static Bar() => AffectsRender<Bar>(ValueProperty, FillProperty, TrackProperty);

    public double Value { get => GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
    public IBrush? Fill { get => GetValue(FillProperty); set => SetValue(FillProperty, value); }
    public IBrush? Track { get => GetValue(TrackProperty); set => SetValue(TrackProperty, value); }

    public override void Render(DrawingContext dc)
    {
        var r = new Rect(Bounds.Size);
        double rad = r.Height / 2;
        dc.DrawRectangle(Track, null, r, rad, rad);
        double v = Math.Clamp(Value, 0, 1);
        if (v > 0) dc.DrawRectangle(Fill, null, new Rect(0, 0, Math.Max(r.Height, r.Width * v), r.Height), rad, rad);
    }
}

/// <summary>Base común: capa superpuesta para el resaltado y la etiqueta flotante.</summary>
public abstract class ChartBase : Control
{
    private sealed class OverlayLayer : Control
    {
        public ChartBase Owner = null!;
        public override void Render(DrawingContext dc) => Owner.RenderOverlay(dc);
    }

    private readonly OverlayLayer _overlay;
    protected bool Dirty = true;
    protected Point Mouse;
    protected Node? Hover;

    public Node? FocusNode { get; private set; }

    /// <summary>Clic izquierdo sobre un elemento.</summary>
    public event Action<Node>? ItemClicked;
    /// <summary>Clic derecho sobre un elemento.</summary>
    public event Action<Node>? ItemMenu;
    /// <summary>Clic en el centro (subir de nivel).</summary>
    public event Action? BackgroundClicked;

    protected static readonly Typeface UiFont = new(FontFamily.Default, FontStyle.Normal, FontWeight.Normal);
    protected static readonly Typeface UiFontBold = new(FontFamily.Default, FontStyle.Normal, FontWeight.SemiBold);
    private static readonly Cursor HandCursor = new(StandardCursorType.Hand);

    protected ChartBase()
    {
        _overlay = new OverlayLayer { Owner = this, IsHitTestVisible = false };
        VisualChildren.Add(_overlay);
        ClipToBounds = true;
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        _overlay.Measure(availableSize);
        return new Size(0, 0);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        _overlay.Arrange(new Rect(finalSize));
        if (finalSize != _lastSize) { _lastSize = finalSize; Dirty = true; }
        return finalSize;
    }

    private Size _lastSize;

    public void SetFocus(Node? n) { FocusNode = n; Hover = null; Refresh(); }

    public void Refresh() { Dirty = true; InvalidateVisual(); _overlay.InvalidateVisual(); }

    protected double W => Bounds.Width;
    protected double H => Bounds.Height;

    protected abstract Node? HitNode(Point p);
    protected abstract void DrawHighlight(DrawingContext dc, Node n);
    protected virtual bool OverBackground(Point p) => false;
    protected virtual void DrawExtraOverlay(DrawingContext dc) { }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        Mouse = e.GetPosition(this);
        Hover = HitNode(Mouse);
        Cursor = Hover != null || OverBackground(Mouse) ? HandCursor : Cursor.Default;
        _overlay.InvalidateVisual();
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        Hover = null;
        Mouse = new Point(-1000, -1000);
        _overlay.InvalidateVisual();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        var p = e.GetPosition(this);
        var n = HitNode(p);
        if (e.InitialPressMouseButton == MouseButton.Right)
        {
            if (n != null) { ItemMenu?.Invoke(n); e.Handled = true; }
            return;
        }
        if (e.InitialPressMouseButton != MouseButton.Left) return;
        if (n != null) ItemClicked?.Invoke(n);
        else if (OverBackground(p)) BackgroundClicked?.Invoke();
    }

    private void RenderOverlay(DrawingContext dc)
    {
        DrawExtraOverlay(dc);
        if (Hover == null || FocusNode == null) return;
        DrawHighlight(dc, Hover);
        var lines = new List<(string text, bool bold, double size, IBrush brush)>
        {
            (Hover.Name, true, 13, Brushes.White),
        };
        string pct = FocusNode.Size > 0 ? Fmt.Pct(100.0 * Hover.Size / FocusNode.Size) : "";
        lines.Add(($"{Fmt.Size(Hover.Size)}  ·  {pct} de {FocusNode.Name}", false, 12, Brushes.White));
        if (Hover.IsDir) lines.Add(($"{Fmt.Count(Hover.Files)} archivos" + (Hover.Denied ? "  ·  sin acceso a parte del contenido" : ""), false, 11.5, DimBrush));
        else if (Hover.Kind == NodeKind.File) lines.Add((Categories.Names[Hover.Category], false, 11.5, DimBrush));
        else if (Hover.Kind == NodeKind.Synthetic) lines.Add(("Memoria virtual, instantáneas, carpetas protegidas…", false, 11.5, DimBrush));
        if (Hover.IsReal && Hover.Day > 0) lines.Add(($"Último cambio {Fmt.Ago(Hover.Day)}", false, 11, DimBrush));
        if (Hover.IsReal && Hover.Parent != null) lines.Add((Hover.FullPath, false, 11, DimBrush));
        if (Hover.IsDir) lines.Add(("Clic para entrar  ·  clic derecho para más opciones", false, 11, HintBrush));
        else if (Hover.IsReal) lines.Add(("Clic derecho para más opciones", false, 11, HintBrush));
        DrawTooltip(dc, lines);
    }

    protected static readonly IBrush DimBrush = Palette.Brush(Color.FromRgb(0xA4, 0xAA, 0xB6));
    private static readonly IBrush HintBrush = Palette.Brush(Color.FromRgb(0x7F, 0xB4, 0xFF));
    private static readonly IBrush TipBg = Palette.Brush(Color.FromArgb(0xF2, 0x2A, 0x2D, 0x35));
    private static readonly IPen TipBorder = new Pen(Palette.Brush(Color.FromRgb(0x3C, 0x40, 0x4A)), 1);

    protected static FormattedText Text(string s, double size, IBrush b, bool bold = false, double maxWidth = 0)
    {
        var ft = new FormattedText(s, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, bold ? UiFontBold : UiFont, size, b)
        {
            Trimming = TextTrimming.CharacterEllipsis,
            MaxLineCount = 1,
        };
        if (maxWidth > 0) ft.MaxTextWidth = Math.Max(1, maxWidth);
        return ft;
    }

    private void DrawTooltip(DrawingContext dc, List<(string text, bool bold, double size, IBrush brush)> lines)
    {
        const double pad = 10, maxW = 420;
        var fts = lines.Select(l => Text(l.text, l.size, l.brush, l.bold, maxW)).ToList();
        double w = Math.Min(maxW, fts.Max(f => f.WidthIncludingTrailingWhitespace)) + pad * 2;
        double h = fts.Sum(f => f.Height + 2) + pad * 2 - 2;
        double x = Mouse.X + 18, y = Mouse.Y + 18;
        if (x + w > W - 4) x = Mouse.X - w - 12;
        if (y + h > H - 4) y = Mouse.Y - h - 12;
        x = Math.Max(4, x); y = Math.Max(4, y);
        dc.DrawRectangle(TipBg, TipBorder, new Rect(x, y, w, h), 8, 8);
        double cy = y + pad;
        foreach (var f in fts) { dc.DrawText(f, new Point(x + pad, cy)); cy += f.Height + 2; }
    }
}

/// <summary>Gráfica de anillos concéntricos (sunburst).</summary>
public sealed class SunburstChart : ChartBase
{
    public int Rings { get; set; } = 5;
    public double InnerFraction { get; set; } = 0.27;
    public bool SimpleCenter { get; set; }

    private sealed class Seg
    {
        public Node N = null!;
        public int Ring;
        public double A0, A1;
        public IBrush Fill = null!;
        public Geometry Geo = null!;
    }

    private readonly List<Seg> _segs = new();
    private readonly Dictionary<Node, Seg> _byNode = new();
    private Point _c;
    private double _r, _r0, _ringW;
    private static readonly IBrush HoverFill = Palette.Brush(Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF));
    private static readonly IPen HoverPen = new Pen(Brushes.White, 2);
    private static readonly IBrush CenterFill = Palette.Brush(Color.FromRgb(0x26, 0x29, 0x30));
    private static readonly IBrush CenterHover = Palette.Brush(Color.FromRgb(0x30, 0x34, 0x3D));
    private static readonly IPen Sep = new Pen(Palette.Brush(Palette.Background), 1);

    private void Build()
    {
        _segs.Clear(); _byNode.Clear();
        _r = Math.Min(W, H) / 2 - 6;
        _c = new Point(W / 2, H / 2);
        if (_r < 30 || FocusNode == null) return;
        _r0 = _r * InnerFraction;
        _ringW = (_r - _r0) / Rings;
        Layout(FocusNode, 0, -Math.PI / 2, 1.5 * Math.PI, 0);
    }

    private void Layout(Node n, int ring, double a0, double a1, double hue)
    {
        if (ring >= Rings || n.Children == null || n.Size <= 0) return;
        double span = a1 - a0, a = a0, outer = _r0 + (ring + 1) * _ringW;
        int i = 0;
        foreach (var child in n.Children)
        {
            double s = span * child.Size / n.Size;
            if (s * outer < 1.6) break; // el resto es todavía más pequeño
            double h = ring == 0 ? Palette.TopHue(i) : hue + ((i % 5) - 2) * 5;
            var seg = new Seg
            {
                N = child, Ring = ring, A0 = a, A1 = a + s,
                Fill = Palette.Brush(Palette.ForNode(child, h, ring)),
                Geo = Sector(_c, _r0 + ring * _ringW, outer, a, a + s),
            };
            _segs.Add(seg);
            _byNode[child] = seg;
            Layout(child, ring + 1, a, a + s, h);
            a += s; i++;
        }
    }

    private static Geometry Sector(Point c, double r0, double r1, double a0, double a1)
    {
        if (a1 - a0 >= 2 * Math.PI - 1e-4) a1 = a0 + 2 * Math.PI - 1e-4;
        bool large = a1 - a0 > Math.PI;
        Point P(double r, double a) => new(c.X + r * Math.Cos(a), c.Y + r * Math.Sin(a));
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            ctx.BeginFigure(P(r0, a0), true);
            ctx.LineTo(P(r1, a0));
            ctx.ArcTo(P(r1, a1), new Size(r1, r1), 0, large, SweepDirection.Clockwise);
            ctx.LineTo(P(r0, a1));
            ctx.ArcTo(P(r0, a0), new Size(r0, r0), 0, large, SweepDirection.CounterClockwise);
            ctx.EndFigure(true);
        }
        return g;
    }

    public override void Render(DrawingContext dc)
    {
        if (Dirty) { Build(); Dirty = false; }
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(Bounds.Size));
        if (FocusNode == null || _r < 30) return;

        foreach (var s in _segs) dc.DrawGeometry(s.Fill, Sep, s.Geo);

        // Etiquetas en los trozos grandes de los dos primeros anillos
        foreach (var s in _segs)
        {
            if (s.Ring > 1 || SimpleCenter) continue;
            double mid = (s.A0 + s.A1) / 2, rm = _r0 + (s.Ring + 0.5) * _ringW;
            double arc = (s.A1 - s.A0) * rm;
            if (arc < 64 || _ringW < 26) continue;
            var t = Text(s.N.Name, 11.5, Brushes.White, true, Math.Min(arc * 0.8, _ringW * 1.7));
            var sz = Text(Fmt.Size(s.N.Size), 10.5, Brushes.White);
            var p = new Point(_c.X + rm * Math.Cos(mid), _c.Y + rm * Math.Sin(mid));
            using (dc.PushOpacity(0.95))
            {
                dc.DrawText(t, new Point(p.X - t.Width / 2, p.Y - t.Height + 1));
                dc.DrawText(sz, new Point(p.X - sz.Width / 2, p.Y + 1));
            }
        }

        DrawCenter(dc, false);
    }

    private void DrawCenter(DrawingContext dc, bool hover)
    {
        if (FocusNode == null || _r < 30) return;
        dc.DrawEllipse(hover ? CenterHover : CenterFill, Sep, _c, _r0 - 2, _r0 - 2);
        double maxW = _r0 * 1.6;
        var name = Text(FocusNode.Name, Math.Clamp(_r0 / 7, 11, 17), Brushes.White, true, maxW);
        var size = Text(Fmt.Size(FocusNode.Size), Math.Clamp(_r0 / 4.2, 14, 30), Brushes.White, true, maxW);
        double y = _c.Y - (name.Height + size.Height) / 2 - (SimpleCenter ? 0 : 8);
        dc.DrawText(name, new Point(_c.X - name.Width / 2, y));
        dc.DrawText(size, new Point(_c.X - size.Width / 2, y + name.Height));
        if (!SimpleCenter)
        {
            var sub = Text(FocusNode.Parent != null ? "↑ clic para subir" : $"{Fmt.Count(FocusNode.Files)} archivos", 11, DimBrush, false, maxW);
            dc.DrawText(sub, new Point(_c.X - sub.Width / 2, y + name.Height + size.Height + 4));
        }
    }

    protected override void DrawExtraOverlay(DrawingContext dc)
    {
        if (OverBackground(Mouse)) DrawCenter(dc, true);
    }

    protected override bool OverBackground(Point p) =>
        !SimpleCenter && FocusNode?.Parent != null && Dist(p) < _r0;

    private double Dist(Point p) { double dx = p.X - _c.X, dy = p.Y - _c.Y; return Math.Sqrt(dx * dx + dy * dy); }

    protected override Node? HitNode(Point p)
    {
        double r = Dist(p);
        if (r < _r0 || r > _r || _ringW <= 0) return null;
        int ring = (int)((r - _r0) / _ringW);
        double a = Math.Atan2(p.Y - _c.Y, p.X - _c.X);
        if (a < -Math.PI / 2) a += 2 * Math.PI;
        foreach (var s in _segs)
            if (s.Ring == ring && a >= s.A0 && a < s.A1) return s.N;
        return null;
    }

    protected override void DrawHighlight(DrawingContext dc, Node n)
    {
        if (_byNode.TryGetValue(n, out var s)) dc.DrawGeometry(HoverFill, HoverPen, s.Geo);
    }
}

/// <summary>Mapa de bloques (treemap) con dos niveles.</summary>
public sealed class TreemapChart : ChartBase
{
    private sealed class Cell
    {
        public Node N = null!;
        public Rect R;
        public int Level;
        public IBrush Fill = null!;
    }

    private readonly List<Cell> _cells = new();
    private static readonly IPen Sep = new Pen(Palette.Brush(Palette.Background), 2);
    private static readonly IPen HoverPen = new Pen(Brushes.White, 2);
    private static readonly IBrush HoverFill = Palette.Brush(Color.FromArgb(0x38, 0xFF, 0xFF, 0xFF));
    private static readonly IBrush HeaderShade = Palette.Brush(Color.FromArgb(0x55, 0x00, 0x00, 0x00));
    private const double Header = 20;

    private void Build()
    {
        _cells.Clear();
        if (FocusNode == null || W < 40 || H < 40) return;
        int i = 0;
        foreach (var (n, r) in Squarify(FocusNode, new Rect(0, 0, W, H), 40))
        {
            double hue = Palette.TopHue(i);
            _cells.Add(new Cell { N = n, R = r, Level = 0, Fill = Palette.Brush(Palette.ForNode(n, hue, 0)) });
            if (HasInner(n, r))
            {
                var inner = new Rect(r.X + 3, r.Y + Header, r.Width - 6, r.Height - Header - 3);
                int j = 0;
                foreach (var (cn, cr) in Squarify(n, inner, 24))
                {
                    double h = hue + ((j % 5) - 2) * 5;
                    _cells.Add(new Cell { N = cn, R = cr, Level = 1, Fill = Palette.Brush(Palette.ForNode(cn, h, 1)) });
                    j++;
                }
            }
            i++;
        }
    }

    private static bool HasInner(Node n, Rect r) => n.IsDir && n.Children?.Count > 0 && r.Width > 70 && r.Height > 50;

    /// <summary>Algoritmo "squarified"; los elementos diminutos se agrupan en un bloque final.</summary>
    private static List<(Node, Rect)> Squarify(Node parent, Rect rect, double minArea)
    {
        var result = new List<(Node, Rect)>();
        if (parent.Children == null || parent.Size <= 0 || rect.Width <= 1 || rect.Height <= 1) return result;
        double scale = rect.Width * rect.Height / parent.Size;
        var items = new List<(Node n, double a)>();
        long restSize = 0; int restCount = 0;
        foreach (var c in parent.Children)
        {
            double a = c.Size * scale;
            if (a >= minArea) items.Add((c, a));
            else if (c.Size > 0) { restSize += c.Size; restCount++; }
        }
        if (restCount > 0)
            items.Add((new Node { Name = $"{Fmt.Count(restCount)} elementos más pequeños", Kind = NodeKind.Others, Size = restSize, Parent = parent }, restSize * scale));

        int i = 0;
        var r = rect;
        while (i < items.Count)
        {
            double side = Math.Min(r.Width, r.Height);
            if (side <= 0.5) break;
            int start = i; double sum = 0, worst = double.MaxValue;
            while (i < items.Count)
            {
                double nsum = sum + items[i].a;
                double max = items[i].a, min = items[i].a;
                for (int k = start; k < i; k++) { max = Math.Max(max, items[k].a); min = Math.Min(min, items[k].a); }
                double s2 = nsum * nsum, side2 = side * side;
                double w = Math.Max(side2 * max / s2, s2 / (side2 * min));
                if (i > start && w > worst) break;
                worst = w; sum = nsum; i++;
            }
            if (r.Width >= r.Height)
            {
                double colW = sum / r.Height, y = r.Y;
                for (int k = start; k < i; k++)
                {
                    double hh = items[k].a / colW;
                    result.Add((items[k].n, new Rect(r.X, y, colW, hh)));
                    y += hh;
                }
                r = new Rect(r.X + colW, r.Y, Math.Max(0, r.Width - colW), r.Height);
            }
            else
            {
                double rowH = sum / r.Width, x = r.X;
                for (int k = start; k < i; k++)
                {
                    double ww = items[k].a / rowH;
                    result.Add((items[k].n, new Rect(x, r.Y, ww, rowH)));
                    x += ww;
                }
                r = new Rect(r.X, r.Y + rowH, r.Width, Math.Max(0, r.Height - rowH));
            }
        }
        return result;
    }

    public override void Render(DrawingContext dc)
    {
        if (Dirty) { Build(); Dirty = false; }
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(Bounds.Size));
        foreach (var c in _cells)
        {
            dc.DrawRectangle(c.Fill, Sep, c.R);
            if (c.Level == 0)
            {
                if (HasInner(c.N, c.R)) dc.DrawRectangle(HeaderShade, null, new Rect(c.R.X + 1, c.R.Y + 1, c.R.Width - 2, Header - 2));
                if (c.R.Width > 46 && c.R.Height > 18)
                    dc.DrawText(Text($"{c.N.Name}  {Fmt.Size(c.N.Size)}", 11.5, Brushes.White, true, c.R.Width - 10), new Point(c.R.X + 5, c.R.Y + 3));
            }
            else if (c.R.Width > 60 && c.R.Height > 34)
            {
                var t = Text(c.N.Name, 11, Brushes.White, false, c.R.Width - 8);
                var s = Text(Fmt.Size(c.N.Size), 10.5, Brushes.White, false, c.R.Width - 8);
                using (dc.PushOpacity(0.92))
                {
                    dc.DrawText(t, new Point(c.R.X + 4, c.R.Y + 3));
                    dc.DrawText(s, new Point(c.R.X + 4, c.R.Y + 3 + t.Height));
                }
            }
        }
    }

    protected override Node? HitNode(Point p)
    {
        for (int i = _cells.Count - 1; i >= 0; i--)
            if (_cells[i].Level == 1 && _cells[i].R.Contains(p)) return _cells[i].N;
        for (int i = _cells.Count - 1; i >= 0; i--)
            if (_cells[i].R.Contains(p)) return _cells[i].N;
        return null;
    }

    protected override void DrawHighlight(DrawingContext dc, Node n)
    {
        var c = _cells.LastOrDefault(x => x.N == n);
        if (c != null) dc.DrawRectangle(HoverFill, HoverPen, c.R);
    }
}
