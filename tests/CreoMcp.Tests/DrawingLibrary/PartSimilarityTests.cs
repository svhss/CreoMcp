using CreoMcp.Core.DrawingLibrary;

namespace CreoMcp.Tests.DrawingLibrary;

public sealed class PartSimilarityTests
{
    private static PartFingerprint F(RawPart p) => PartShape.Fingerprint(p);

    [Fact]
    public void Weights_AddUpToOne() =>
        Assert.Equal(1, PartSimilarity.MaterialWeight + PartSimilarity.ProportionWeight + PartSimilarity.RoundWeight + PartSimilarity.HoleAxisWeight
                      + PartSimilarity.HoleWeight + PartSimilarity.SizeWeight + PartSimilarity.FeatureWeight, 9);

    [Fact]
    public void Compare_SamePartIsZeroAndOrderDoesNotMatter()
    {
        PartFingerprint a = F(Samples.Plate()), b = F(Samples.Plate(200, 60, 12) with { Holes = [] });
        Assert.Equal(0, PartSimilarity.Compare(a, a)!.Distance);
        Assert.Equal(PartSimilarity.Compare(a, b)!.Distance, PartSimilarity.Compare(b, a)!.Distance);
        Assert.InRange(PartSimilarity.Compare(a, b)!.Distance, 0.01, 1);
    }

    [Fact]
    public void Compare_NothingForAnotherShapeOrWithoutASize()
    {
        Assert.Null(PartSimilarity.Compare(F(Samples.Plate()), F(Samples.Shaft())));
        var none = F(new RawPart { FileName = "x.prt" });
        Assert.Null(PartSimilarity.Compare(none, none));
    }

    [Fact]
    public void Compare_AFlatHookIsFartherThanAPlate()
    {
        // The hook has nearer proportions, but it fills only 29 % of its box.
        var a = F(Samples.Plate());
        var plate = PartSimilarity.Compare(a, F(Samples.Plate(70, 32, 6)))!;
        var hook = PartSimilarity.Compare(a, F(Samples.Plate(45, 24, 5) with { Volume = 1580 }))!;
        Assert.True(plate.Distance < hook.Distance, $"{plate.Distance} {hook.Distance}");
    }

    [Fact]
    public void Compare_AnImportedPartIsNotFartherForItsMissingFeatures()
    {
        var imported = Samples.Plate() with { FeatureTypes = new Dictionary<string, int> { ["IMPORT"] = 1 } };
        var s = PartSimilarity.Compare(F(Samples.Plate()), F(imported))!;
        Assert.Equal(0, s.Distance);
        Assert.DoesNotContain("similar features", s.Reasons);
    }

    [Fact]
    public void Compare_TheCloserPlateWins()
    {
        var a = F(Samples.Plate());
        var near = PartSimilarity.Compare(a, F(Samples.Plate(64, 40, 10)))!;
        var far = PartSimilarity.Compare(a, F(Samples.Plate(900, 60, 5) with { Holes = [] }))!;
        Assert.True(near.Distance < 0.1, $"{near.Distance}");
        Assert.True(far.Distance > PartSimilarity.MaxDistance, $"{far.Distance}");
        Assert.Contains("same number of holes (2)", near.Reasons);
        Assert.Contains("similar proportions", near.Reasons);
    }
}
