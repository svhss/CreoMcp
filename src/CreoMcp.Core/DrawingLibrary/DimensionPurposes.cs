using System.Globalization;
using System.Text.RegularExpressions;
using CreoMcp.Core.Drawing;

namespace CreoMcp.Core.DrawingLibrary;

/// <summary>
/// Derives what a dimension is for. Only sure rules: the geometry on the sheet (extension lines against the projected
/// holes and the bounding box), the value, and the feature that owns it. Everything else is "other".
/// </summary>
public static partial class DimensionPurposes
{
    /// <summary>Points on the sheet are the same within this distance, mm.</summary>
    private const double OnSheet = 0.3;

    [GeneratedRegex(@"^\s*x\s*\d+([.,]\d+)?\s*(°|deg)", RegexOptions.IgnoreCase)]
    private static partial Regex ChamferSuffix();

    /// <summary>The text behind a chamfer's value: "x45°".</summary>
    public static bool IsChamferSuffix(string? suffix) => suffix is not null && ChamferSuffix().IsMatch(suffix);

    [GeneratedRegex(@"^M(\d+(?:\.\d+)?)")]
    private static partial Regex ThreadSize();

    [GeneratedRegex(@"^(o?ad|odd)", RegexOptions.IgnoreCase)]
    private static partial Regex InDrawing();

    public static DerivedDimension Derive(RawDimension d, RawView? view, RawPart part)
    {
        var (side, distance) = Place(d, view);
        return new DerivedDimension(d.Symbol, d.View, Purpose(d, view, part),
            InDrawing().IsMatch(d.Symbol) ? "drawing" : "model", side, distance);
    }

    public static string Purpose(RawDimension d, RawView? view, RawPart part)
    {
        var owner = d.FeatureType?.ToUpperInvariant() ?? "";
        if (d.Type == "angular") return DimensionPurpose.Angle;
        if (d.Type == "radial") return DimensionPurpose.Radius;
        if (owner.Contains("CHAMFER") || IsChamferSuffix(d.Suffix)) return DimensionPurpose.Chamfer;
        return d.Type == "diameter" || d.DiameterSign || d.Prefix == "M" ? Diameter(d, owner, part) : Linear(d, owner, view?.ToProjection(), part);
    }

    private static string Diameter(RawDimension d, string owner, RawPart part)
    {
        if (owner == "HOLE") return DimensionPurpose.HoleDiameter;
        // The holes and sizes known are those of another part.
        if (d.Model is not null) return DimensionPurpose.Other;
        // "M6" is the size of the thread, not of the drill.
        var hole = part.Holes.Any(h => d.Prefix == "M" ? h.Thread is { } t && ThreadSize().Match(t) is { Success: true } m &&
                Near(double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture), d.Value)
            : Near(h.Diameter, d.Value) || h.Steps.Any(x => Near(x, d.Value)));
        var outer = part.OuterCylinders.Any(c => Near(c.Diameter, d.Value));
        // A shaft and its bore with the same diameter: the value does not say which one is meant.
        if (hole && outer) return DimensionPurpose.Other;
        if (hole) return DimensionPurpose.HoleDiameter;
        if (!outer) return DimensionPurpose.Other;
        return PartShape.TurnedAxis(part) is { } axis && Near(PartShape.Size(part)![(axis + 1) % 3], d.Value)
            ? DimensionPurpose.OverallSize : DimensionPurpose.OuterDiameter;
    }

    private static string Linear(RawDimension d, string owner, ViewProjection? view, RawPart part)
    {
        if (d.Ordinate && d.Value == 0) return DimensionPurpose.OrdinateZero;
        if (d.Model is not null) return DimensionPurpose.Other;
        var size = PartShape.Size(part);
        if (view is null || d.Angle is not { } angle || d.From is not { } from || d.To is not { } to)
        {
            // No geometry: only the value and the owner.
            if (owner == "HOLE") return part.Holes.Any(h => h.Blind == true && Near(h.Length, d.Value)) ? DimensionPurpose.HoleDepth : DimensionPurpose.Other;
            return size?.Any(x => Near(x, d.Value)) == true ? DimensionPurpose.OverallSize : DimensionPurpose.Other;
        }

        double cos = Math.Cos(angle * Math.PI / 180), sin = Math.Sin(angle * Math.PI / 180);
        double Along(Point2 p) => p.X * cos + p.Y * sin;
        double a = Along(new(from[0], from[1])), b = Along(new(to[0], to[1]));
        bool Ends(double p, double q) => (On(a, p) && On(b, q)) || (On(a, q) && On(b, p));

        if (size is not null && part.BoxMin is { } lo && part.BoxMax is { } hi)
        {
            var corners = Enumerable.Range(0, 8).Select(i => Along(view.Project(new Vec3(
                (i & 1) == 0 ? lo[0] : hi[0], (i & 2) == 0 ? lo[1] : hi[1], (i & 4) == 0 ? lo[2] : hi[2])))).ToList();
            // In an oblique view the corners of the box are not points of the part.
            if (view.AlongModelAxis && Ends(corners.Min(), corners.Max())) return DimensionPurpose.OverallSize;
        }

        var n = view.TowardViewer;
        foreach (var h in part.Holes)
        {
            var axis = RawHole.P(h.Opening);
            if (axis.Length < 1e-12) continue;
            double s = Along(view.Project(RawHole.P(h.Start))), e = Along(view.Project(RawHole.P(h.End)));
            // Seen as a circle: an extension line starts at its centre. The zero of ordinate dimensions is not what they give.
            if (Math.Abs(axis.Unit.Dot(n)) > 0.999 && ((On(a, s) && !d.Ordinate) || On(b, s))) return DimensionPurpose.HolePosition;
            // Seen from the side: from one end of the hole to the other. A through hole's length is the part's thickness.
            if (Math.Abs(axis.Unit.Dot(n)) < 0.001 && h.Blind == true && Near(h.Length, d.Value) && Ends(s, e)) return DimensionPurpose.HoleDepth;
        }
        return DimensionPurpose.Other;
    }

    /// <summary>The side of the view the text is on, and how far from the outline.</summary>
    private static (string? Side, double? Distance) Place(RawDimension d, RawView? view)
    {
        if (view is null || d.Position is not { Length: >= 2 } p) return (null, null);
        double left = view.Box[0] - p[0], below = view.Box[1] - p[1], right = p[0] - view.Box[2], above = p[1] - view.Box[3];
        var most = Math.Max(Math.Max(left, right), Math.Max(below, above));
        if (most <= 0) return ("inside", 0);
        var side = most == above ? "above" : most == below ? "below" : most == left ? "left" : "right";
        return (side, Math.Round(most, 1));
    }

    private static bool On(double a, double b) => Math.Abs(a - b) <= OnSheet;
    private static bool Near(double a, double b) => Math.Abs(a - b) <= 0.005 + 1e-5 * Math.Abs(b);
}
