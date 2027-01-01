namespace CreoMcp.Core.DrawingLibrary;

/// <summary>Differences between the forms of two parts, each 0 (the same) to 1.</summary>
/// <param name="Material">Share of the material that is not at the same place in both boxes.</param>
/// <param name="Proportions">Of the bounding boxes.</param>
/// <param name="Round">Large outer cylinders: size and direction.</param>
/// <param name="HoleAxes">Along which sides of the box the holes run; null when a part has no holes.</param>
public sealed record FormDifference(double Material, double Proportions, double Round, double? HoleAxes);

/// <summary>Compares two parts in all positions, also mirrored: neither says anything about how a part is drawn.</summary>
public static class FormSimilarity
{
    private const int N = PartGrid.N;

    // Orders[i][k]: which axis of the second part lies along axis k of the first.
    private static readonly int[][] Orders = [[0, 1, 2], [0, 2, 1], [1, 0, 2], [1, 2, 0], [2, 0, 1], [2, 1, 0]];

    /// <summary>The difference in the position where the parts fit best, or null when a form is not known.</summary>
    public static FormDifference? Compare(PartFingerprint a, PartFingerprint b)
    {
        if (a.Form is not { Axes.Count: 3 } fa || b.Form is not { Axes.Count: 3 } fb) return null;
        var filled = Filled(fa.Cells);
        var other = Filled(fb.Cells).Count;
        return Orders.Select(o => In(fa, fb, filled, other, o, a.HoleCount > 0 && b.HoleCount > 0))
            .MinBy(d => PartSimilarity.MaterialWeight * d.Material + PartSimilarity.ProportionWeight * d.Proportions
                      + PartSimilarity.RoundWeight * d.Round + PartSimilarity.HoleAxisWeight * (d.HoleAxes ?? 0));
    }

    private static FormDifference In(PartForm a, PartForm b, List<int[]> filled, int other, int[] order, bool holes)
    {
        var axes = order.Select(o => b.Axes[o]).ToArray();
        double la = a.Axes.Max(x => x.Length), lb = axes.Max(x => x.Length);
        double proportions = 0, round = 0, holeAxes = 0;
        for (var i = 0; i < 3; i++)
        {
            proportions += PartSimilarity.Factor(a.Axes[i].Length / la, axes[i].Length / lb, 4);
            round += Math.Abs(a.Axes[i].Round - axes[i].Round);
            holeAxes += Math.Abs(a.Axes[i].Holes - axes[i].Holes);
        }
        // Skew holes are along no side: the share that is missing.
        holeAxes += Math.Abs(a.Axes.Sum(x => x.Holes) - axes.Sum(x => x.Holes));
        // One side is the longest in both parts, so only two can differ in proportion.
        return new FormDifference(Material(filled, b.Cells, other, order), Math.Min(1, proportions / 2), Math.Min(1, round), holes ? Math.Min(1, holeAxes / 2) : null);
    }

    /// <summary>1 minus the cells filled in both, divided by those filled in one or both, for the best of the eight mirrorings.</summary>
    private static double Material(List<int[]> a, byte[] b, int inB, int[] order)
    {
        var most = 0;
        Span<int> p = stackalloc int[3];
        for (var mirror = 0; mirror < 8; mirror++)
        {
            var both = 0;
            foreach (var cell in a)
            {
                for (var i = 0; i < 3; i++) p[order[i]] = (mirror >> i & 1) != 0 ? N - 1 - cell[i] : cell[i];
                if (PartGrid.Has(b, p[0], p[1], p[2])) both++;
            }
            most = Math.Max(most, both);
        }
        var all = a.Count + inB - most;
        return all == 0 ? 0 : 1 - (double)most / all;
    }

    private static List<int[]> Filled(byte[] cells)
    {
        var result = new List<int[]>();
        for (var z = 0; z < N; z++)
            for (var y = 0; y < N; y++)
                for (var x = 0; x < N; x++)
                    if (PartGrid.Has(cells, x, y, z)) result.Add([x, y, z]);
        return result;
    }
}
