namespace CreoMcp.Core.Drawing;

/// <summary>An axis-aligned rectangle on the sheet.</summary>
public readonly record struct Box(double MinX, double MinY, double MaxX, double MaxY)
{
    public double Width => MaxX - MinX;
    public double Height => MaxY - MinY;
    public Point2 Center => new((MinX + MaxX) / 2, (MinY + MaxY) / 2);
    public bool Contains(Point2 p, double margin = 0) =>
        p.X >= MinX - margin && p.X <= MaxX + margin && p.Y >= MinY - margin && p.Y <= MaxY + margin;
    public bool Overlaps(Box o) => MinX < o.MaxX && o.MinX < MaxX && MinY < o.MaxY && o.MinY < MaxY;
    public static Box Around(Point2 center, double[] size) =>
        new(center.X - size[0] / 2, center.Y - size[1] / 2, center.X + size[0] / 2, center.Y + size[1] / 2);
}

public sealed record ArrangeView(string Name, Box Box);

/// <summary>A shown dimension with its DXF geometry.</summary>
/// <param name="Location">Creo's text position (what Dimension2D.Location sets), sheet units.</param>
public sealed record ArrangeDimension(string Symbol, string View, Point2 Location, DxfDimension Dxf);

public sealed record DimensionMove(string Symbol, Point2 From, Point2 To, string Placement);

public sealed record DimensionLeft(string Symbol, string Reason);

public sealed record ArrangeResult(IReadOnlyList<DimensionMove> Moves, IReadOnlyList<DimensionLeft> Left);

/// <summary>
/// First layout of a drawing's dimensions: horizontal dimensions in rows above or below their view,
/// vertical ones in columns left or right of it, each on the side nearer to the measured geometry while there is room;
/// short spans nearest the view, chains in one row. Diameter and radius texts inside a view are moved out diagonally.
/// </summary>
public static class DimensionArranger
{
    /// <summary>Distance from the view's edge to the first dimension line.</summary>
    public const double FirstRow = 10;
    /// <summary>Distance between stacked dimension lines.</summary>
    public const double RowStep = 7;
    /// <summary>Room a dimension needs beyond its line (text height and a gap).</summary>
    public const double TextRoom = 5;

    public static ArrangeResult Arrange(IReadOnlyList<ArrangeView> views, IReadOnlyList<ArrangeDimension> dims, Box usable)
    {
        var moves = new List<DimensionMove>();
        var left = new List<DimensionLeft>();
        // Obstacles: all views, plus the bands of rows placed so far.
        var obstacles = views.Select(v => v.Box).ToList();

        foreach (var view in views.OrderByDescending(v => v.Box.Width * v.Box.Height))
        {
            var mine = dims.Where(d => string.Equals(d.View, view.Name, StringComparison.OrdinalIgnoreCase)).ToList();
            var others = obstacles.Where(o => o != view.Box).ToList();
            var sides = new Dictionary<Side, List<(double Min, double Max)>[]>();
            var linear = new List<(ArrangeDimension D, bool Horizontal, double Min, double Max, double Origin)>();

            foreach (var d in mine)
            {
                var x = d.Dxf;
                if (x.Kind == 0 && x.P13 is { } a && x.P14 is { } b && x.P11 is not null)
                {
                    var angle = ((x.Angle % 180) + 180) % 180;
                    if (Math.Abs(angle) < 1 || Math.Abs(angle - 180) < 1)
                        linear.Add((d, true, Math.Min(a.X, b.X), Math.Max(a.X, b.X), (a.Y + b.Y) / 2));
                    else if (Math.Abs(angle - 90) < 1)
                        linear.Add((d, false, Math.Min(a.Y, b.Y), Math.Max(a.Y, b.Y), (a.X + b.X) / 2));
                    else
                        left.Add(new DimensionLeft(d.Symbol, "neither horizontal nor vertical"));
                }
                else if (x.Kind is not (3 or 4))
                {
                    left.Add(new DimensionLeft(d.Symbol, x.Kind == 2 || x.Kind == 5 ? "angular dimensions are not arranged" : "this kind of dimension is not arranged"));
                }
            }

            // Short spans first, so they sit nearest the view and longer ones (overall sizes) go outside.
            foreach (var l in linear.OrderBy(l => l.Max - l.Min))
            {
                var center = view.Box.Center;
                Side near = l.Horizontal ? (l.Origin >= center.Y ? Side.Above : Side.Below) : (l.Origin >= center.X ? Side.Right : Side.Left);
                Side far = Opposite(near);
                // On a tie (geometry in the middle), take the side with more room.
                if (Math.Abs(l.Origin - (l.Horizontal ? center.Y : center.X)) < 1e-6 && Room(view.Box, far, others, usable) > Room(view.Box, near, others, usable))
                {
                    (near, far) = (far, near);
                }
                var placed = false;
                foreach (var side in new[] { near, far })
                {
                    var rows = sides.TryGetValue(side, out var r) ? r : sides[side] = Enumerable.Range(0, 20).Select(_ => new List<(double, double)>()).ToArray();
                    var room = Room(view.Box, side, others, usable);
                    for (var row = 0; row < rows.Length; row++)
                    {
                        var offset = FirstRow + row * RowStep;
                        if (offset + TextRoom > room) break;
                        if (rows[row].Any(s => Math.Min(s.Item2, l.Max) - Math.Max(s.Item1, l.Min) > 0.5)) continue;
                        rows[row].Add((l.Min, l.Max));
                        var line = side switch
                        {
                            Side.Above => view.Box.MaxY + offset,
                            Side.Below => view.Box.MinY - offset,
                            Side.Right => view.Box.MaxX + offset,
                            _ => view.Box.MinX - offset,
                        };
                        var mid = (l.Min + l.Max) / 2;
                        var textMid = l.Horizontal ? new Point2(mid, line) : new Point2(line, mid);
                        // Creo's Location is a fixed offset from the DXF text middle (the text sits beside its line).
                        var delta = l.D.Location - l.D.Dxf.P11!.Value;
                        var to = textMid + delta;
                        moves.Add(new DimensionMove(l.D.Symbol, l.D.Location, to, $"{SideName(side)} {view.Name}, row {row + 1}"));
                        obstacles.Add(l.Horizontal
                            ? new Box(l.Min - 3, Math.Min(line, line + delta.Y) - 1.5, l.Max + 3, Math.Max(line, line + delta.Y) + 1.5)
                            : new Box(Math.Min(line, line + delta.X) - 1.5, l.Min - 3, Math.Max(line, line + delta.X) + 1.5, l.Max + 3));
                        placed = true;
                        break;
                    }
                    if (placed) break;
                }
                if (!placed) left.Add(new DimensionLeft(l.D.Symbol, $"no room beside view {view.Name}"));
            }

        }

        // Diameters and radii after all straight dimensions, so their texts do not take the room beside other views.
        // Only texts on the view or on a placed dimension move; the nearest free spot wins, and the leader must not
        // cross another view.
        Point2[] directions =
        [
            new(-Math.Sqrt(0.5), Math.Sqrt(0.5)), new(Math.Sqrt(0.5), Math.Sqrt(0.5)), new(-Math.Sqrt(0.5), -Math.Sqrt(0.5)),
            new(Math.Sqrt(0.5), -Math.Sqrt(0.5)), new(-1, 0), new(1, 0),
        ];
        foreach (var view in views.OrderByDescending(v => v.Box.Width * v.Box.Height))
        {
            foreach (var d in dims.Where(d => string.Equals(d.View, view.Name, StringComparison.OrdinalIgnoreCase) && d.Dxf.Kind is 3 or 4))
            {
                var circle = CircleCenter(d.Dxf);
                if (circle is null || d.Dxf.P11 is null) { left.Add(new DimensionLeft(d.Symbol, "no circle geometry in the DXF")); continue; }
                var delta = d.Location - d.Dxf.P11.Value;
                // The text as a box (about "Ø15" at 3.5 mm).
                static Box TextAt(Point2 p) => new(p.X - 5, p.Y - 2.5, p.X + 5, p.Y + 2.5);
                bool Blocked(Point2 p) => obstacles.Any(o => TextAt(p).Overlaps(o));
                if (!Blocked(d.Dxf.P11.Value)) continue;
                var c = circle.Value;
                Point2? spot = null;
                var best = double.MaxValue;
                foreach (var dir in directions)
                {
                    for (var t = 4.0; t <= 80 && t < best; t += 1)
                    {
                        var p = new Point2(c.X + dir.X * t, c.Y + dir.Y * t);
                        if (!usable.Contains(p)) break;
                        if (Blocked(p) || view.Box.Contains(p, 6)) continue;
                        if (views.Any(v => v.Box != view.Box && SegmentHitsBox(c, p, v.Box))) break;
                        spot = p;
                        best = t;
                        break;
                    }
                }
                if (spot is null) { left.Add(new DimensionLeft(d.Symbol, "no free spot for the text")); continue; }
                moves.Add(new DimensionMove(d.Symbol, d.Location, spot.Value + delta, $"leader out of {view.Name}"));
                obstacles.Add(TextAt(spot.Value));
            }
        }
        return new ArrangeResult(moves, left);
    }

    private enum Side { Above, Below, Left, Right }

    private static Side Opposite(Side s) => s switch { Side.Above => Side.Below, Side.Below => Side.Above, Side.Left => Side.Right, _ => Side.Left };

    private static string SideName(Side s) => s switch { Side.Above => "above", Side.Below => "below", Side.Left => "left of", _ => "right of" };

    /// <summary>Free distance from the view's edge on that side to the nearest obstacle facing it, or the usable area's edge.</summary>
    private static double Room(Box v, Side side, IEnumerable<Box> others, Box usable)
    {
        var room = side switch
        {
            Side.Above => usable.MaxY - v.MaxY,
            Side.Below => v.MinY - usable.MinY,
            Side.Right => usable.MaxX - v.MaxX,
            _ => v.MinX - usable.MinX,
        };
        foreach (var o in others)
        {
            var facing = side is Side.Above or Side.Below
                ? o.MinX < v.MaxX + 5 && o.MaxX > v.MinX - 5
                : o.MinY < v.MaxY + 5 && o.MaxY > v.MinY - 5;
            if (!facing) continue;
            var gap = side switch
            {
                Side.Above => o.MinY - v.MaxY,
                Side.Below => v.MinY - o.MaxY,
                Side.Right => o.MinX - v.MaxX,
                _ => v.MinX - o.MaxX,
            };
            if (gap >= 0 && gap < room) room = gap;
        }
        return room;
    }

    /// <summary>
    /// Second pass on the real geometry: for each text that touches another text, another dimension's
    /// line or a view, move one dimension of the pair. A diameter or radius text goes to the nearest free spot around its
    /// circle; a linear dimension steps outward from its view, one row at a time. Only symbols in
    /// <paramref name="movable"/> move. Returns the moves (from the shapes' locations).
    /// </summary>
    public static IReadOnlyList<DimensionMove> Resolve(IReadOnlyList<DimensionShape> shapes, IReadOnlyDictionary<string, DxfDimension> dxf,
        IReadOnlyList<ArrangeView> views, Box usable, IReadOnlySet<string> movable)
    {
        var current = shapes.ToDictionary(s => s.Symbol, StringComparer.OrdinalIgnoreCase);
        var moved = new Dictionary<string, DimensionMove>(StringComparer.OrdinalIgnoreCase);
        var gaveUp = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool IsCircle(string s) => dxf.TryGetValue(s, out var d) && d.Kind is 3 or 4;
        double Span(string s) => dxf.TryGetValue(s, out var d) && d.P13 is { } a && d.P14 is { } b ? a.DistanceTo(b) : 0;

        for (var round = 0; round < 3 * shapes.Count + 3; round++)
        {
            var collisions = DimensionGeometry.Find(current.Values.ToList(), views);
            string? pick = null;
            foreach (var c in collisions)
            {
                var candidates = new List<string> { c.Symbol };
                if (c.Kind != "text on view") candidates.Add(c.With);
                // A circle's text moves first; then the outer (longer) linear dimension.
                var order = candidates.Where(x => movable.Contains(x) && !gaveUp.Contains(x) && current.ContainsKey(x))
                    .OrderByDescending(IsCircle).ThenByDescending(Span).ToList();
                if (order.Count > 0) { pick = order[0]; break; }
            }
            if (pick is null) break;

            var shape = current[pick];
            var others = current.Values.Where(o => !string.Equals(o.Symbol, pick, StringComparison.OrdinalIgnoreCase)).ToList();
            DimensionShape? better = null;
            string placement = "";
            if (IsCircle(pick) && CircleCenter(dxf[pick]) is { } c0)
            {
                var placed = PlaceCircleText(shape, dxf[pick], c0, others, views, usable);
                if (placed is not null) { better = placed; placement = "leader moved to a free spot"; }
            }
            else if (dxf.TryGetValue(pick, out var d) && d.Kind == 0)
            {
                var angle = ((d.Angle % 180) + 180) % 180;
                var horizontal = Math.Abs(angle) < 1 || Math.Abs(angle - 180) < 1;
                var view = views.FirstOrDefault(v => string.Equals(v.Name, shape.View, StringComparison.OrdinalIgnoreCase));
                var vc = view?.Box.Center ?? shape.Text.Center;
                var dir = horizontal ? new Point2(0, shape.Text.Center.Y >= vc.Y ? 1 : -1) : new Point2(shape.Text.Center.X >= vc.X ? 1 : -1, 0);
                for (var k = 1; k <= 6 && better is null; k++)
                {
                    var trial = shape.Shift(new Point2(dir.X * RowStep * k, dir.Y * RowStep * k));
                    if (DimensionGeometry.IsFree(trial, others, views, usable)) { better = trial; placement = $"moved out {k} row{(k > 1 ? "s" : "")}"; }
                }
            }
            if (better is null) { gaveUp.Add(pick); continue; }
            var from = moved.TryGetValue(pick, out var earlier) ? earlier.From : shapes.First(s => string.Equals(s.Symbol, pick, StringComparison.OrdinalIgnoreCase)).Location;
            moved[pick] = new DimensionMove(pick, from, better.Location, placement);
            current[pick] = better;
        }
        return moved.Values.ToList();
    }

    /// <summary>
    /// Groups of shown dimensions with the same type and value (e.g. the same hole size on four holes, or one depth
    /// shown in every hole). A drafter shows one of each and writes the count ("4×"). Groups of two or more, largest first.
    /// </summary>
    public static IReadOnlyList<IReadOnlyList<string>> Duplicates(IEnumerable<(string Symbol, double Value, string? Type)> dims) =>
        dims.GroupBy(d => (Type: d.Type ?? "", Value: Math.Round(d.Value, 4)))
            .Where(g => g.Count() > 1)
            .OrderByDescending(g => g.Count())
            .Select(g => (IReadOnlyList<string>)g.Select(d => d.Symbol).ToList())
            .ToList();

    /// <summary>Distance of a dimension text's middle from its line (seen live on Creo 12.4).</summary>
    public const double TextOffset = 2.63;

    /// <summary>
    /// The best free spot for a diameter or radius text. Creo turns the leader so the text runs along it (kept readable),
    /// <see cref="TextOffset"/> beside the line, with Location at the middle of the text. Tries 24 directions and the
    /// nearest free distance on each; a crossing of another dimension's line and an upright text cost extra.
    /// </summary>
    internal static DimensionShape? PlaceCircleText(DimensionShape shape, DxfDimension d, Point2 c0, IReadOnlyList<DimensionShape> others,
        IReadOnlyList<ArrangeView> views, Box usable)
    {
        var w = shape.TextWidth > 0 ? shape.TextWidth : Math.Max(shape.Text.Width, shape.Text.Height);
        var h = shape.TextHeight > 0 ? shape.TextHeight : 3.5;
        var radius = d.Kind == 3 && d.P10 is { } a && d.P15 is { } b ? a.DistanceTo(b) / 2 : d.P15 is { } q ? q.DistanceTo(c0) : 0;
        var own = views.Where(v => v.Box.Contains(c0)).ToList();
        var otherViews = views.Where(v => !v.Box.Contains(c0)).ToList();
        DimensionShape? best = null;
        var bestScore = double.MaxValue;
        for (var k = 0; k < 24; k++)
        {
            var ang = k * Math.PI / 12;
            var v = new Point2(Math.Cos(ang), Math.Sin(ang));
            var u = v.X < -1e-6 || (Math.Abs(v.X) <= 1e-6 && v.Y < 0) ? new Point2(-v.X, -v.Y) : v;
            var n = new Point2(-u.Y, u.X);
            for (var t = radius + w / 2 + 2; t <= 100; t += 1)
            {
                var mid = new Point2(c0.X + v.X * t + n.X * TextOffset, c0.Y + v.Y * t + n.Y * TextOffset);
                Point2[] corners =
                [
                    new(mid.X + u.X * w / 2 + n.X * h / 2, mid.Y + u.Y * w / 2 + n.Y * h / 2), new(mid.X - u.X * w / 2 + n.X * h / 2, mid.Y - u.Y * w / 2 + n.Y * h / 2),
                    new(mid.X + u.X * w / 2 - n.X * h / 2, mid.Y + u.Y * w / 2 - n.Y * h / 2), new(mid.X - u.X * w / 2 - n.X * h / 2, mid.Y - u.Y * w / 2 - n.Y * h / 2),
                ];
                var box = new Box(corners.Min(p => p.X), corners.Min(p => p.Y), corners.Max(p => p.X), corners.Max(p => p.Y));
                if (!usable.Contains(new Point2(box.MinX, box.MinY)) || !usable.Contains(new Point2(box.MaxX, box.MaxY))) break;
                var end = new Point2(c0.X + v.X * (t + w / 2), c0.Y + v.Y * (t + w / 2));
                var trial = shape with { Text = box, Lines = [new Segment(c0, end)], Location = mid };
                if (own.Any(o => o.Box.Overlaps(DimensionGeometry.Inflate(box, 1)))) continue;
                if (!DimensionGeometry.IsFree(trial, others, otherViews, usable)) continue;
                if (otherViews.Any(o => SegmentHitsBox(c0, end, o.Box))) break;
                var crossings = others.Sum(o => o.Lines.Count(l => SegmentsCross(c0, end, l.A, l.B)));
                var score = t + 8 * crossings + (Math.Abs(u.X) < 0.3 ? 6 : 0);
                if (score < bestScore) { bestScore = score; best = trial; }
                break;
            }
        }
        return best;
    }

    private static bool SegmentsCross(Point2 p1, Point2 p2, Point2 q1, Point2 q2)
    {
        static double Cross(Point2 o, Point2 a, Point2 b) => (a.X - o.X) * (b.Y - o.Y) - (a.Y - o.Y) * (b.X - o.X);
        var d1 = Cross(q1, q2, p1); var d2 = Cross(q1, q2, p2); var d3 = Cross(p1, p2, q1); var d4 = Cross(p1, p2, q2);
        return d1 * d2 < 0 && d3 * d4 < 0;
    }

    /// <summary>True when the segment a-b passes through the box (Liang-Barsky clipping).</summary>
    internal static bool SegmentHitsBox(Point2 a, Point2 b, Box box)
    {
        double t0 = 0, t1 = 1, dx = b.X - a.X, dy = b.Y - a.Y;
        foreach (var (p, q) in new[] { (-dx, a.X - box.MinX), (dx, box.MaxX - a.X), (-dy, a.Y - box.MinY), (dy, box.MaxY - a.Y) })
        {
            if (Math.Abs(p) < 1e-12) { if (q < 0) return false; continue; }
            var r = q / p;
            if (p < 0) { if (r > t1) return false; if (r > t0) t0 = r; }
            else { if (r < t0) return false; if (r < t1) t1 = r; }
        }
        return t0 < t1;
    }

    private static Point2? CircleCenter(DxfDimension d) => d.Kind switch
    {
        3 when d.P10 is { } a && d.P15 is { } b => new Point2((a.X + b.X) / 2, (a.Y + b.Y) / 2),
        4 when d.P10 is { } c => c,
        _ => null,
    };
}
