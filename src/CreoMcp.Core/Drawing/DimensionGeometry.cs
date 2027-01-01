using System.Globalization;

namespace CreoMcp.Core.Drawing;

/// <summary>A straight line on the sheet.</summary>
public readonly record struct Segment(Point2 A, Point2 B)
{
    public Segment Shift(Point2 d) => new(A + d, B + d);
}

/// <summary>What a shown dimension looks like on the sheet: its text box and its lines (from the DXF block).</summary>
/// <param name="Location">Creo's text position (Dimension2D.Location), sheet units: the middle of the visible text.</param>
/// <param name="TextWidth">Visible length of the text along its direction (0 when unknown).</param>
/// <param name="TextHeight">Height of the text (0 when unknown).</param>
public sealed record DimensionShape(string Symbol, string? View, Box Text, IReadOnlyList<Segment> Lines, Point2 Location, double TextWidth = 0, double TextHeight = 0)
{
    public DimensionShape Shift(Point2 d) => this with
    {
        Text = new Box(Text.MinX + d.X, Text.MinY + d.Y, Text.MaxX + d.X, Text.MaxY + d.Y),
        Lines = Lines.Select(l => l.Shift(d)).ToList(),
        Location = Location + d,
    };
}

/// <summary>The drawn lines and text of one DXF block.</summary>
/// <param name="TextWidth">Length of the text along its direction (MTEXT width × its \W width factor).</param>
public sealed record BlockShape(Box? Text, IReadOnlyList<Segment> Lines, double TextWidth, double TextHeight);

/// <summary>A dimension text that touches something.</summary>
/// <param name="Kind">"text on text", "text on line" (another dimension's line) or "text on view".</param>
public sealed record DimensionCollision(string Symbol, string With, string Kind);

/// <summary>
/// Reads the drawn geometry of Creo's dimensions from the drawing's DXF (each DIMENSION entity points to a block
/// with its MTEXT and LINE entities) and finds overlaps.
/// </summary>
public static class DimensionGeometry
{
    /// <summary>Clearance a text keeps from other texts and lines.</summary>
    public const double Gap = 0.5;

    /// <summary>Block name → text box (null when the block has no text), lines and text size.</summary>
    public static IReadOnlyDictionary<string, BlockShape> ParseBlocks(string dxf)
    {
        var lines = dxf.Replace("\r", "").Split('\n');
        var result = new Dictionary<string, BlockShape>(StringComparer.Ordinal);
        string? block = null;
        var inBlock = false;
        Box? text = null;
        double textW = 0, textH = 0;
        var segs = new List<Segment>();
        string? entity = null;
        var codes = new List<(int Code, string Value)>();

        void FlushEntity()
        {
            if (entity is null) return;
            switch (entity)
            {
                case "LINE":
                {
                    var a = Point(codes, 10); var b = Point(codes, 11);
                    if (a is not null && b is not null) segs.Add(new Segment(a.Value, b.Value));
                    break;
                }
                case "LWPOLYLINE":
                {
                    var xs = codes.Where(c => c.Code == 10).Select(c => Num(c.Value)).ToList();
                    var ys = codes.Where(c => c.Code == 20).Select(c => Num(c.Value)).ToList();
                    for (var i = 0; i + 1 < Math.Min(xs.Count, ys.Count); i++)
                        segs.Add(new Segment(new Point2(xs[i], ys[i]), new Point2(xs[i + 1], ys[i + 1])));
                    break;
                }
                case "MTEXT":
                case "TEXT":
                {
                    var t = TextBox(entity, codes);
                    if (t is not null)
                    {
                        text = text is null ? t.Value.Box : Union(text.Value, t.Value.Box);
                        textW = Math.Max(textW, t.Value.W);
                        textH += t.Value.H;
                    }
                    break;
                }
            }
            entity = null;
            codes.Clear();
        }

        for (var i = 0; i + 1 < lines.Length; i += 2)
        {
            if (!int.TryParse(lines[i].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var code)) continue;
            var value = lines[i + 1].Trim();
            if (code == 0)
            {
                FlushEntity();
                if (value == "BLOCK") { inBlock = true; block = null; text = null; segs = []; textW = 0; textH = 0; }
                else if (value == "ENDBLK")
                {
                    if (inBlock && block is not null) result[block] = new BlockShape(text, segs, textW, textH);
                    inBlock = false;
                }
                else if (inBlock && block is not null) entity = value;
            }
            else if (inBlock && entity is null && block is null && code == 2) block = value;
            else if (entity is not null) codes.Add((code, value));
        }
        return result;
    }

    /// <summary>
    /// Texts that touch other texts, other dimensions' lines, or a view. Each pair of texts is reported once.
    /// </summary>
    public static IReadOnlyList<DimensionCollision> Find(IReadOnlyList<DimensionShape> dims, IReadOnlyList<ArrangeView> views)
    {
        var result = new List<DimensionCollision>();
        for (var i = 0; i < dims.Count; i++)
        {
            var a = dims[i];
            var box = Inflate(a.Text, Gap / 2);
            for (var j = 0; j < dims.Count; j++)
            {
                if (i == j) continue;
                var b = dims[j];
                if (j > i && box.Overlaps(Inflate(b.Text, Gap / 2))) result.Add(new DimensionCollision(a.Symbol, b.Symbol, "text on text"));
                if (b.Lines.Any(l => DimensionArranger.SegmentHitsBox(l.A, l.B, box))) result.Add(new DimensionCollision(a.Symbol, b.Symbol, "text on line"));
            }
            foreach (var v in views)
            {
                if (a.Text.Overlaps(v.Box)) result.Add(new DimensionCollision(a.Symbol, v.Name, "text on view"));
            }
        }
        return result;
    }

    /// <summary>True when the shape's text and lines are clear of the others (texts, lines), the views and the usable area.</summary>
    internal static bool IsFree(DimensionShape s, IEnumerable<DimensionShape> others, IReadOnlyList<ArrangeView> views, Box usable)
    {
        if (s.Text.MinX < usable.MinX || s.Text.MaxX > usable.MaxX || s.Text.MinY < usable.MinY || s.Text.MaxY > usable.MaxY) return false;
        if (views.Any(v => s.Text.Overlaps(Inflate(v.Box, 1)))) return false;
        var box = Inflate(s.Text, Gap);
        foreach (var o in others)
        {
            if (box.Overlaps(o.Text)) return false;
            if (o.Lines.Any(l => DimensionArranger.SegmentHitsBox(l.A, l.B, box))) return false;
            var theirs = Inflate(o.Text, Gap / 2);
            if (s.Lines.Any(l => DimensionArranger.SegmentHitsBox(l.A, l.B, theirs))) return false;
        }
        return true;
    }

    public static Box Inflate(Box b, double d) => new(b.MinX - d, b.MinY - d, b.MaxX + d, b.MaxY + d);

    private static Box Union(Box a, Box b) => new(Math.Min(a.MinX, b.MinX), Math.Min(a.MinY, b.MinY), Math.Max(a.MaxX, b.MaxX), Math.Max(a.MaxY, b.MaxY));

    private static double Num(string s) => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : double.NaN;

    private static Point2? Point(List<(int Code, string Value)> codes, int x)
    {
        var a = codes.FirstOrDefault(c => c.Code == x);
        var b = codes.FirstOrDefault(c => c.Code == x + 10);
        if (a.Value is null || b.Value is null) return null;
        var p = new Point2(Num(a.Value), Num(b.Value));
        return double.IsNaN(p.X) || double.IsNaN(p.Y) ? null : p;
    }

    private static double Get(List<(int Code, string Value)> codes, int code, double fallback)
    {
        var c = codes.FirstOrDefault(c => c.Code == code);
        if (c.Value is null) return fallback;
        var v = Num(c.Value);
        return double.IsNaN(v) ? fallback : v;
    }

    /// <summary>
    /// The text's box. MTEXT: insertion (10/20), direction (11/21), height (40), width (41), attachment (71: 1–9 =
    /// top/middle/bottom × left/center/right). TEXT: insertion, height, rotation (50), width estimated from the length and
    /// the width factor (41).
    /// </summary>
    internal static (Box Box, double W, double H)? TextBox(string kind, List<(int Code, string Value)> codes)
    {
        var p = Point(codes, 10);
        if (p is null) return null;
        var h = Get(codes, 40, double.NaN);
        if (double.IsNaN(h) || h <= 0) return null;
        Point2 u;
        double w;
        double col, row;
        var raw = codes.FirstOrDefault(c => c.Code == 1).Value ?? "";
        if (kind == "MTEXT")
        {
            var dx = Get(codes, 11, 1); var dy = Get(codes, 21, 0);
            var len = Math.Sqrt(dx * dx + dy * dy);
            u = len > 1e-9 ? new Point2(dx / len, dy / len) : new Point2(1, 0);
            var lineCount = 1 + CountOf(raw, "\\P");
            h *= lineCount;
            w = Get(codes, 41, double.NaN);
            if (double.IsNaN(w) || w <= 0) w = Math.Max(1, raw.Length) * 0.8 * h / lineCount;
            // Creo writes the width at full character width and narrows the text with \W (e.g. \W0.65; for Ø6.6).
            var factor = WidthFactor(raw);
            if (factor is > 0 and < 1) w *= factor;
            var att = (int)Get(codes, 71, 1);
            if (att < 1 || att > 9) att = 1;
            col = (att - 1) % 3;
            row = (att - 1) / 3;
        }
        else
        {
            var r = Get(codes, 50, 0) * Math.PI / 180;
            u = new Point2(Math.Cos(r), Math.Sin(r));
            w = Math.Max(1, raw.Length) * 0.8 * h * (Get(codes, 41, 1) is > 0 and <= 1 and var narrow ? narrow : 1);
            col = 0;
            row = 2;
        }
        var n = new Point2(-u.Y, u.X);
        // Lower-left corner in text space: left/center/right shift along u, top/middle/bottom shift along n.
        var bl = new Point2(p.Value.X - u.X * w * col / 2 - n.X * h * (1 - row / 2), p.Value.Y - u.Y * w * col / 2 - n.Y * h * (1 - row / 2));
        Point2[] corners = [bl, new(bl.X + u.X * w, bl.Y + u.Y * w), new(bl.X + n.X * h, bl.Y + n.Y * h), new(bl.X + u.X * w + n.X * h, bl.Y + u.Y * w + n.Y * h)];
        return (new Box(corners.Min(c => c.X), corners.Min(c => c.Y), corners.Max(c => c.X), corners.Max(c => c.Y)), w, h);
    }

    private static double WidthFactor(string raw)
    {
        var i = raw.IndexOf("\\W", StringComparison.Ordinal);
        if (i < 0) return 1;
        var end = raw.IndexOf(';', i);
        return end > i + 2 && double.TryParse(raw[(i + 2)..end], NumberStyles.Float, CultureInfo.InvariantCulture, out var f) ? f : 1;
    }

    private static int CountOf(string s, string part)
    {
        var count = 0;
        for (var i = s.IndexOf(part, StringComparison.Ordinal); i >= 0; i = s.IndexOf(part, i + part.Length, StringComparison.Ordinal)) count++;
        return count;
    }
}
