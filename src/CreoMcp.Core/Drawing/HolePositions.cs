using CreoMcp.Core.Errors;

namespace CreoMcp.Core.Drawing;

/// <summary>A hole seen as a circle in a view (sheet coordinates).</summary>
/// <param name="Group">Holes of the same kind, e.g. the text of their note: spacings are given inside a group.</param>
/// <param name="Key">The caller's key for the hole's rim.</param>
/// <param name="Edge">A straight edge instead of a hole (BasePoint).</param>
/// <param name="Alone">Measured from the reference edge, not in a row with others of its kind.</param>
public sealed record SheetHole(string Group, Point2 Center, int Key, bool Edge = false, bool Alone = false);

/// <summary>A straight outer edge of the part in a view, from which hole positions are measured.</summary>
/// <param name="Horizontal">True for a left or right edge (it starts horizontal dimensions).</param>
public sealed record ReferenceEdge(bool Horizontal, double At, int Key, string Name);

/// <summary>A linear dimension that a view already shows: what it measures and where its text is.</summary>
public sealed record MeasuredPair(bool Horizontal, double A, double B, Point2 Text);

/// <summary>A dimension to create. From is the reference edge or a hole, To is a hole (or an edge, for BasePoint).</summary>
public sealed record PositionDimension(bool Horizontal, bool FromHole, int FromKey, string From, int ToKey, string To, double A, double B, Point2 Text, bool ToHole = true);

/// <summary>
/// The fewest dimensions that give the position of every hole in a view: per direction and kind of hole,
/// one from the reference edge to the first hole, then the spacings. A position that the view already gives is not repeated.
/// </summary>
public static class HolePositions
{
    /// <summary>Same place on the sheet, mm.</summary>
    public const double Tolerance = 0.05;

    public static (string X, string Y) ParseSides(string? fromX, string? fromY)
    {
        static string Pick(string name, string? value, string first, string second)
        {
            var v = string.IsNullOrWhiteSpace(value) ? first : value.Trim().ToLowerInvariant();
            return v == first || v == second ? v : throw new CreoException(ErrorCode.InvalidArgument, $"{name} '{value}' is not known.", $"Use {first} or {second}.");
        }
        return (Pick("from_x", fromX, "left", "right"), Pick("from_y", fromY, "bottom", "top"));
    }

    public static IReadOnlyList<PositionDimension> Plan(Box view, IReadOnlyList<SheetHole> holes, IReadOnlyList<ReferenceEdge> edges,
        IReadOnlyList<MeasuredPair> existing, IReadOnlyList<Box> otherViews, double sheetWidth, double sheetHeight)
    {
        var result = new List<PositionDimension>();
        foreach (var horizontal in new[] { true, false })
        {
            var edge = edges.FirstOrDefault(e => e.Horizontal == horizontal);
            if (edge is null) continue;
            double Along(Point2 p) => horizontal ? p.X : p.Y;
            double Across(Point2 p) => horizontal ? p.Y : p.X;

            var links = new Links();
            foreach (var e in existing.Where(e => e.Horizontal == horizontal)) links.Join(e.A, e.B);

            // The side with more room takes the new dimensions.
            var high = Room(view, horizontal, true, otherViews, sheetWidth, sheetHeight) > Room(view, horizontal, false, otherViews, sheetWidth, sheetHeight);
            var rows = new List<List<PositionDimension>>();
            foreach (var group in holes.GroupBy(h => h.Alone ? (h.Group, h.Key) : (h.Group, -1)).OrderBy(g => g.Min(h => Math.Abs(Along(h.Center) - edge.At))))
            {
                var row = new List<PositionDimension>();
                SheetHole? last = null;
                foreach (var h in Distinct(group.OrderBy(h => Math.Abs(Along(h.Center) - edge.At)), Along, Across, high))
                {
                    var at = Along(h.Center);
                    if (!links.Joined(edge.At, at))
                    {
                        // From the edge, or from the hole before it when that one has its position.
                        var from = last is null ? edge.At : Along(last.Center);
                        row.Add(new PositionDimension(horizontal, last is not null, last?.Key ?? edge.Key, last is null ? edge.Name : last.Group, h.Key, h.Group, from, at, default, !h.Edge));
                        links.Join(from, at);
                    }
                    last = h;
                }
                if (row.Count > 0) rows.Add(row);
            }

            // Short rows next to the view, so that no extension line crosses a dimension line.
            var taken = existing.Where(e => e.Horizontal == horizontal).ToList();
            var lines = new List<double>();
            foreach (var row in rows.OrderBy(r => r.Max(d => Math.Max(d.A, d.B)) - r.Min(d => Math.Min(d.A, d.B))))
            {
                double min = row.Min(d => Math.Min(d.A, d.B)), max = row.Max(d => Math.Max(d.A, d.B));
                var distance = DimensionArranger.FirstRow;
                double Line(double k) => high ? (horizontal ? view.MaxY : view.MaxX) + k : (horizontal ? view.MinY : view.MinX) - k;
                while (lines.Contains(distance) || taken.Any(t => Math.Abs(Across(t.Text) - Line(distance)) < DimensionArranger.TextRoom
                    && Math.Min(t.A, t.B) < max && Math.Max(t.A, t.B) > min)) distance += DimensionArranger.RowStep;
                lines.Add(distance);
                result.AddRange(row.Select(d => d with { Text = horizontal ? new Point2((d.A + d.B) / 2, Line(distance)) : new Point2(Line(distance), (d.A + d.B) / 2) }));
            }
        }
        return result;
    }

    /// <summary>One hole per position: of holes in line with each other, the one nearest to the dimension row.</summary>
    private static IEnumerable<SheetHole> Distinct(IEnumerable<SheetHole> sorted, Func<Point2, double> along, Func<Point2, double> across, bool high)
    {
        SheetHole? cur = null;
        foreach (var h in sorted)
        {
            if (cur is not null && Math.Abs(along(h.Center) - along(cur.Center)) < Tolerance)
            {
                if (high == across(h.Center) > across(cur.Center)) cur = h;
                continue;
            }
            if (cur is not null) yield return cur;
            cur = h;
        }
        if (cur is not null) yield return cur;
    }

    internal static double Room(Box view, bool horizontal, bool high, IReadOnlyList<Box> others, double width, double height)
    {
        var room = horizontal ? (high ? height - view.MaxY : view.MinY) : (high ? width - view.MaxX : view.MinX);
        foreach (var o in others)
        {
            var beside = horizontal ? o.MinX < view.MaxX && o.MaxX > view.MinX : o.MinY < view.MaxY && o.MaxY > view.MinY;
            if (!beside) continue;
            var gap = horizontal ? (high ? o.MinY - view.MaxY : view.MinY - o.MaxY) : (high ? o.MinX - view.MaxX : view.MinX - o.MaxX);
            if (gap >= 0) room = Math.Min(room, gap);
        }
        return room;
    }

    /// <summary>Which coordinates are tied together by dimensions.</summary>
    private sealed class Links
    {
        private readonly List<HashSet<double>> _sets = [];

        private HashSet<double> Find(double v)
        {
            var s = _sets.FirstOrDefault(x => x.Any(y => Math.Abs(y - v) < Tolerance));
            if (s is null) _sets.Add(s = []);
            s.Add(v);
            return s;
        }

        public void Join(double a, double b)
        {
            HashSet<double> x = Find(a), y = Find(b);
            if (ReferenceEquals(x, y)) return;
            x.UnionWith(y);
            _sets.Remove(y);
        }

        public bool Joined(double a, double b) => ReferenceEquals(Find(a), Find(b));
    }
}
