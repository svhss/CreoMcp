using CreoMcp.Core.Drawing;

namespace CreoMcp.Core.DrawingLibrary;

/// <summary>
/// Derives what each view is for. The API does not tell a view's parent, so a projected view is found by its transform:
/// lined up with another view on the sheet, in the same scale, and turned by 90 degrees around the shared direction.
/// </summary>
public static class ViewRoles
{
    /// <summary>Views count as lined up when they show the model's origin within this distance, sheet mm.</summary>
    private const double Aligned = 0.5;

    public static IReadOnlyList<DerivedView> Derive(IReadOnlyList<RawView> views, RawPart part)
    {
        var result = new Dictionary<RawView, DerivedView>(ReferenceEqualityComparer.Instance);
        foreach (var sheet in views.GroupBy(v => v.Sheet))
        {
            var all = sheet.ToList();
            var plain = all.Where(v => !v.OwnScale && v.ToProjection().AlongModelAxis).ToList();
            var main = Main(plain);
            var known = new List<RawView>();
            if (main is not null) { result[main] = Make(main, ViewRole.Main, null, part); known.Add(main); }
            // Views next to the main view first, then the ones next to those (e.g. a rear view).
            for (var i = 0; i < known.Count; i++)
            {
                foreach (var v in plain.Where(v => !result.ContainsKey(v)))
                {
                    if (SideOf(v, known[i]) is not { } role) continue;
                    result[v] = Make(v, role, known[i].Name, part);
                    known.Add(v);
                }
            }
            foreach (var v in all.Where(v => !result.ContainsKey(v))) result[v] = Make(v, OtherRole(v), null, part);
        }
        return views.Select(v => result[v]).ToList();
    }

    /// <summary>The view most others are lined up with; then the largest one; then the first one.</summary>
    private static RawView? Main(List<RawView> plain) => plain
        .Select((v, i) => (View: v, Index: i, Children: plain.Count(o => !ReferenceEquals(o, v) && SideOf(o, v) is not null)))
        .OrderByDescending(x => x.Children).ThenByDescending(x => Math.Round(Area(x.View))).ThenBy(x => x.Index)
        .Select(x => x.View).FirstOrDefault();

    /// <summary>The role of <paramref name="view"/> when it is projected from <paramref name="parent"/>, else null.</summary>
    private static string? SideOf(RawView view, RawView parent)
    {
        ViewProjection a = view.ToProjection(), b = parent.ToProjection();
        if (Math.Abs(a.Scale - b.Scale) > 0.001 * b.Scale) return null;
        if (Math.Abs(a.TowardViewer.Dot(b.TowardViewer)) > 0.001) return null;
        Point2 ca = a.Box.Center, cb = b.Box.Center;
        // Above and below share the horizontal direction and place, left and right the vertical one.
        if (Same(view.RowX, parent.RowX)) return ca.Y > cb.Y ? ViewRole.ProjectedAbove : ViewRole.ProjectedBelow;
        if (Same(view.RowY, parent.RowY)) return ca.X > cb.X ? ViewRole.ProjectedRight : ViewRole.ProjectedLeft;
        return null;

        bool Same(double[] r, double[] s) => Enumerable.Range(0, 3).All(i => Math.Abs(r[i] - s[i]) <= 0.001 * b.Scale) && Math.Abs(r[3] - s[3]) <= Aligned;
    }

    private static string OtherRole(RawView v)
    {
        var p = v.ToProjection();
        var n = p.TowardViewer;
        if (new[] { n.X, n.Y, n.Z }.All(x => Math.Abs(x) > 0.05)) return ViewRole.Isometric;
        return v.OwnScale ? ViewRole.Detail : ViewRole.Other;
    }

    private static DerivedView Make(RawView v, string role, string? parent, RawPart part) =>
        new(v.Name, v.Sheet, role, parent, LooksAt(v, part));

    /// <summary>Which face of the part's bounding box the view looks at.</summary>
    public static string? LooksAt(RawView view, RawPart part)
    {
        var n = view.ToProjection().TowardViewer;
        if (PartShape.MainAxis([n.X, n.Y, n.Z]) is not { } axis || PartShape.Size(part) is not { } size) return null;
        if (PartShape.TurnedAxis(part) is { } turned) return turned == axis ? "along_axis" : "across_axis";
        // The shorter the part is along the line of sight, the larger the face.
        var sorted = size.Order().ToArray();
        var tolerance = 0.001 * sorted[2];
        return size[axis] <= sorted[0] + tolerance ? "largest_face" : size[axis] >= sorted[2] - tolerance ? "smallest_face" : "middle_face";
    }

    private static double Area(RawView v) => (v.Box[2] - v.Box[0]) * (v.Box[3] - v.Box[1]);
}
