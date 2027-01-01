using CreoMcp.Core.Drawing;

namespace CreoMcp.Core.DrawingLibrary;

/// <summary>Makes the fingerprint of a part from its raw facts.</summary>
public static class PartShape
{
    /// <summary>A plate is at most this thick, compared with its middle size.</summary>
    public const double PlateThickness = 0.3;
    /// <summary>A part that is not thin and fills less of its bounding box is an angle or a frame, not a block.</summary>
    public const double SolidFill = 0.5;
    /// <summary>A turned part's outer diameter reaches the bounding box in both directions, to this accuracy.</summary>
    public const double TurnedTolerance = 0.05;

    private static readonly HashSet<string> SheetMetalTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "WALL", "BEND", "UNBEND", "BEND_BACK", "SHEETMETAL_CUT", "FLAT_PAT", "SHEETMETAL_CONVERSION", "EDGE_BEND",
        "SHEETMETAL_SHEAR", "SMT_CRN_REL", "JOIN_WALLS", "PULL_WALL", "SMT_SKETCH_FORM", "SMT_EXTRACT", "SMT_RECOGNITION",
    };

    /// <summary>Features that do not change the solid: they say nothing about the shape.</summary>
    private static readonly HashSet<string> NoShape = new(StringComparer.OrdinalIgnoreCase)
    {
        "FIRST", "DATUM_PLANE", "DATUM_AXIS", "DATUM_POINT", "DATUM_SURFACE", "DATUM_QUILT", "COORD_SYS", "CURVE", "COSMETIC", "GRAPH",
        "SET", "MEASURE", "ANALYSIS", "ANNOTATION", "GROUP_HEAD", "PATTERN_HEAD", "REFERENCE", "ZONE", "CROSS_SECTION", "GEOM_COPY", "ENCLOSURE VOLUME",
    };

    public static PartFingerprint Fingerprint(RawPart part)
    {
        double? longest = null, middle = null, shortest = null, fill = null;
        if (Size(part) is { } size)
        {
            var s = size.OrderDescending().ToArray();
            (longest, middle, shortest) = (R(s[0]), R(s[1]), R(s[2]));
            if (part.Volume is > 0 && s[0] * s[1] * s[2] > 0) fill = Math.Round(part.Volume.Value / (s[0] * s[1] * s[2]), 4);
        }
        return new PartFingerprint
        {
            Shape = Classify(part),
            Longest = longest, Middle = middle, Shortest = shortest, FillRatio = fill,
            Features = new SortedDictionary<string, int>(part.FeatureTypes.Where(f => f.Value > 0 && !NoShape.Contains(f.Key))
                .ToDictionary(f => f.Key, f => f.Value), StringComparer.Ordinal),
            HoleCount = part.Holes.Count,
            HoleSizes = part.Holes.GroupBy(h => (D: Math.Round(h.Diameter, 2), h.Thread))
                .Select(g => new HoleSize(g.Key.D, g.Count(), g.Key.Thread))
                .OrderByDescending(h => h.Count).ThenBy(h => h.Diameter).ThenBy(h => h.Thread, StringComparer.Ordinal).ToList(),
            ThreadedHoles = part.Holes.Count(h => h.Thread is not null),
            BlindHoles = part.Holes.Count(h => h.Blind == true),
            HoleDirections = Directions(part.Holes),
            Material = part.Material,
            Form = Form(part),
        };
    }

    private static PartForm? Form(RawPart part)
    {
        if (part.Form is not { } form) return null;
        return new PartForm([.. Enumerable.Range(0, 3).Select(axis =>
        {
            var across = Math.Max(form.Size[(axis + 1) % 3], form.Size[(axis + 2) % 3]);
            // A quarter of the circle at least, like for turned parts: small edge rounds have that too, but a small diameter.
            var round = part.OuterCylinders.Where(c => c.SweepDeg >= 85 && MainAxis(c.Axis) == axis).Select(c => c.Diameter).DefaultIfEmpty(0).Max();
            var holes = part.Holes.Count == 0 ? 0 : (double)part.Holes.Count(h => MainAxis(h.Opening) == axis) / part.Holes.Count;
            return new FormAxis(R(form.Size[axis]), Math.Round(Math.Min(1, round / across), 3), Math.Round(holes, 3));
        })], form.Cells);
    }

    public static string Classify(RawPart part)
    {
        if (part.FeatureTypes.Any(f => f.Value > 0 && SheetMetalTypes.Contains(f.Key))) return ShapeClass.SheetMetal;
        if (Size(part) is not { } size || size.Any(x => x <= 0)) return ShapeClass.Other;
        if (TurnedAxis(part) is not null) return ShapeClass.Turned;
        if (part.Volume is not > 0) return ShapeClass.Other;
        var s = size.OrderDescending().ToArray();
        // Thin before fill ratio: a flat hook cut from a plate fills little of its box, but it is drawn like a plate.
        if (s[2] <= PlateThickness * s[1]) return ShapeClass.Plate;
        return part.Volume.Value / (s[0] * s[1] * s[2]) < SolidFill ? ShapeClass.Bracket : ShapeClass.Block;
    }

    /// <summary>
    /// The model axis (0 = x, 1 = y, 2 = z) a turned part turns around, or null: an outer cylinder along that axis whose
    /// diameter is the size of the bounding box in both other directions.
    /// </summary>
    public static int? TurnedAxis(RawPart part)
    {
        if (Size(part) is not { } size) return null;
        for (var axis = 0; axis < 3; axis++)
        {
            double a = size[(axis + 1) % 3], b = size[(axis + 2) % 3];
            // Flats split the outer cylinder into faces: a quarter of the circle is enough.
            if (part.OuterCylinders.Any(c => c.SweepDeg >= 90 && MainAxis(c.Axis) == axis &&
                    Math.Abs(c.Diameter - a) <= TurnedTolerance * a && Math.Abs(c.Diameter - b) <= TurnedTolerance * b)) return axis;
        }
        return null;
    }

    /// <summary>Bounding box size in x, y, z, or null.</summary>
    public static double[]? Size(RawPart part) =>
        part.BoxMin is { Length: 3 } lo && part.BoxMax is { Length: 3 } hi ? [hi[0] - lo[0], hi[1] - lo[1], hi[2] - lo[2]] : null;

    /// <summary>The model axis a direction is parallel to, or null.</summary>
    internal static int? MainAxis(double[] direction)
    {
        var v = RawHole.P(direction);
        if (v.Length < 1e-12) return null;
        var u = v.Unit;
        double[] c = [Math.Abs(u.X), Math.Abs(u.Y), Math.Abs(u.Z)];
        var i = Array.FindIndex(c, x => x > 0.9998);
        return i < 0 ? null : i;
    }

    private static int Directions(IReadOnlyList<RawHole> holes)
    {
        var found = new List<Vec3>();
        // Through holes last: they join the direction of a blind hole on the same axis.
        foreach (var h in holes.OrderBy(h => h.Blind == false))
        {
            var d = RawHole.P(h.Opening);
            if (d.Length < 1e-12) continue;
            d = d.Unit;
            // A through hole opens to both sides: one direction, whichever way it is written.
            if (!found.Any(f => h.Blind == false ? Math.Abs(f.Dot(d)) > 0.9998 : f.Dot(d) > 0.9998)) found.Add(d);
        }
        return found.Count;
    }

    private static double R(double x) => Math.Round(x, 3);
}
