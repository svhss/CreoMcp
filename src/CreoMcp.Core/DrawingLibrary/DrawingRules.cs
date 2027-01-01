using System.Globalization;
using System.Text.RegularExpressions;
using CreoMcp.Core.Drawing;

namespace CreoMcp.Core.DrawingLibrary;

/// <summary>All rules together: raw facts in, conclusions out. Pure, so it can run again on stored drawings.</summary>
public static partial class DrawingRules
{
    /// <summary>Raise this when a rule changes: "creomcp-index derive" then calculates the stored drawings again.</summary>
    public const int Version = 4;

    // Callouts seen in the raw note text on Creo 12.4.
    [GeneratedRegex(@"^\s*&Note_\d+:FID_(\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex HoleNote();

    [GeneratedRegex(@"^\s*&G\d+\b", RegexOptions.IgnoreCase)]
    private static partial Regex Gtol();

    [GeneratedRegex(@"^\s*&DG\d+\b", RegexOptions.IgnoreCase)]
    private static partial Regex Datum();

    [GeneratedRegex(@"^\s*&(xsec_name|view_name|view_scale|det_scale)", RegexOptions.IgnoreCase)]
    private static partial Regex ViewLabel();

    [GeneratedRegex(@"^[A-Z]{1,2}\d+$")]
    private static partial Regex ChartLabel();

    /// <summary>"C-C" typed by hand, as under a view in the direction of an arrow.</summary>
    [GeneratedRegex(@"^\s*([A-Z])\s*-\s*\1\s*$")]
    private static partial Regex TypedSectionLabel();

    public static DerivedDrawing Derive(RawDrawing drawing)
    {
        var cut = drawing.Views.Select(v => CutToPart(v, drawing.Part)).ToList();
        var views = new Dictionary<string, RawView>(StringComparer.OrdinalIgnoreCase);
        foreach (var v in cut) views.TryAdd(v.Name, v);
        var labels = drawing.Notes.Where(n => n.InTable && n.Text is not null).Select(n => n.Text!.Trim()).Where(t => ChartLabel().IsMatch(t)).ToHashSet();
        return new DerivedDrawing
        {
            RulesVersion = Version,
            Part = PartShape.Fingerprint(drawing.Part),
            Views = ViewRoles.Derive(cut, drawing.Part),
            Dimensions = drawing.Dimensions.Select(d => DimensionPurposes.Derive(d, d.View is null ? null : views.GetValueOrDefault(d.View), drawing.Part)).ToList(),
            Notes = drawing.Notes.Select(n => Note(n) with { View = n.View ?? ViewBeside(n, cut) })
                .Zip(drawing.Notes, (d, n) => d.Kind == NoteKind.General && n.Text is { } t && labels.Contains(t.Trim()) ? d with { Kind = NoteKind.HoleChartLabel } : d).ToList(),
        };
    }

    /// <summary>
    /// The view with its box cut to the projected bounding box of the part. Creo's outline of a view can be much too large
    /// (672 mm for a view of 12 mm, seen on a real drawing); then the wrong view looks like the largest one.
    /// </summary>
    public static RawView CutToPart(RawView v, RawPart part)
    {
        if (part.BoxMin is not { } lo || part.BoxMax is not { } hi) return v;
        var p = v.ToProjection();
        var corners = Enumerable.Range(0, 8).Select(i => p.Project(new Vec3((i & 1) == 0 ? lo[0] : hi[0], (i & 2) == 0 ? lo[1] : hi[1], (i & 4) == 0 ? lo[2] : hi[2]))).ToList();
        // Detail and partial views show less than the part: the smaller of both counts.
        double[] box =
        [
            Math.Max(v.Box[0], corners.Min(c => c.X)), Math.Max(v.Box[1], corners.Min(c => c.Y)),
            Math.Min(v.Box[2], corners.Max(c => c.X)), Math.Min(v.Box[3], corners.Max(c => c.Y)),
        ];
        return box[0] < box[2] && box[1] < box[3] ? v with { Box = box } : v;
    }

    /// <summary>
    /// The view next to a note with a leader. Creo tells the target of a leader only for some attachment types.
    /// Null when no view is near, or when a second view is nearly as near.
    /// </summary>
    private static string? ViewBeside(RawNote n, IReadOnlyList<RawView> views)
    {
        const double near = 40; // sheet mm
        if (!n.HasLeader || n.Position is not { Length: >= 2 } p) return null;
        var byDistance = views.Where(v => v.Sheet == n.Sheet)
            .Select(v => (v.Name, Distance: Math.Sqrt(Square(v.Box[0] - p[0], p[0] - v.Box[2]) + Square(v.Box[1] - p[1], p[1] - v.Box[3]))))
            .OrderBy(v => v.Distance).ToList();
        if (byDistance.Count == 0 || byDistance[0].Distance > near) return null;
        return byDistance.Count == 1 || byDistance[1].Distance > 2 * byDistance[0].Distance ? byDistance[0].Name : null;

        static double Square(double low, double high) => Math.Pow(Math.Max(0, Math.Max(low, high)), 2);
    }

    public static DerivedNote Note(RawNote n)
    {
        var hole = HoleNote().Match(n.RawText);
        var kind = n.InTable ? NoteKind.TableCell
            : hole.Success ? NoteKind.HoleNote
            : Gtol().IsMatch(n.RawText) ? NoteKind.GeometricTolerance
            : Datum().IsMatch(n.RawText) ? NoteKind.DatumTag
            : ViewLabel().IsMatch(n.RawText) || TypedSectionLabel().IsMatch(n.RawText) ? NoteKind.ViewLabel
            : NoteKind.General;
        int? feature = kind == NoteKind.HoleNote && int.TryParse(hole.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? id : null;
        return new DerivedNote(n.Id, n.Sheet, n.View, kind, feature);
    }
}
