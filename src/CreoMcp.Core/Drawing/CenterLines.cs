namespace CreoMcp.Core.Drawing;

public readonly record struct Vec3(double X, double Y, double Z)
{
    public static Vec3 operator +(Vec3 a, Vec3 b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
    public static Vec3 operator -(Vec3 a, Vec3 b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
    public static Vec3 operator *(Vec3 a, double k) => new(a.X * k, a.Y * k, a.Z * k);
    public double Dot(Vec3 b) => X * b.X + Y * b.Y + Z * b.Z;
    public Vec3 Cross(Vec3 b) => new(Y * b.Z - Z * b.Y, Z * b.X - X * b.Z, X * b.Y - Y * b.X);
    public double Length => Math.Sqrt(Dot(this));
    public Vec3 Unit => this * (1 / Length);
}

/// <summary>A cylindrical surface of the model: a point on its axis, the axis direction, radius and the corners of its bounding box (model units).</summary>
public sealed record Cylinder(Vec3 Origin, Vec3 Axis, double Radius, Vec3 BoxMin, Vec3 BoxMax);

/// <summary>An axis to draw: coaxial cylinders merged (largest radius, full length).</summary>
public sealed record ModelAxis(Vec3 Origin, Vec3 Direction, double Radius, double MinT, double MaxT);

/// <summary>A drawing view: its box on the sheet and the map from model to sheet (sheet = M · [x, y, z, 1], two rows).</summary>
public sealed record ViewProjection(string Name, Box Box, double[] RowX, double[] RowY)
{
    public Point2 Project(Vec3 p) => new(RowX[0] * p.X + RowX[1] * p.Y + RowX[2] * p.Z + RowX[3], RowY[0] * p.X + RowY[1] * p.Y + RowY[2] * p.Z + RowY[3]);

    /// <summary>The view looks along a model axis (front, side, top...); false for isometric and auxiliary views.</summary>
    public bool AlongModelAxis => OneComponent(RowX) && OneComponent(RowY);

    /// <summary>Model direction from the sheet to the viewer (x right, y up, right-handed).</summary>
    public Vec3 TowardViewer => new Vec3(RowX[0], RowX[1], RowX[2]).Cross(new Vec3(RowY[0], RowY[1], RowY[2])).Unit;

    private bool OneComponent(double[] row) => row.Take(3).Count(x => Math.Abs(x) > 0.001 * Scale) == 1;

    /// <summary>Sheet length of one model unit in the view plane (orthographic: the three unit axes project to 2·s² in total).</summary>
    public double Scale => Math.Sqrt((RowX[0] * RowX[0] + RowX[1] * RowX[1] + RowX[2] * RowX[2] + RowY[0] * RowY[0] + RowY[1] * RowY[1] + RowY[2] * RowY[2]) / 2);
}

/// <param name="Kind">cross (the axis points out of the view: a hole seen as a circle) or axis (the axis lies in the view).</param>
public sealed record CenterLine(string View, string Kind, Segment Line);

/// <summary>
/// Centerlines for a drawing: the axes of full cylinders (holes, pins, bosses; not rounds), drawn
/// as a cross where the axis points out of the view and as a line where it lies in the view, 3 mm past the edge.
/// </summary>
public static class CenterLines
{
    /// <summary>Overshoot past the circle or the end of the cylinder, sheet mm.</summary>
    public const double Overshoot = 3;

    public static IReadOnlyList<ModelAxis> GroupAxes(IEnumerable<Cylinder> cylinders, double tolerance = 0.01)
    {
        var groups = new List<(Vec3 O, Vec3 D, double R, List<Vec3> Corners)>();
        foreach (var c in cylinders)
        {
            if (c.Axis.Length < 1e-12 || c.Radius <= 0) continue;
            var d = c.Axis.Unit;
            // One sign for a direction, so that opposite axes of the same line match.
            var big = Math.Abs(d.X) >= Math.Abs(d.Y) && Math.Abs(d.X) >= Math.Abs(d.Z) ? d.X : Math.Abs(d.Y) >= Math.Abs(d.Z) ? d.Y : d.Z;
            if (big < 0) d = d * -1;
            var corners = Corners(c.BoxMin, c.BoxMax);
            var i = groups.FindIndex(g => g.D.Cross(d).Length < 1e-4 && (c.Origin - g.O).Cross(g.D).Length < tolerance);
            if (i < 0) groups.Add((c.Origin, d, c.Radius, corners));
            else
            {
                var g = groups[i];
                g.Corners.AddRange(corners);
                groups[i] = (g.O, g.D, Math.Max(g.R, c.Radius), g.Corners);
            }
        }
        var result = new List<ModelAxis>();
        foreach (var g in groups)
        {
            var ts = g.Corners.Select(p => (p - g.O).Dot(g.D)).ToList();
            // Full circle: the bounding boxes reach about 2r both ways across the axis (a round reaches about r).
            var e1 = (Math.Abs(g.D.X) < 0.9 ? new Vec3(1, 0, 0) : new Vec3(0, 1, 0)).Cross(g.D).Unit;
            var e2 = g.D.Cross(e1).Unit;
            double Span(Vec3 e) => g.Corners.Max(p => (p - g.O).Dot(e)) - g.Corners.Min(p => (p - g.O).Dot(e));
            if (Span(e1) < 1.8 * g.R || Span(e2) < 1.8 * g.R) continue;
            result.Add(new ModelAxis(g.O, g.D, g.R, ts.Min(), ts.Max()));
        }
        return result;
    }

    /// <summary>The lines per view, without those already drawn (within 0.2 mm), and the axes left out with the reason.</summary>
    public static (IReadOnlyList<CenterLine> Lines, IReadOnlyList<string> Skipped) Plan(IReadOnlyList<ModelAxis> axes, IReadOnlyList<ViewProjection> views,
        IReadOnlyList<Segment>? existing = null)
    {
        var lines = new List<CenterLine>();
        var skipped = new List<string>();
        foreach (var v in views)
        {
            var s = v.Scale;
            if (s <= 0) continue;
            var oblique = 0;
            foreach (var a in axes)
            {
                var p0 = v.Project(a.Origin + a.Direction * a.MinT);
                var p1 = v.Project(a.Origin + a.Direction * a.MaxT);
                var length = p0.DistanceTo(p1);
                var modelLength = (a.MaxT - a.MinT) * s;
                if (length < 0.02 * Math.Max(modelLength, a.Radius * s))
                {
                    var c = new Point2((p0.X + p1.X) / 2, (p0.Y + p1.Y) / 2);
                    if (!v.Box.Contains(c, 1)) continue;
                    var h = a.Radius * s + Overshoot;
                    lines.Add(new CenterLine(v.Name, "cross", new Segment(new(c.X - h, c.Y), new(c.X + h, c.Y))));
                    lines.Add(new CenterLine(v.Name, "cross", new Segment(new(c.X, c.Y - h), new(c.X, c.Y + h))));
                }
                else if (Math.Abs(length - modelLength) < 0.02 * modelLength)
                {
                    var mid = new Point2((p0.X + p1.X) / 2, (p0.Y + p1.Y) / 2);
                    if (!v.Box.Contains(mid, 1)) continue;
                    var u = new Point2((p1.X - p0.X) / length, (p1.Y - p0.Y) / length);
                    lines.Add(new CenterLine(v.Name, "axis", new Segment(new(p0.X - u.X * Overshoot, p0.Y - u.Y * Overshoot), new(p1.X + u.X * Overshoot, p1.Y + u.Y * Overshoot))));
                }
                else oblique++;
            }
            if (oblique > 0) skipped.Add($"{oblique} axis/axes in {v.Name} are neither along nor across the view");
        }
        // Axes behind each other give the same line in a side view: keep one. Lines already drawn are kept as they are.
        var unique = new List<CenterLine>();
        foreach (var l in lines)
        {
            if (unique.Any(u => u.View == l.View && Same(u.Line, l.Line))) continue;
            if (existing is not null && existing.Any(e => Same(e, l.Line))) continue;
            unique.Add(l);
        }
        return (unique, skipped);
    }

    private static bool Same(Segment a, Segment b, double tol = 0.2) =>
        (a.A.DistanceTo(b.A) < tol && a.B.DistanceTo(b.B) < tol) || (a.A.DistanceTo(b.B) < tol && a.B.DistanceTo(b.A) < tol);

    private static List<Vec3> Corners(Vec3 a, Vec3 b) =>
    [
        new(a.X, a.Y, a.Z), new(b.X, a.Y, a.Z), new(a.X, b.Y, a.Z), new(a.X, a.Y, b.Z),
        new(b.X, b.Y, a.Z), new(b.X, a.Y, b.Z), new(a.X, b.Y, b.Z), new(b.X, b.Y, b.Z),
    ];
}
