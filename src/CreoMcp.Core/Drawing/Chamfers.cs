namespace CreoMcp.Core.Drawing;

/// <summary>An edge of a chamfer's flat face.</summary>
/// <param name="Key">The caller's key for the edge.</param>
public sealed record ChamferEdge(Vec3 A, Vec3 B, int Key);

/// <summary>A round edge of a chamfer's conical face (an arc of it has the same center and radius).</summary>
public sealed record ChamferRim(Vec3 Center, double Radius, int Key);

/// <summary>One face of a chamfer feature: flat (Edges) or round a hole or shaft (Rims).</summary>
/// <param name="Direction">Normal of a flat face, axis of a conical one.</param>
/// <param name="Corners">The ends of all its edges.</param>
public sealed record ChamferFace(int Feature, Vec3 Direction, IReadOnlyList<ChamferEdge> Edges, IReadOnlyList<ChamferRim> Rims, IReadOnlyList<Vec3> Corners)
{
    /// <summary>The length of a 45° chamfer; null for another angle, or a flat face that is oblique to the model axes.</summary>
    public double? Size
    {
        get
        {
            const double tolerance = 1e-3;
            var d = Direction.Unit;
            if (Rims.Count > 0)
            {
                var along = Rims.Select(r => r.Center.Dot(d)).ToList();
                double height = along.Max() - along.Min(), width = Rims.Max(r => r.Radius) - Rims.Min(r => r.Radius);
                return height > tolerance && Math.Abs(height - width) < tolerance ? height : null;
            }
            double[] n = [Math.Abs(d.X), Math.Abs(d.Y), Math.Abs(d.Z)];
            if (Edges.Count == 0 || n.Count(x => x < tolerance) != 1 || n.Where(x => x >= tolerance).Any(x => Math.Abs(x - Math.Sqrt(0.5)) > tolerance)) return null;
            var axis = n[0] >= tolerance ? new Vec3(1, 0, 0) : new Vec3(0, 1, 0);
            var at = Edges.SelectMany(e => new[] { e.A.Dot(axis), e.B.Dot(axis) }).ToList();
            return at.Max() - at.Min() is var size && size > tolerance ? size : null;
        }
    }

    public bool Touches(ChamferFace o) =>
        Corners.Any(a => o.Corners.Any(b => Near(a, b)))
        || Rims.Any(r => o.Rims.Any(q => Near(r.Center, q.Center) && Math.Abs(r.Radius - q.Radius) < 1e-3));

    private static bool Near(Vec3 a, Vec3 b) => (a - b).Length < 1e-3;
}

/// <summary>A view with what is already dimensioned there.</summary>
public sealed record ChamferView(ViewProjection View, IReadOnlyList<MeasuredPair> Existing);

/// <summary>A dimension to create for all 45° chamfers of one size.</summary>
/// <param name="KeyA">Edge of the first end; the same as KeyB when both ends belong to one edge.</param>
public sealed record ChamferDimension(string View, double Size, int Count, IReadOnlyList<int> Features, bool Horizontal, int KeyA, int KeyB, Point2 Text);

/// <summary>
/// Chamfers dimensioned like everything else: a linear dimension outside the view, with "x45°" behind
/// the value, one per size.
/// </summary>
public static class Chamfers
{
    /// <summary>From the end of the chamfer to its text: the span is too short to hold it.</summary>
    private const double TextOffset = 6;
    /// <summary>Room along the dimension line for "1x45°".</summary>
    private const double TextLength = 16;

    /// <summary>
    /// How often a chamfer is there: faces that touch are one chamfer (all round an edge loop with its rounded
    /// corners, or the two halves of a cone).
    /// </summary>
    public static int Count(IReadOnlyList<ChamferFace> faces)
    {
        var left = faces.ToList();
        var count = 0;
        while (left.Count > 0)
        {
            count++;
            var open = new Queue<ChamferFace>([left[0]]);
            left.RemoveAt(0);
            while (open.TryDequeue(out var f))
                foreach (var g in left.Where(f.Touches).ToList())
                {
                    left.Remove(g);
                    open.Enqueue(g);
                }
        }
        return count;
    }

    /// <param name="views">In the drawing's order: the first view that shows a chamfer as a sloped line gets it.</param>
    /// <returns>The dimensions, and the sizes that no view shows from the side.</returns>
    public static (IReadOnlyList<ChamferDimension> Add, IReadOnlyList<double> Nowhere) Plan(IReadOnlyList<ChamferFace> faces,
        IReadOnlyList<ChamferView> views, IReadOnlyList<Box> allViews, double sheetWidth, double sheetHeight)
    {
        var add = new List<ChamferDimension>();
        var nowhere = new List<double>();
        foreach (var group in faces.Where(f => f.Size is not null).GroupBy(f => Math.Round(f.Size!.Value, 3)).OrderBy(g => g.Key))
        {
            var place = views.Select(v => Best(group.ToList(), group.Key, v, add, allViews, sheetWidth, sheetHeight)).FirstOrDefault(x => x is not null);
            if (place is null) nowhere.Add(group.Key);
            else add.Add(place with { Count = Count(group.ToList()), Features = group.Select(f => f.Feature).Distinct().Order().ToList() });
        }
        return (add, nowhere);
    }

    private static ChamferDimension? Best(List<ChamferFace> faces, double size, ChamferView target, List<ChamferDimension> added,
        IReadOnlyList<Box> allViews, double sheetWidth, double sheetHeight)
    {
        var view = target.View;
        var box = view.Box;
        var others = allViews.Where(b => b != box).ToList();
        var length = size * view.Scale;
        ChamferDimension? best = null;
        var bestScore = (Score: double.MaxValue, Depth: 0.0);
        foreach (var span in faces.SelectMany(f => Spans(f, view)))
        {
            Point2 a = view.Project(span.A), b = view.Project(span.B);
            if (Math.Abs(Math.Abs(a.X - b.X) - length) > 0.05 || Math.Abs(Math.Abs(a.Y - b.Y) - length) > 0.05) continue;
            var depth = Math.Round(((span.A + span.B) * 0.5).Dot(view.TowardViewer), 3);
            foreach (var horizontal in new[] { false, true })
            {
                double Along(Point2 p) => horizontal ? p.X : p.Y;
                double Across(Point2 p) => horizontal ? p.Y : p.X;
                double min = Math.Min(Along(a), Along(b)), max = Math.Max(Along(a), Along(b)), across = (Across(a) + Across(b)) / 2;
                var high = across > Across(box.Center);
                var edge = horizontal ? (high ? box.MaxY : box.MinY) : (high ? box.MaxX : box.MinX);
                var up = (min + max) / 2 > Along(box.Center);
                var text = up ? max + TextOffset : min - TextOffset;
                double from = up ? min : min - TextLength, to = up ? max + TextLength : max;

                var rows = target.Existing.Where(e => e.Horizontal == horizontal && Across(e.Text) > across == high)
                    .Select(e => (At: Across(e.Text), Min: Math.Min(Math.Min(e.A, e.B), Along(e.Text)), Max: Math.Max(Math.Max(e.A, e.B), Along(e.Text))))
                    .Concat(added.Where(d => d.View == view.Name && d.Horizontal == horizontal && Across(d.Text) > across == high)
                        .Select(d => (At: Across(d.Text), Min: Along(d.Text) - TextLength, Max: Along(d.Text) + TextLength))).ToList();
                var distance = DimensionArranger.FirstRow;
                double Line() => high ? edge + distance : edge - distance;
                while (rows.Any(r => Math.Abs(r.At - Line()) < DimensionArranger.TextRoom && r.Min < to && r.Max > from)) distance += DimensionArranger.RowStep;

                var room = HolePositions.Room(box, horizontal, high, others, sheetWidth, sheetHeight);
                var score = Math.Round((room < distance + DimensionArranger.TextRoom ? 1000 : 0) + 10 * rows.Count + Math.Abs(across - edge), 2);
                if (score > bestScore.Score || (score == bestScore.Score && depth <= bestScore.Depth)) continue;
                bestScore = (score, depth);
                best = new ChamferDimension(view.Name, size, 0, [], horizontal, span.KeyA, span.KeyB, horizontal ? new Point2(text, Line()) : new Point2(Line(), text));
            }
        }
        return best;
    }

    /// <summary>The sloped lines that show the face from the side in this view.</summary>
    private static IEnumerable<(Vec3 A, Vec3 B, int KeyA, int KeyB)> Spans(ChamferFace f, ViewProjection view)
    {
        if (Math.Abs(f.Direction.Unit.Dot(view.TowardViewer)) > 1e-3) yield break;
        foreach (var e in f.Edges) yield return (e.A, e.B, e.Key, e.Key);
        if (f.Rims.Count < 2) yield break;
        var wide = f.Rims.MaxBy(r => r.Radius)!;
        var narrow = f.Rims.MinBy(r => r.Radius)!;
        var out_ = f.Direction.Unit.Cross(view.TowardViewer).Unit;
        foreach (var side in new[] { 1.0, -1.0 })
            yield return (wide.Center + out_ * (side * wide.Radius), narrow.Center + out_ * (side * narrow.Radius), wide.Key, narrow.Key);
    }
}
