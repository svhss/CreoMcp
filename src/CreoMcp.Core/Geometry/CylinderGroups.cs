using CreoMcp.Core.Dto;

namespace CreoMcp.Core.Geometry;

/// <summary>
/// One cylindrical solid face as Creo gives it. Creo splits a cylinder into faces (two half-cylinders per hole is
/// normal), so one hole shows up as two or more faces.
/// </summary>
/// <param name="Origin">A point on the axis (the cylinder's CoordSys origin).</param>
/// <param name="Axis">Axis direction (CoordSys Z). The sign has no meaning.</param>
/// <param name="UMin">Angle range of the face in radians (u parameter).</param>
/// <param name="VMin">Range along Axis from Origin (v parameter).</param>
/// <param name="Concave">True when the material is outside the cylinder (a hole, bore or inner fillet): Creo's
/// surface orientation INWARD. False for a shaft, boss or outer round (OUTWARD).</param>
public sealed record CylinderFace(
    int SurfaceId, int? FeatureId, double Radius, double[] Origin, double[] Axis,
    double UMin, double UMax, double VMin, double VMax, bool Concave);

/// <summary>
/// Merges the cylindrical faces of a solid into whole cylinders: same axis line, same radius, same side and
/// overlapping axial range. Cylinders on one axis line share an axis_group number, so a counterbored hole
/// (two coaxial concave cylinders) is one axis_group.
/// </summary>
public static class CylinderGroups
{
    public static IReadOnlyList<CylinderRef> Build(IEnumerable<CylinderFace> faces, double tolerance = 1e-3)
    {
        var lines = new List<Line>();
        foreach (var f in faces.OrderBy(f => f.SurfaceId))
        {
            var dir = Normalize(f.Axis);
            if (dir is null) continue;
            var flip = Canonical(dir);
            if (flip) dir = Scale(dir, -1);
            var along = Dot(f.Origin, dir);
            var foot = Sub(f.Origin, Scale(dir, along)); // closest point of the axis line to the model origin
            var (v0, v1) = flip ? (-f.VMax, -f.VMin) : (f.VMin, f.VMax);
            var line = lines.FirstOrDefault(l => Math.Abs(Dot(l.Dir, dir)) > 1 - 1e-6 && Dist(l.Foot, foot) < tolerance);
            if (line is null)
            {
                line = new Line(dir, foot, lines.Count + 1);
                lines.Add(line);
            }
            line.Faces.Add(new Placed(f, along + Math.Min(v0, v1), along + Math.Max(v0, v1)));
        }

        var result = new List<CylinderRef>();
        foreach (var line in lines)
        {
            var clusters = new List<List<Placed>>();
            foreach (var p in line.Faces.OrderBy(p => p.Face.Concave).ThenBy(p => p.Face.Radius).ThenBy(p => p.T0))
            {
                var c = clusters.FirstOrDefault(c =>
                    c[0].Face.Concave == p.Face.Concave &&
                    Math.Abs(c[0].Face.Radius - p.Face.Radius) < tolerance &&
                    c.Min(x => x.T0) <= p.T1 + tolerance && p.T0 <= c.Max(x => x.T1) + tolerance);
                if (c is null) clusters.Add([p]); else c.Add(p);
            }
            foreach (var c in clusters.OrderBy(c => c.Min(x => x.T0)).ThenBy(c => c[0].Face.Radius))
            {
                var t0 = c.Min(x => x.T0);
                var t1 = c.Max(x => x.T1);
                var sweep = Math.Min(360.0, c.Sum(x => Math.Abs(x.Face.UMax - x.Face.UMin)) * 180 / Math.PI);
                var full = sweep >= 359.9;
                var concave = c[0].Face.Concave;
                var r = c[0].Face.Radius;
                result.Add(new CylinderRef
                {
                    AxisGroup = line.Number,
                    Kind = (concave, full) switch
                    {
                        (true, true) => "hole",
                        (false, true) => "boss",
                        (true, false) => "partial_concave",
                        (false, false) => "partial_convex",
                    },
                    Radius = Math.Round(r, 6),
                    Diameter = Math.Round(2 * r, 6),
                    Start = Round(Add(line.Foot, Scale(line.Dir, t0))),
                    End = Round(Add(line.Foot, Scale(line.Dir, t1))),
                    Direction = Round(line.Dir),
                    Length = Math.Round(t1 - t0, 6),
                    SweepDeg = Math.Round(sweep, 2),
                    Surfaces = c.Select(x => "geom:surface:" + x.Face.SurfaceId).ToList(),
                    FeatureIds = c.Where(x => x.Face.FeatureId.HasValue).Select(x => x.Face.FeatureId!.Value).Distinct().ToList(),
                });
            }
        }
        return result;
    }

    /// <summary>
    /// Holes: the concave full cylinders (kind hole) of one axis group whose axial ranges touch or overlap are one
    /// hole, so a counterbored or stepped hole counts once. Diameter is the smallest step (the drill).
    /// </summary>
    public static IReadOnlyList<HoleRef> Holes(IReadOnlyList<CylinderRef> cylinders, double tolerance = 1e-3)
    {
        var result = new List<HoleRef>();
        foreach (var group in cylinders.Where(c => c.Kind == "hole").GroupBy(c => c.AxisGroup).OrderBy(g => g.Key))
        {
            var dir = group.First().Direction;
            var chains = new List<List<(CylinderRef C, double T0, double T1)>>();
            foreach (var item in group.Select(c => (C: c, T0: Dot(c.Start, dir), T1: Dot(c.End, dir))).OrderBy(x => x.T0))
            {
                var last = chains.Count == 0 ? null : chains[^1];
                if (last is not null && item.T0 <= last.Max(x => x.T1) + tolerance) last.Add(item);
                else chains.Add([item]);
            }
            foreach (var chain in chains)
            {
                var first = chain.MinBy(x => x.T0);
                var end = chain.MaxBy(x => x.T1);
                result.Add(new HoleRef
                {
                    AxisGroup = group.Key,
                    Diameter = chain.Min(x => x.C.Diameter),
                    Steps = chain.Select(x => x.C.Diameter).ToList(),
                    Start = first.C.Start,
                    End = end.C.End,
                    Direction = dir,
                    Length = Math.Round(end.T1 - first.T0, 6),
                    Surfaces = chain.SelectMany(x => x.C.Surfaces).ToList(),
                    FeatureIds = chain.SelectMany(x => x.C.FeatureIds).Distinct().ToList(),
                });
            }
        }
        return result;
    }

    private sealed record Line(double[] Dir, double[] Foot, int Number)
    {
        public List<Placed> Faces { get; } = [];
    }

    private sealed record Placed(CylinderFace Face, double T0, double T1);

    /// <summary>True when dir must be flipped so that its first clearly non-zero component is positive.</summary>
    private static bool Canonical(double[] dir)
    {
        foreach (var x in dir)
            if (Math.Abs(x) > 1e-9) return x < 0;
        return false;
    }

    private static double[]? Normalize(double[] v)
    {
        var n = Math.Sqrt(Dot(v, v));
        return n < 1e-12 ? null : Scale(v, 1 / n);
    }

    private static double Dot(double[] a, double[] b) => a[0] * b[0] + a[1] * b[1] + a[2] * b[2];
    private static double[] Scale(double[] a, double s) => [a[0] * s, a[1] * s, a[2] * s];
    private static double[] Add(double[] a, double[] b) => [a[0] + b[0], a[1] + b[1], a[2] + b[2]];
    private static double[] Sub(double[] a, double[] b) => [a[0] - b[0], a[1] - b[1], a[2] - b[2]];
    private static double Dist(double[] a, double[] b) => Math.Sqrt(Dot(Sub(a, b), Sub(a, b)));

    private static double[] Round(double[] a) => a.Select(x => { var r = Math.Round(x, 6); return r == 0 ? 0.0 : r; }).ToArray();
}
