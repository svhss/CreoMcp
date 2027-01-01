using CreoMcp.Core.Drawing;

namespace CreoMcp.Tests;

/// <summary>The rules of dimension_chamfers that need no Creo. Scale 2, view 80 x 80 on the sheet.</summary>
public class ChamfersTests
{
    private static readonly ViewProjection Front = new("main_view", new Box(50, 100, 130, 180), [2, 0, 0, 50], [0, 2, 0, 100]);
    private static readonly ViewProjection Top = new("top_2", new Box(50, 40, 130, 60), [2, 0, 0, 50], [0, 0, -2, 60]);

    /// <summary>Chamfer on the upper edge of a 40 x 40 x 10 block, at x = 40 (right) or x = 0 (left).</summary>
    private static ChamferFace Straight(bool right, double size = 1, int key = 0, int feature = 7)
    {
        double a = right ? 40 - size : size, b = right ? 40 : 0;
        var h = Math.Sqrt(0.5);
        ChamferEdge[] edges =
        [
            new(new Vec3(a, 40, 0), new Vec3(a, 40, 10), key), new(new Vec3(b, 40 - size, 0), new Vec3(b, 40 - size, 10), key + 1),
            new(new Vec3(a, 40, 0), new Vec3(b, 40 - size, 0), key + 2), new(new Vec3(a, 40, 10), new Vec3(b, 40 - size, 10), key + 3),
        ];
        return new ChamferFace(feature, new Vec3(right ? h : -h, h, 0), edges, [], [.. edges.SelectMany(e => new[] { e.A, e.B })]);
    }

    private static ChamferFace Cone(double at, double height, double wide, double narrow) =>
        new(9, new Vec3(1, 0, 0), [], [new(new Vec3(at, 20, 5), wide, 20), new(new Vec3(at + height, 20, 5), narrow, 21)], []);

    private static (IReadOnlyList<ChamferDimension> Add, IReadOnlyList<double> Nowhere) Plan(IReadOnlyList<ChamferFace> faces, params ChamferView[] views) =>
        Chamfers.Plan(faces, views, views.Select(v => v.View.Box).ToList(), 210, 297);

    [Fact]
    public void Size_OnlyFor45Degrees()
    {
        Assert.Equal(1, Straight(true).Size!.Value, 6);
        Assert.Equal(2.5, Cone(30, 2.5, 10, 7.5).Size!.Value, 6);
        Assert.Null(Cone(30, 1, 10, 9.42).Size);
        Assert.Null((Straight(true) with { Direction = new Vec3(0.5, Math.Sqrt(0.75), 0) }).Size);
    }

    [Fact]
    public void Plan_OneDimensionPerSizeWithItsCount()
    {
        var (add, nowhere) = Plan([Straight(true), Straight(false, key: 10)], new ChamferView(Front, []));
        var d = Assert.Single(add);
        Assert.Empty(nowhere);
        Assert.Equal((2, "main_view", 1.0), (d.Count, d.View, d.Size));
        // Both ends of the sloped edge that is nearer to the viewer (z = 10).
        Assert.Equal(d.KeyA, d.KeyB);
        Assert.Contains(d.KeyA, new[] { 3, 13 });
    }

    [Fact]
    public void Plan_PutsTheTextOutsideTheViewOnAFreeSide()
    {
        var free = Assert.Single(Plan([Straight(true)], new ChamferView(Front, [])).Add);
        Assert.False(free.Horizontal);
        Assert.Equal(new Point2(140, 186), free.Text);
        var crowded = Assert.Single(Plan([Straight(true)], new ChamferView(Front, [new MeasuredPair(false, 100, 180, new Point2(140, 140))])).Add);
        Assert.True(crowded.Horizontal);
        Assert.Equal(new Point2(136, 190), crowded.Text);
    }

    [Fact]
    public void Plan_TakesAnotherRowWhereADimensionIs()
    {
        var d = Assert.Single(Plan([Straight(true)], new ChamferView(Front,
            [new MeasuredPair(false, 100, 180, new Point2(140, 140)), new MeasuredPair(true, 50, 130, new Point2(90, 190))])).Add);
        Assert.Equal(147, d.Horizontal ? d.Text.Y - 43 : d.Text.X);
    }

    [Fact]
    public void Plan_NeedsAViewFromTheSide()
    {
        var (add, nowhere) = Plan([Straight(true)], new ChamferView(Top, []));
        Assert.Empty(add);
        Assert.Equal([1.0], nowhere);
        Assert.Equal("main_view", Assert.Single(Plan([Straight(true)], new ChamferView(Top, []), new ChamferView(Front, [])).Add).View);
    }

    [Fact]
    public void Plan_ARoundChamferGoesBetweenItsTwoRims()
    {
        var d = Assert.Single(Plan([Cone(38, 2, 20, 18)], new ChamferView(Front, [])).Add);
        Assert.Equal((20, 21, 1), (d.KeyA, d.KeyB, d.Count));
    }

    [Fact]
    public void Count_FacesThatTouchAreOneChamfer()
    {
        Assert.Equal(2, Chamfers.Count([Straight(true), Straight(false)]));
        Assert.Equal(1, Chamfers.Count([Cone(38, 2, 20, 18), Cone(38, 2, 20, 18)]));
        var around = Straight(true) with { Corners = [new Vec3(39, 40, 10), new Vec3(1, 40, 10)] };
        Assert.Equal(1, Chamfers.Count([Straight(true), around, Straight(false)]));
        // Round a block with rounded edges: the corner is a cone that shares only corner points with the flat faces.
        var corner = Cone(38, 1, 2, 1) with { Corners = [new Vec3(39, 40, 10), new Vec3(1, 40, 10)] };
        Assert.Equal(1, Chamfers.Count([Straight(true), corner, Straight(false)]));
    }
}
