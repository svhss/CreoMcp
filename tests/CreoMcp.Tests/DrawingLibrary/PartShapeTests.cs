using CreoMcp.Core.DrawingLibrary;

namespace CreoMcp.Tests.DrawingLibrary;

public sealed class PartShapeTests
{
    private static RawCylinder Outer(double diameter, double[] axis, double sweep = 360) => new() { Diameter = diameter, Axis = axis, Length = 10, SweepDeg = sweep };

    /// <summary>Made-up parts of every shape class.</summary>
    public static TheoryData<string, RawPart, string> KnownParts => new()
    {
        { "plate", Samples.Plate(), "plate" },
        { "shaft", Samples.Shaft(), "turned" },
        { "angle bracket", Samples.Box(30, 50, 30, 13700), "bracket" },
        { "flanged pin", Samples.Box(32, 50, 32.05, 13600, Outer(16, [0, 1, 0]), Outer(32, [0, 1, 0])), "turned" },
        { "lug bracket", Samples.Box(100, 44, 44, 54000, Outer(33, [0, 0, 1], 180)), "bracket" },
        // A 5 mm plate, cut to the contour of a hook.
        { "flat hook", Samples.Box(45, 24, 5, 1580), "plate" },
        { "cube", Samples.Box(50, 50, 50, 120000), "block" },
        // A sleeve: four flats on the diameter leave four faces.
        { "shaft with flats", Samples.Box(70, 45, 45, 62000, Outer(45, [1, 0, 0], 100)), "turned" },
        // A plate with one big rounded corner is not turned.
        { "rounded plate", Samples.Box(100, 100, 10, 95000, Outer(100, [0, 0, 1], 80)), "plate" },
        { "no volume", Samples.Box(10, 20, 30, 0), "other" },
        { "no box", new RawPart { FileName = "x.prt", Volume = 5 }, "other" },
    };

    [Theory]
    [MemberData(nameof(KnownParts))]
    public void Classify_KnownParts(string name, RawPart part, string expected) => Assert.True(expected == PartShape.Classify(part), $"{name}: {PartShape.Classify(part)}");

    [Fact]
    public void Classify_SheetMetalByItsFeatures()
    {
        var part = Samples.Plate() with { FeatureTypes = new Dictionary<string, int> { ["WALL"] = 2, ["BEND"] = 1 } };
        Assert.Equal(ShapeClass.SheetMetal, PartShape.Classify(part));
    }

    [Fact]
    public void Fingerprint_SortsTheBoxAndLeavesOutDatums()
    {
        var f = PartShape.Fingerprint(Samples.Plate());
        Assert.Equal((60, 40, 8), (f.Longest, f.Middle, f.Shortest));
        Assert.Equal(0.97, f.FillRatio!.Value, 3);
        Assert.Equal(["HOLE", "PROTRUSION"], f.Features.Keys);
        Assert.Equal((2, 0, 0, 1), (f.HoleCount, f.ThreadedHoles, f.BlindHoles, f.HoleDirections));
        Assert.Equal(new HoleSize(6.6, 2), Assert.Single(f.HoleSizes));
    }

    [Fact]
    public void Fingerprint_CountsHoleDirections()
    {
        RawHole down = Samples.Hole(5, [0, 0, 10], [0, 0, 0], blind: true), up = Samples.Hole(5, [9, 0, 0], [9, 0, 10], blind: true),
            throughUp = Samples.Hole(5, [20, 0, 0], [20, 0, 10]), side = Samples.Hole(5, [0, 0, 5], [10, 0, 5], thread: "M6");
        int Count(params RawHole[] h) => PartShape.Fingerprint(Samples.Plate() with { Holes = h }).HoleDirections;
        Assert.Equal(2, Count(down, up));
        // A through hole joins a blind one on the same axis, in any order.
        Assert.Equal(1, Count(throughUp, down));
        Assert.Equal(1, Count(down, throughUp));
        Assert.Equal(2, Count(throughUp, side));
        Assert.Equal(1, PartShape.Fingerprint(Samples.Plate() with { Holes = [side] }).ThreadedHoles);
    }
}
