namespace CreoMcp.Core.DrawingLibrary;

/// <param name="Distance">0 = the same in everything compared, 1 = nothing in common.</param>
/// <param name="Reasons">What matches, in words for the AI.</param>
public sealed record Similarity(double Distance, IReadOnlyList<string> Reasons);

/// <summary>How much two parts look alike. Only parts of the same shape class are compared.</summary>
public static class PartSimilarity
{
    // The weights, in one place. Checked on finished drawings. Feature types say
    // least: the same shape can be modeled in many ways.
    public const double MaterialWeight = 0.35;
    public const double ProportionWeight = 0.20;
    public const double RoundWeight = 0.10;
    public const double HoleAxisWeight = 0.10;
    public const double HoleWeight = 0.10;
    public const double SizeWeight = 0.10;
    public const double FeatureWeight = 0.05;

    /// <summary>A match farther away than this is not shown as an example.</summary>
    public const double MaxDistance = 0.35;

    /// <summary>
    /// Parts with less than half of their material at the same place do not look alike, whatever else they share. For the
    /// test parts, good examples differ by 0.42 at most and wrong ones by 0.57 at least.
    /// </summary>
    public const double MaxMaterialDifference = 0.5;

    /// <summary>Null when the shape classes or the forms differ, or when there is no size to compare.</summary>
    public static Similarity? Compare(PartFingerprint a, PartFingerprint b)
    {
        if (a.Shape != b.Shape) return null;
        if (a is not { Longest: > 0, Middle: > 0, Shortest: > 0 } || b is not { Longest: > 0, Middle: > 0, Shortest: > 0 }) return null;

        // A ratio counts fully from a factor of 4 (proportions), 10 (size) or 8 (number of holes).
        var form = FormSimilarity.Compare(a, b);
        if (form?.Material > MaxMaterialDifference) return null;
        var proportions = form?.Proportions ?? (Factor(a.Middle.Value / a.Longest.Value, b.Middle.Value / b.Longest.Value, 4)
                                              + Factor(a.Shortest.Value / a.Longest.Value, b.Shortest.Value / b.Longest.Value, 4)) / 2;
        // Without the form only the filled share of the box tells a hook from a full plate.
        double? material = form?.Material ?? (a.FillRatio is { } fa && b.FillRatio is { } fb ? Math.Min(1, Math.Abs(fa - fb) / 0.5) : null);
        var size = Factor(a.Longest.Value, b.Longest.Value, 10);
        var holes = Holes(a, b);
        var oneHasNone = (a.HoleCount == 0) != (b.HoleCount == 0);
        var holeAxes = oneHasNone ? 1 : form?.HoleAxes ?? Math.Min(1, Math.Abs(a.HoleDirections - b.HoleDirections) / 2.0);
        // An imported part has no feature history to compare.
        double? features = Imported(a) || Imported(b) ? null : Features(a.Features, b.Features);

        var reasons = new List<string> { $"both {a.Shape.Replace('_', ' ')}" };
        if (form is { Material: < 0.3 }) reasons.Add("similar form");
        if (proportions < 0.15) reasons.Add("similar proportions");
        if (size < 0.15) reasons.Add("similar size");
        if (form is { Round: < 0.15 } && a.Form!.Axes.Any(x => x.Round >= 0.3)) reasons.Add("similar round shape");
        if (a.HoleCount == b.HoleCount) reasons.Add(a.HoleCount == 0 ? "no holes" : $"same number of holes ({a.HoleCount})");
        else if (holes < 0.2) reasons.Add("similar number and kind of holes");
        if (form is { HoleAxes: < 0.15 }) reasons.Add("holes along the same sides");
        if (features < 0.25) reasons.Add("similar features");
        // What is not known does not count, for or against.
        (double Weight, double? Distance)[] parts =
        [
            (MaterialWeight, material), (ProportionWeight, proportions), (RoundWeight, form?.Round), (HoleAxisWeight, holeAxes), (HoleWeight, holes), (SizeWeight, size), (FeatureWeight, features),
        ];
        var known = parts.Where(p => p.Distance is not null).ToList();
        return new Similarity(Math.Round(known.Sum(p => p.Weight * p.Distance!.Value) / known.Sum(p => p.Weight), 4), reasons);
    }

    private static bool Imported(PartFingerprint p) => p.Features.ContainsKey("IMPORT");

    /// <summary>Number and kind of the holes; their directions are compared with the form.</summary>
    private static double Holes(PartFingerprint a, PartFingerprint b)
    {
        if (a.HoleCount == 0 && b.HoleCount == 0) return 0;
        if (a.HoleCount == 0 || b.HoleCount == 0) return 1;
        var count = Factor(a.HoleCount, b.HoleCount, 8);
        double Share(int x, PartFingerprint p) => (double)x / p.HoleCount;
        var threaded = Math.Abs(Share(a.ThreadedHoles, a) - Share(b.ThreadedHoles, b));
        var blind = Math.Abs(Share(a.BlindHoles, a) - Share(b.BlindHoles, b));
        return 0.6 * count + 0.2 * threaded + 0.2 * blind;
    }

    /// <summary>1 minus the shared part of the feature counts.</summary>
    private static double Features(IReadOnlyDictionary<string, int> a, IReadOnlyDictionary<string, int> b)
    {
        var types = a.Keys.Union(b.Keys).ToList();
        if (types.Count == 0) return 0;
        int shared = 0, all = 0;
        foreach (var t in types)
        {
            int x = a.GetValueOrDefault(t), y = b.GetValueOrDefault(t);
            shared += Math.Min(x, y);
            all += Math.Max(x, y);
        }
        return 1 - (double)shared / all;
    }

    internal static double Factor(double a, double b, double full) => Math.Min(1, Math.Abs(Math.Log(a / b)) / Math.Log(full));
}
