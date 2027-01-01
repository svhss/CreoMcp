namespace CreoMcp.Core.Drawing;

/// <summary>A linear dimension that a view shows, with its two ends across the sheet (A, B) and its text.</summary>
/// <param name="Keep">Why it must stay as it is (e.g. it has its own tolerance); null when it may be replaced.</param>
public sealed record ShownLinear(string Symbol, double Value, bool Horizontal, double A, double B, Point2 Text, string? Keep = null);

/// <summary>Geometry a new dimension can be attached to: a straight edge or the center of a round one.</summary>
public sealed record AttachPoint(bool Horizontal, double At, int Key, string Name, bool Hole);

/// <summary>What one view needs so that everything is measured from the base point.</summary>
/// <param name="Replace">Shown dimensions from the opposite side, to hide once the new ones are there.</param>
/// <param name="Kept">Dimensions that still start at the opposite side, and why.</param>
public sealed record BasePlan(IReadOnlyList<PositionDimension> Add, IReadOnlyList<ShownLinear> Replace, IReadOnlyList<(ShownLinear Dimension, string Reason)> Kept);

/// <summary>
/// One base point for a part: all views measure from the same corner of the part, whichever way it was
/// modelled. The model's own dimensions stay where they fit; one from the opposite side makes way for one from the base.
/// </summary>
public static class BasePoint
{
    /// <summary>Two ends at the same place on the sheet, mm.</summary>
    public const double Tolerance = 0.1;

    /// <summary>
    /// The side of each view where the base point is. from_x and from_y are sides of the first view; the third direction
    /// starts at the left or bottom of the first view that shows it. A view from behind gets the opposite side, so that it
    /// is the same corner of the part.
    /// </summary>
    public static IReadOnlyDictionary<string, (string X, string Y)> Sides(IReadOnlyList<ViewProjection> views, string? fromX, string? fromY)
    {
        var first = HolePositions.ParseSides(fromX, fromY);
        var low = new bool?[3]; // per model axis: the base point is at its low end
        var result = new Dictionary<string, (string X, string Y)>();
        foreach (var (v, i) in views.Select((v, i) => (v, i)))
        {
            bool Low(double[] row, bool wanted)
            {
                var axis = Enumerable.Range(0, 3).MaxBy(k => Math.Abs(row[k]));
                var same = row[axis] > 0; // the model axis points right or up on the sheet
                low[axis] ??= wanted == same;
                return low[axis] == same;
            }
            var x = Low(v.RowX, i > 0 || first.X == "left");
            var y = Low(v.RowY, i > 0 || first.Y == "bottom");
            result[v.Name] = (x ? "left" : "right", y ? "bottom" : "top");
        }
        return result;
    }

    /// <param name="holes">Holes that need a position in this view.</param>
    /// <param name="bases">The part's edges at the base point; a direction without one is left alone.</param>
    /// <param name="attach">What a new dimension can end at, for the ends of the shown dimensions.</param>
    public static BasePlan Plan(Box view, IReadOnlyList<SheetHole> holes, IReadOnlyList<ReferenceEdge> bases, IReadOnlyList<ShownLinear> shown,
        IReadOnlyList<AttachPoint> attach, IReadOnlyList<Box> otherViews, double sheetWidth, double sheetHeight)
    {
        var add = new List<PositionDimension>();
        var replace = new List<ShownLinear>();
        var kept = new List<(ShownLinear, string)>();
        foreach (var edge in bases)
        {
            double low = edge.Horizontal ? view.MinX : view.MinY, high = edge.Horizontal ? view.MaxX : view.MaxY;
            var far = Math.Abs(edge.At - low) < Math.Abs(edge.At - high) ? high : low;
            var centers = holes.Select(h => edge.Horizontal ? h.Center.X : h.Center.Y).ToList();
            var ends = attach.Where(a => a.Horizontal == edge.Horizontal).ToList();
            // One number per place, so that the small differences of the DXF do not matter.
            double Snap(double v) => centers.Concat(ends.Select(a => a.At)).Prepend(far).Prepend(edge.At).Where(k => Same(k, v)).Cast<double?>().FirstOrDefault() ?? v;

            var pairs = new List<MeasuredPair>();
            var places = new List<double>();
            foreach (var d in shown.Where(d => d.Horizontal == edge.Horizontal))
            {
                double a = Snap(d.A), b = Snap(d.B);
                if (b == far) (a, b) = (b, a);
                if (a != far || b == edge.At)
                {
                    // The whole length, a dimension from the base point, or a size or spacing inside the part.
                    pairs.Add(new(edge.Horizontal, a, b, d.Text));
                    if (a != far) places.AddRange([a, b]);
                    continue;
                }
                var reason = d.Keep
                    ?? (ends.Any(e => e.At == b) || centers.Contains(b) ? null : "there is no edge or hole to measure to, so it may be a depth");
                // In the middle both sides give the same value.
                var middle = Same(b - low, high - b);
                if (reason is null && !middle)
                {
                    replace.Add(d);
                    places.Add(b);
                    continue;
                }
                if (!middle) kept.Add((d, reason!));
                pairs.Add(new(edge.Horizontal, edge.At, b, d.Text));
            }

            var targets = holes.ToList();
            foreach (var at in places.Distinct().Where(p => p != edge.At && p != far && !centers.Contains(p)))
            {
                if (ends.FirstOrDefault(e => e.At == at) is not { } end) continue;
                targets.Add(new SheetHole(end.Name, edge.Horizontal ? new Point2(at, view.MinY) : new Point2(view.MinX, at), end.Key, !end.Hole, true));
            }
            add.AddRange(HolePositions.Plan(view, targets, [edge], pairs, otherViews, sheetWidth, sheetHeight));
        }
        return new BasePlan(add, replace, kept);
    }

    private static bool Same(double a, double b) => Math.Abs(a - b) < Tolerance;
}
