using System.Globalization;

namespace CreoMcp.Core.Drawing;

/// <summary>One thing drawn on the sheet, from the drawing's DXF.</summary>
/// <param name="Kind">The DXF entity: LINE, DIMENSION, MTEXT, INSERT (a symbol), ACAD_TABLE...</param>
public sealed record SheetItem(string Kind, Box Box);

/// <summary>A single line on the sheet. Creo writes a shown axis as such lines with the line type CENTER.</summary>
public sealed record SheetLine(Point2 A, Point2 B, string? LineType)
{
    public Point2 Middle => new((A.X + B.X) / 2, (A.Y + B.Y) / 2);
}

/// <summary>
/// Everything Creo draws on the sheet as boxes: frame, title block, symbols, notes, dimensions and view edges
///. Blocks are resolved with their insertion, scale and rotation. Text widths are estimates.
/// </summary>
public static class SheetScene
{
    private const int MaxDepth = 8;

    private sealed class Entity(string kind)
    {
        public string Kind { get; } = kind;
        public List<(int Code, string Value)> Codes { get; } = [];
        public double Number(int code, double fallback)
        {
            foreach (var c in Codes)
                if (c.Code == code) return double.TryParse(c.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : fallback;
            return fallback;
        }
        public string? Text(int code) => Codes.Where(c => c.Code == code).Select(c => c.Value).FirstOrDefault();
    }

    private sealed class Block
    {
        public Point2 Base;
        public List<Entity> Entities { get; } = [];
    }

    public static IReadOnlyList<SheetItem> Parse(string dxf)
    {
        var (blocks, top) = Read(dxf);
        var result = new List<SheetItem>();
        foreach (var e in top)
        {
            var points = Points(e, blocks, 0).ToList();
            if (points.Count == 0) continue;
            result.Add(new SheetItem(e.Kind, new Box(points.Min(p => p.X), points.Min(p => p.Y), points.Max(p => p.X), points.Max(p => p.Y))));
        }
        return result;
    }

    /// <summary>The lines that lie directly on the sheet (not those inside symbols, tables and dimensions).</summary>
    public static IReadOnlyList<SheetLine> Lines(string dxf) =>
        [.. Read(dxf).Top.Where(e => e.Kind == "LINE").Select(e =>
            new SheetLine(new(e.Number(10, 0), e.Number(20, 0)), new(e.Number(11, 0), e.Number(21, 0)), e.Text(6)))];

    private static (Dictionary<string, Block> Blocks, List<Entity> Top) Read(string dxf)
    {
        var lines = dxf.Replace("\r", "").Split('\n');
        var blocks = new Dictionary<string, Block>(StringComparer.Ordinal);
        var top = new List<Entity>();
        string? section = null;
        Block? block = null;
        Entity? header = null, current = null;
        var sectionStarts = false;
        for (var i = 0; i + 1 < lines.Length; i += 2)
        {
            if (!int.TryParse(lines[i].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var code)) continue;
            var value = lines[i + 1].Trim();
            if (code != 0)
            {
                if (sectionStarts && code == 2) section = value;
                sectionStarts = false;
                (current ?? header)?.Codes.Add((code, value));
                continue;
            }
            // The block's own name and base point are complete when its first entity (or its end) comes.
            if (header is not null)
            {
                block = new Block { Base = new Point2(header.Number(10, 0), header.Number(20, 0)) };
                if (header.Text(2) is { } name) blocks[name] = block;
                header = null;
            }
            current = null;
            sectionStarts = value == "SECTION";
            switch (value)
            {
                case "SECTION" or "ENDSEC" or "EOF":
                    section = null;
                    break;
                case "BLOCK" when section == "BLOCKS":
                    header = new Entity(value);
                    break;
                case "ENDBLK":
                    block = null;
                    break;
                default:
                    if (section == "ENTITIES") top.Add(current = new Entity(value));
                    else if (section == "BLOCKS" && block is not null) block.Entities.Add(current = new Entity(value));
                    break;
            }
        }
        return (blocks, top);
    }

    private static IEnumerable<Point2> Points(Entity e, Dictionary<string, Block> blocks, int depth)
    {
        switch (e.Kind)
        {
            case "LINE":
                return [new(e.Number(10, 0), e.Number(20, 0)), new(e.Number(11, 0), e.Number(21, 0))];
            case "LWPOLYLINE" or "LEADER":
                return Pairs(e, 10);
            case "SOLID":
                return Pairs(e, 10).Concat(Pairs(e, 11)).Concat(Pairs(e, 12)).Concat(Pairs(e, 13));
            case "CIRCLE" or "ARC":
            {
                // Points along the curve: an arc can be a small part of a large circle, e.g. the brackets of a symbol.
                double x = e.Number(10, 0), y = e.Number(20, 0), r = e.Number(40, 0);
                double from = e.Kind == "ARC" ? e.Number(50, 0) : 0, sweep = e.Kind == "ARC" ? (e.Number(51, 360) - from) % 360 : 360;
                if (sweep <= 0) sweep += 360;
                var steps = (int)Math.Ceiling(sweep / 5);
                return Enumerable.Range(0, steps + 1).Select(i => (from + sweep * i / steps) * Math.PI / 180).Select(a => new Point2(x + r * Math.Cos(a), y + r * Math.Sin(a)));
            }
            case "TEXT" or "MTEXT":
                if (string.IsNullOrWhiteSpace(e.Text(1))) return [];
                return DimensionGeometry.TextBox(e.Kind, e.Codes) is { } t ? [new(t.Box.MinX, t.Box.MinY), new(t.Box.MaxX, t.Box.MaxY)] : [];
            case "DIMENSION":
                // Its block is written in sheet coordinates.
                return Inside(e, blocks, depth);
            case "INSERT" or "ACAD_TABLE":
            {
                var insert = e.Kind == "INSERT";
                double sx = insert ? e.Number(41, 1) : 1, sy = insert ? e.Number(42, 1) : 1, a = insert ? e.Number(50, 0) * Math.PI / 180 : 0;
                double x = e.Number(10, 0), y = e.Number(20, 0), cos = Math.Cos(a), sin = Math.Sin(a);
                var origin = e.Text(2) is { } name && blocks.TryGetValue(name, out var b) ? b.Base : new Point2(0, 0);
                return Inside(e, blocks, depth).Select(p => p - origin).Select(p => new Point2(x + p.X * sx * cos - p.Y * sy * sin, y + p.X * sx * sin + p.Y * sy * cos));
            }
            default:
                return []; // hatches, points and the like: inside something else
        }
    }

    private static IEnumerable<Point2> Inside(Entity e, Dictionary<string, Block> blocks, int depth) =>
        depth < MaxDepth && e.Text(2) is { } name && blocks.TryGetValue(name, out var block) ? block.Entities.SelectMany(x => Points(x, blocks, depth + 1)).ToList() : [];

    private static List<Point2> Pairs(Entity e, int code)
    {
        var xs = e.Codes.Where(c => c.Code == code).Select(c => c.Value).ToList();
        var ys = e.Codes.Where(c => c.Code == code + 10).Select(c => c.Value).ToList();
        var result = new List<Point2>();
        for (var i = 0; i < Math.Min(xs.Count, ys.Count); i++)
            if (double.TryParse(xs[i], NumberStyles.Float, CultureInfo.InvariantCulture, out var x) && double.TryParse(ys[i], NumberStyles.Float, CultureInfo.InvariantCulture, out var y))
                result.Add(new Point2(x, y));
        return result;
    }
}
