using CreoMcp.Core.DrawingLibrary;

namespace CreoMcp.Tests.DrawingLibrary;

/// <summary>Parts made of boxes, all of the shape class "bracket" and of nearly the same size.</summary>
public sealed class FormSimilarityTests
{
    private static PartFingerprint Part(params (double[] Min, double[] Max)[] boxes) => Fingerprint(PartFormTests.Boxes(boxes));

    private static PartFingerprint Fingerprint(double[] mesh, params RawHole[] holes)
    {
        var form = PartGrid.Of(mesh)!;
        return PartShape.Fingerprint(new RawPart { FileName = "x.prt", BoxMin = [0, 0, 0], BoxMax = form.Size, Volume = form.Volume, Form = form, Holes = holes });
    }

    // A plate of 90 x 40 x 8 with something on it, 40 high in all.
    private static readonly (double[], double[]) Plate = ([0, 0, 0], [90, 40, 8]);
    private static PartFingerprint LugAtTheEnd => Part(Plate, ([0, 0, 8], [12, 40, 40]));
    private static PartFingerprint PostInTheMiddle => Part(Plate, ([34, 9, 8], [56, 31, 40]));

    [Fact]
    public void Fingerprint_HasTheForm()
    {
        var f = LugAtTheEnd;
        Assert.Equal("bracket", f.Shape);
        Assert.Equal([90, 40, 40], f.Form!.Axes.Select(a => a.Length));
        Assert.True(PartGrid.Has(f.Form.Cells, 0, 8, 15));
        Assert.False(PartGrid.Has(f.Form.Cells, 8, 8, 15));
    }

    [Fact]
    public void Compare_AnLShapeMatchesAnLShapeAndNotAPlateWithAPost()
    {
        var other = Part(([0, 0, 0], [80, 36, 9]), ([0, 0, 9], [10, 36, 38]));
        var l = PartSimilarity.Compare(LugAtTheEnd, other)!;
        Assert.True(l.Distance < 0.1, $"{l.Distance}");
        // Same class, size, proportions and features: only the place of the material differs.
        var post = FormSimilarity.Compare(LugAtTheEnd, PostInTheMiddle)!;
        Assert.True(post.Material > 1.5 * FormSimilarity.Compare(LugAtTheEnd, other)!.Material + 0.1, $"{post.Material}");
        Assert.Contains("similar form", l.Reasons);
    }

    [Fact]
    public void Compare_DirectionInSpaceDoesNotMatter()
    {
        var mesh = PartFormTests.Boxes(Plate, ([0, 0, 8], [12, 40, 40]));
        // Turned: x to y, y to z, z to x. Mirrored: x counted from the other end.
        var turned = mesh.Chunk(3).SelectMany(p => new[] { p[2], p[0], p[1] }).ToArray();
        var mirrored = mesh.Chunk(3).SelectMany(p => new[] { 90 - p[0], p[1], p[2] }).ToArray();
        foreach (var m in new[] { turned, mirrored })
            Assert.Equal(new FormDifference(0, 0, 0, null), Rounded(FormSimilarity.Compare(LugAtTheEnd, Fingerprint(m))!));
    }

    [Fact]
    public void Compare_TakesTheBestPositionWhenTwoSidesAreNearlyEqual()
    {
        // The same L-shape, once a little wider than high and once a little higher than wide.
        var a = Part(([0, 0, 0], [90, 41, 8]), ([0, 0, 8], [12, 41, 40]));
        var b = Part(([0, 0, 0], [90, 40, 8]), ([0, 0, 8], [12, 40, 41]));
        Assert.InRange(FormSimilarity.Compare(a, b)!.Material, 0, 0.05);
    }

    [Fact]
    public void Compare_HolesAlongAnotherSideAndRoundShapes()
    {
        var mesh = PartFormTests.Boxes(Plate, ([0, 0, 8], [12, 40, 40]));
        var down = Fingerprint(mesh, Samples.Hole(6, [50, 20, 0], [50, 20, 8]));
        var across = Fingerprint(mesh, Samples.Hole(6, [50, 0, 4], [50, 40, 4]));
        Assert.Equal(0, FormSimilarity.Compare(down, down)!.HoleAxes);
        Assert.Equal(1, FormSimilarity.Compare(down, across)!.HoleAxes);

        var form = PartGrid.Of(mesh)!;
        var raw = new RawPart { FileName = "x.prt", BoxMin = [0, 0, 0], BoxMax = form.Size, Volume = form.Volume, Form = form };
        var lug = PartShape.Fingerprint(raw with { OuterCylinders = [new RawCylinder { Diameter = 40, Axis = [1, 0, 0], SweepDeg = 180 }] });
        Assert.Equal([1, 0, 0], lug.Form!.Axes.Select(a => a.Round));
        Assert.Equal(1, FormSimilarity.Compare(lug, PartShape.Fingerprint(raw))!.Round);
    }

    [Fact]
    public void Compare_LessThanHalfOfTheMaterialInCommonIsNoMatch()
    {
        // Three thin legs of the same box, once from one corner and once crossing in the middle.
        var corner = Part(([0, 0, 0], [40, 10, 10]), ([0, 10, 0], [10, 40, 10]), ([0, 0, 10], [10, 10, 40]));
        var cross = Part(([0, 15, 15], [40, 25, 25]), ([15, 0, 15], [25, 15, 25]), ([15, 25, 15], [25, 40, 25]), ([15, 15, 0], [25, 25, 15]), ([15, 15, 25], [25, 25, 40]));
        Assert.Equal((corner.Shape, corner.HoleCount), (cross.Shape, cross.HoleCount));
        Assert.True(FormSimilarity.Compare(corner, cross)!.Material > PartSimilarity.MaxMaterialDifference);
        Assert.Null(PartSimilarity.Compare(corner, cross));
        Assert.NotNull(PartSimilarity.Compare(corner, corner));
    }

    [Fact]
    public void Compare_WithoutAFormTheRestCounts()
    {
        var none = LugAtTheEnd with { Form = null };
        Assert.Null(FormSimilarity.Compare(LugAtTheEnd, none));
        var s = PartSimilarity.Compare(LugAtTheEnd, none)!;
        Assert.Equal(0, s.Distance);
        Assert.DoesNotContain("similar form", s.Reasons);
    }

    private static FormDifference Rounded(FormDifference d) => new(Math.Round(d.Material, 3), Math.Round(d.Proportions, 3), Math.Round(d.Round, 3), d.HoleAxes);
}
