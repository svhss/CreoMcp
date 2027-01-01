using System.Text.RegularExpressions;

namespace CreoMcp.Core.Drawing;

/// <param name="Circle">The hole is seen as a circle there (its axis points out of the view).</param>
/// <param name="Hidden">A circle, but seen from the closed end: only hidden lines show it.</param>
/// <param name="Narrow">A stepped through hole seen from its narrow end: the counterbore or countersink is behind.</param>
public sealed record HoleView(string View, bool Circle, bool Hidden = false, bool Narrow = false);

/// <param name="Opening">Direction from the bottom of the hole to the side it was drilled from.</param>
/// <param name="Blind">The hole ends in the material. False when it goes through or that is not known.</param>
/// <param name="Stepped">The wide end (counterbore, countersink) is only at the opening, so a through hole looks different from behind.</param>
/// <param name="Count">How many holes the feature makes: one hole feature can sit on several sketch points.</param>
public sealed record HoleAxis(Vec3 Opening, bool Blind, bool Stepped = false, int Count = 1)
{
    /// <summary>The hole is a circle in the view, but the view looks at its closed end.</summary>
    public bool HiddenIn(ViewProjection view) => Blind && Opening.Unit.Dot(view.TowardViewer) < -0.98;

    /// <summary>
    /// A view without hidden lines shows nothing of the hole: it looks at the closed end, or from the side, where only
    /// hidden lines show a hole.
    /// </summary>
    public bool InvisibleIn(ViewProjection view) => HiddenIn(view) || Math.Abs(Opening.Unit.Dot(view.TowardViewer)) < 0.02;
}

/// <summary>A surface of a hole feature. Direction, Radius and Origin (a point on the axis) only for cylinders.</summary>
public sealed record HoleSurface(double Radius, Vec3? Direction, Vec3 BoxMin, Vec3 BoxMax, Vec3? Origin = null);

/// <summary>Where a hole's note goes and how its text reads.</summary>
public static partial class HoleNotes
{
    /// <summary>
    /// The direction a hole opens to. The Z axis of a hole's cylinder points from its bottom to the side it was drilled
    /// from (seen live on every hole checked). The hole is blind when it has a surface below its cylinders: the
    /// drill tip or a flat bottom. Null when the hole has no cylinder.
    /// </summary>
    public static HoleAxis? AxisOf(IReadOnlyList<HoleSurface> surfaces)
    {
        var main = surfaces.Where(s => s.Direction is { Length: > 1e-12 }).MaxBy(s => s.Radius);
        if (main is null) return null;
        var d = main.Direction!.Value.Unit;
        (double Min, double Max) Range(HoleSurface s)
        {
            double a = s.BoxMin.Dot(d), b = s.BoxMax.Dot(d);
            return (Math.Min(a, b), Math.Max(a, b));
        }
        // Only the hole's own direction counts, so a hole along a model axis is exact and an oblique one approximate.
        var bottom = surfaces.Where(s => s.Direction is not null).Min(s => Range(s).Min);
        var blind = surfaces.Any(s => s.Direction is null && (Range(s).Min + Range(s).Max) / 2 < bottom + 1e-3);
        var stepped = Range(main).Min > bottom + 1e-3;
        return new HoleAxis(d, blind, stepped, Lines(surfaces.Where(s => Math.Abs(s.Radius - main.Radius) < 1e-3), d));
    }

    /// <summary>
    /// Different axis lines of these cylinders. The two halves of a hole share a line, and so do the pieces of a hole
    /// through two walls.
    /// </summary>
    private static int Lines(IEnumerable<HoleSurface> cylinders, Vec3 along)
    {
        var lines = new List<Vec3>();
        foreach (var s in cylinders)
        {
            if (s.Origin is not { } at || s.Direction is not { Length: > 1e-12 } d || Math.Abs(d.Unit.Dot(along)) < 0.9999) continue;
            if (!lines.Any(l => (l - at).Cross(along).Length < 1e-3)) lines.Add(at);
        }
        return Math.Max(1, lines.Count);
    }

    /// <summary>
    /// The line that says how often the hole is there, "(2x)", for the end of its note. Null for a single hole and when
    /// the note itself already gives a count ("4x M5-10-tief").
    /// </summary>
    public static string? CountLine(string note, int count) => count < 2 || OwnCount().IsMatch(note) ? null : $"({count}x)";

    /// <summary>Whether a note in the drawing is this hole's note, as it is or with lines added under it, e.g. "(2x)".</summary>
    public static bool IsNoteOf(string shown, string holeNote)
    {
        var text = shown.Replace("\n", " / ");
        return text == holeNote || text.StartsWith(holeNote + " / ", StringComparison.Ordinal);
    }

    /// <summary>The hole feature of a shown note: its raw text is a callout to the model's note, "&amp;Note_1:FID_416".</summary>
    public static int? FeatureOf(string raw) =>
        ModelNote().Match(raw) is { Success: true } m && int.TryParse(m.Groups[1].Value, out var id) ? id : null;

    /// <summary>
    /// The view for a hole's note: the first one that sees the open end as a circle (for a stepped through hole the wide
    /// end, when a view does), else the first one that sees the
    /// closed end as a circle, else the first one where the axis lies in the view, else the first view. Views come in the
    /// drawing's order (main view first).
    /// </summary>
    public static HoleView? ChooseView(HoleAxis? axis, IReadOnlyList<ViewProjection> views)
    {
        if (views.Count == 0) return null;
        if (axis is null || axis.Opening.Length < 1e-12) return new HoleView(views[0].Name, false);
        var d = axis.Opening.Unit;
        var circles = views.Where(v => Projected(v, d) < 0.02).ToList();
        if (axis.Stepped && circles.FirstOrDefault(v => d.Dot(v.TowardViewer) > 0.98) is { } wide) return new HoleView(wide.Name, true);
        if (circles.FirstOrDefault(v => !axis.HiddenIn(v)) is { } open) return new HoleView(open.Name, true, Narrow: axis.Stepped);
        if (circles.Count > 0) return new HoleView(circles[0].Name, true, true);
        return new HoleView((views.FirstOrDefault(v => Projected(v, d) > 0.98) ?? views[0]).Name, false);
    }

    /// <summary>
    /// Whether a hole's note already gives this dimension of the hole: a diameter or depth with a value the note names.
    /// Two lengths of the same value (a depth and a position) are told apart by nothing, so neither counts.
    /// </summary>
    public static bool Repeats(string note, double value, string type, IEnumerable<(double Value, string Type)> holeDimensions)
    {
        if (type is not ("diameter" or "linear")) return false;
        if (!Numbers().Matches(note).Any(m => Math.Abs(double.Parse(m.Value, System.Globalization.CultureInfo.InvariantCulture) - value) < 1e-6)) return false;
        return type == "diameter" || holeDimensions.Count(x => x.Type == "linear" && Math.Abs(x.Value - value) < 1e-6) == 1;
    }

    /// <summary>
    /// Creo's special symbols (between control characters 1 and 2) as normal text: the hole note "n6.0 H7 x18.0" in the
    /// symbol font reads "⌀6.0 H7 ↧18.0".
    /// </summary>
    public static string PlainText(string text) =>
        Control().Replace(Special().Replace(text, m => string.Concat(m.Groups[1].Value.Select(c => c switch
        {
            'n' => "⌀",
            'x' => "↧",
            'v' => "⌴",
            'w' => "⌵",
            'j' => "⌖",
            '$' => "°",
            'o' => "□",
            _ => c.ToString(),
        }))), "").Trim();

    /// <summary>Length of the unit axis in the view, 1 = it lies in the view plane, 0 = it points out of it.</summary>
    private static double Projected(ViewProjection v, Vec3 d)
    {
        var x = v.RowX[0] * d.X + v.RowX[1] * d.Y + v.RowX[2] * d.Z;
        var y = v.RowY[0] * d.X + v.RowY[1] * d.Y + v.RowY[2] * d.Z;
        return v.Scale <= 0 ? 1 : Math.Sqrt(x * x + y * y) / v.Scale;
    }

    // Numbers with their decimals, not those of a fit (H7) or a thread class (6H); M6 and Ø6 count, "2x" does not.
    [GeneratedRegex(@"(?<![A-LN-Za-ln-z\d.])\d+(\.\d+)?(?![\dA-WYZa-wyz]|x\s)")] private static partial Regex Numbers();
    // "4x M5", "(2x)", "2 x ⌀6.6"; not the pitch of M8x1.25 nor the angle in ⌀12.0 x90.000°.
    [GeneratedRegex(@"(?<![A-Za-z\d.])\d+ ?[x×](?![\d.])")] private static partial Regex OwnCount();
    [GeneratedRegex(@"^&[^:&\s]+:FID_(\d+)\b")] private static partial Regex ModelNote();
    [GeneratedRegex("\u0001([^\u0002]*)\u0002")] private static partial Regex Special();
    [GeneratedRegex("[\u0001\u0002]")] private static partial Regex Control();
}
