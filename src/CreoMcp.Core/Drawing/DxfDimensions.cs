using System.Globalization;

namespace CreoMcp.Core.Drawing;

/// <summary>A DIMENSION entity of a DXF file written by Creo (sheet coordinates, sheet units).</summary>
/// <param name="Kind">DXF dimension type (group 70, low 3 bits): 0 linear, 1 aligned, 2 angular, 3 diameter, 4 radius, 5 angular 3-point, 6 ordinate.</param>
/// <param name="Angle">Group 50, the dimension line's rotation in degrees (0 when missing). Ordinate: 0 measures in X, 90 in Y (group 70, bit 64).</param>
/// <param name="Measure">Group 42, the measured value. Creo leaves it out for the zero of ordinate dimensions: 0.</param>
/// <param name="P10">Group 10/20: a point on the dimension line (linear) or the far chord point (diameter) or the center (radius) or the zero point (ordinate).</param>
/// <param name="P11">Group 11/21: the middle of the text.</param>
/// <param name="P13">Group 13/23: first extension line origin (linear) or the point measured to (ordinate).</param>
/// <param name="P14">Group 14/24: second extension line origin (linear).</param>
/// <param name="P15">Group 15/25: the near chord point (diameter) or the point on the arc (radius).</param>
/// <param name="Block">Group 2: the block with the drawn lines and text (see <see cref="DimensionGeometry"/>).</param>
public sealed record DxfDimension(int Kind, double Angle, double Measure, Point2? P10, Point2? P11, Point2? P13, Point2? P14, Point2? P15, string? Block = null);

public readonly record struct Point2(double X, double Y)
{
    public static Point2 operator +(Point2 a, Point2 b) => new(a.X + b.X, a.Y + b.Y);
    public static Point2 operator -(Point2 a, Point2 b) => new(a.X - b.X, a.Y - b.Y);
    public double DistanceTo(Point2 o) => Math.Sqrt((X - o.X) * (X - o.X) + (Y - o.Y) * (Y - o.Y));
}

/// <summary>Reads the DIMENSION entities of a DXF file and matches them to Creo's shown dimensions.</summary>
public static class DxfDimensions
{
    public static IReadOnlyList<DxfDimension> Parse(string dxf)
    {
        var lines = dxf.Replace("\r", "").Split('\n');
        var result = new List<DxfDimension>();
        Dictionary<int, string>? cur = null;
        void Flush()
        {
            if (cur is null) return;
            double D(int code) => cur.TryGetValue(code, out var s) && double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : double.NaN;
            Point2? P(int x) { var a = D(x); var b = D(x + 10); return double.IsNaN(a) || double.IsNaN(b) ? null : new Point2(a, b); }
            var flags = double.IsNaN(D(70)) ? 0 : (int)D(70);
            var kind = flags & 7;
            double angle = D(50), measure = D(42);
            if (kind == 6)
            {
                angle = (flags & 64) != 0 ? 0 : 90;
                if (double.IsNaN(measure)) measure = 0;
            }
            result.Add(new DxfDimension(kind, double.IsNaN(angle) ? 0 : angle, measure, P(10), P(11), P(13), P(14), P(15),
                cur.TryGetValue(2, out var block) ? block : null));
            cur = null;
        }
        for (var i = 0; i + 1 < lines.Length; i += 2)
        {
            if (!int.TryParse(lines[i].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var code)) continue;
            var value = lines[i + 1].Trim();
            if (code == 0)
            {
                Flush();
                if (value == "DIMENSION") cur = [];
            }
            else if (cur is not null && !cur.ContainsKey(code))
            {
                cur[code] = value;
            }
        }
        Flush();
        return result;
    }

    /// <summary>
    /// The DXF dimension of each shown dimension: same value, text nearest to the dimension's position (within
    /// <paramref name="maxDistance"/>). Each DXF dimension is used once. Returns symbol → DXF dimension.
    /// </summary>
    public static IReadOnlyDictionary<string, DxfDimension> Match(IEnumerable<(string Symbol, double Value, Point2 Position)> shown,
        IReadOnlyList<DxfDimension> dxf, double maxDistance = 8)
    {
        var candidates = new List<(string Symbol, DxfDimension Dim, double Distance)>();
        foreach (var (symbol, value, position) in shown)
        {
            foreach (var d in dxf)
            {
                if (d.P11 is null || double.IsNaN(d.Measure)) continue;
                if (Math.Abs(d.Measure - Math.Abs(value)) > Math.Max(1e-3, Math.Abs(value) * 1e-6)) continue;
                var dist = d.P11.Value.DistanceTo(position);
                if (dist <= maxDistance) candidates.Add((symbol, d, dist));
            }
        }
        var result = new Dictionary<string, DxfDimension>(StringComparer.OrdinalIgnoreCase);
        var used = new HashSet<DxfDimension>(ReferenceEqualityComparer.Instance);
        foreach (var c in candidates.OrderBy(c => c.Distance))
        {
            if (result.ContainsKey(c.Symbol) || used.Contains(c.Dim)) continue;
            result[c.Symbol] = c.Dim;
            used.Add(c.Dim);
        }
        return result;
    }
}
