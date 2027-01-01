using CreoMcp.Core.Drawing;

namespace CreoMcp.Tests;

public sealed class CenterLinesTests
{
    private static readonly Vec3 Z = new(0, 0, 1);

    // A 56 × 40 × 8 plate: two Ø6.6 holes (each as two half surfaces, the way Creo splits them), a counterbore
    // (Ø9 and Ø15 on one axis, axis given the other way round), and an R10 round on an edge (a quarter cylinder).
    private static readonly Cylinder[] Plate =
    [
        new(new(17, 20, 0), Z, 3.3, new(13.7, 20, 0), new(20.3, 23.3, 8)),
        new(new(17, 20, 8), Z * -1, 3.3, new(13.7, 16.7, 0), new(20.3, 20, 8)),
        new(new(39, 20, 0), Z, 3.3, new(35.7, 16.7, 0), new(42.3, 23.3, 8)),
        new(new(50, 30, 0), Z, 4.5, new(45.5, 25.5, 0), new(54.5, 34.5, 8)),
        new(new(50, 30, 8), Z * -1, 7.5, new(42.5, 22.5, 4), new(57.5, 37.5, 8)),
        new(new(0, 40, 0), new(1, 0, 0), 10, new(0, 30, -2), new(56, 40, 8)),
    ];

    private static readonly ViewProjection Top = new("top", new Box(50, 100, 106, 140), [1, 0, 0, 50], [0, 1, 0, 100]);
    private static readonly ViewProjection Front = new("front", new Box(50, 200, 106, 208), [1, 0, 0, 50], [0, 0, 1, 200]);

    [Fact]
    public void GroupAxes_MergesHalvesAndCounterboresSkipsRounds()
    {
        var axes = CenterLines.GroupAxes(Plate);
        Assert.Equal(3, axes.Count);
        var cbore = axes.Single(a => Math.Abs(a.Origin.X - 50) < 1e-9);
        Assert.Equal(7.5, cbore.Radius);
        Assert.Equal(8, cbore.MaxT - cbore.MinT, 6);
    }

    [Fact]
    public void Plan_CrossesInTopViewAxesInFrontView()
    {
        var (lines, skipped) = CenterLines.Plan(CenterLines.GroupAxes(Plate), [Top, Front]);
        Assert.Empty(skipped);
        var top = lines.Where(l => l.View == "top").ToList();
        Assert.Equal(6, top.Count);
        Assert.All(top, l => Assert.Equal("cross", l.Kind));
        var h = top.First(l => Math.Abs(l.Line.A.Y - l.Line.B.Y) < 1e-9 && Math.Abs(l.Line.A.Y - 120) < 1e-9 && l.Line.A.X < 70);
        Assert.Equal(67 - 6.3, h.Line.A.X, 6);
        Assert.Equal(67 + 6.3, h.Line.B.X, 6);
        var front = lines.Where(l => l.View == "front").ToList();
        Assert.Equal(3, front.Count);
        var f = front.First(l => Math.Abs(l.Line.A.X - 67) < 1e-9);
        Assert.Equal(197, Math.Min(f.Line.A.Y, f.Line.B.Y), 6);
        Assert.Equal(211, Math.Max(f.Line.A.Y, f.Line.B.Y), 6);
    }

    [Fact]
    public void Plan_SkipsDrawnLinesAndObliqueAxes()
    {
        var axes = CenterLines.GroupAxes(Plate);
        var first = CenterLines.Plan(axes, [Top]).Lines;
        Assert.Empty(CenterLines.Plan(axes, [Top], first.Select(l => l.Line).ToList()).Lines);
        var tilted = new ViewProjection("iso", new Box(0, 0, 300, 300), [0.7, 0.7, 0, 100], [-0.4, 0.4, 0.8, 100]);
        var (lines, skipped) = CenterLines.Plan(axes, [tilted]);
        Assert.Empty(lines);
        Assert.Single(skipped);
    }
}
