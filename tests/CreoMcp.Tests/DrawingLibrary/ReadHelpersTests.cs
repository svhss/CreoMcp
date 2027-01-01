using CreoMcp.Core.Drawing;
using CreoMcp.Core.DrawingLibrary;
using CreoMcp.Core.Dto;

namespace CreoMcp.Tests.DrawingLibrary;

public sealed class ReadHelpersTests
{
    [Theory]
    // Texts as Creo stores them: special signs stand between control characters 1 and 2.
    [InlineData("{0:\u0001n\u0002}{1:@D}{2: (4x)}\n", true, null, "(4x)")]
    [InlineData("{0:@D}", false, null, null)]
    [InlineData("{0:M}{1:@D}{2: (2x)}", false, "M", "(2x)")]
    [InlineData("{0:SW}{1:@D}", false, "SW", null)]
    [InlineData("{0:\u0001o\u0002}{1:@D}", false, "□", null)]
    [InlineData("{0:@D}{1:x45\u0001$\u0002}", false, null, "x45°")]
    [InlineData("{0:\u0001n\u0002M}{1:@D}", true, "M", null)]
    [InlineData("@O typed text", false, null, null)]
    public void DimensionText_SignPrefixAndSuffix(string line, bool sign, string? prefix, string? suffix) =>
        Assert.Equal((sign, prefix, suffix), DimensionText.Parse([line]));

    [Fact]
    public void DimensionText_ASecondLineBelongsToTheSuffix() =>
        Assert.Equal((false, null, "x45°\n(2x)"), DimensionText.Parse(["{0:@D}{1:x45\u0001$\u0002}", "{0:(2x)}"]));

    [Theory]
    [InlineData("M5 ↧12.0", "M5")]
    [InlineData("M3↧8.0", "M3")]
    [InlineData("M8x1 ↧12", "M8x1")]
    [InlineData("M8 - THRU", "M8")]
    [InlineData("4x M6", "M6")]
    [InlineData("⌀6.0 H7 ↧18.0", null)]
    [InlineData("METRIC_SIZE[.1]xTHREAD_LENGTH[.1]", null)]
    [InlineData(null, null)]
    public void HoleThread_TheThreadANoteStartsWith(string? note, string? thread) => Assert.Equal(thread, HoleThread.Of(note));

    private static HoleRef Hole(double diameter, double[] start, double[] end, int group = 1)
    {
        double[] d = [end[0] - start[0], end[1] - start[1], end[2] - start[2]];
        var length = Math.Sqrt(d.Sum(x => x * x));
        return new HoleRef { AxisGroup = group, Diameter = diameter, Steps = [diameter], Start = start, End = end, Direction = [.. d.Select(x => x / length)], Length = length, Surfaces = [], FeatureIds = [] };
    }

    /// <summary>A flat bottom or a drill tip across the hole, from z1 to z2.</summary>
    private static FaceBox Across(double radius, double z1, double z2) => new([-radius, -radius, Math.Min(z1, z2)], [radius, radius, Math.Max(z1, z2)]);

    [Fact]
    public void HoleEnds_ADrillTipOrAFlatBottomClosesTheHole()
    {
        var hole = Hole(5, [0, 0, 0], [0, 0, 10]);
        // The top face of the part ends at the hole too, but it is larger than the hole.
        var top = new FaceBox([-20, -20, 10], [20, 20, 10]);
        var tip = HoleEnds.ToRaw(hole, [hole], [top, Across(2.5, 0, -1.4)], "M6");
        Assert.True(tip.Blind);
        Assert.Equal([0, 0, 1], tip.Opening);
        Assert.Equal("M6", tip.Thread);
        Assert.True(HoleEnds.ToRaw(hole, [hole], [top, Across(2.5, 0, 0)], null).Blind);

        var other = HoleEnds.ToRaw(hole, [hole], [Across(2.5, 10, 11.4)], null);
        Assert.True(other.Blind);
        Assert.Equal([0, 0, -1], other.Opening);

        Assert.False(HoleEnds.ToRaw(hole, [hole], [top], null).Blind);
    }

    [Fact]
    public void HoleEnds_AConeToASmallerHoleIsNoBottom()
    {
        var wide = Hole(8, [0, 0, 0], [0, 0, 10]);
        var narrow = Hole(3, [0, 0, -12], [0, 0, -2]);
        Assert.False(HoleEnds.ToRaw(wide, [wide, narrow], [Across(4, 0, -2)], null).Blind);
        // The same cone, and a hole on another axis.
        Assert.True(HoleEnds.ToRaw(wide, [wide, narrow with { AxisGroup = 2 }], [Across(4, 0, -2)], null).Blind);
    }

    [Theory]
    [InlineData("C-C", true)]
    [InlineData("#0,1", true)]
    [InlineData("\u0001n\u000210", true)]
    [InlineData("&scale", false)]
    [InlineData("@[\u0001j\u0002@]@[\u0001n\u00020.2@]", false)]
    [InlineData("N/mm@+2@#", false)]
    public void NoteMarkup_CalloutsAndFormattingAreNotShownAsStored(string raw, bool plain) => Assert.Equal(plain, NoteMarkup.IsPlain(raw));

    [Theory]
    [InlineData("DIN-&format", "{0:DIN-}{1:&format}")]
    [InlineData("&NAME:D\n ", "{0:&NAME:D}\n", "{2: }")]
    [InlineData("a {b} c", "{0:a {b}}{1: c}")]
    [InlineData("&H_NEMESITES N/mm@+2@#", "{0:&H_NEMESITES}{1: N/mm}{2:@+2@#}")]
    [InlineData("#0,1", "#0,1")]
    [InlineData("")]
    public void CellText_IsTheTextWithoutItsItemNumbers(string expected, params string[] lines) => Assert.Equal(expected, CellText.Of(lines));

    [Fact]
    public void HoleEnds_AnObliqueHoleIsNotKnown() =>
        Assert.Null(HoleEnds.ToRaw(Hole(5, [0, 0, 0], [7, 0, 7]), [], [], null).Blind);

    [Fact]
    public void FaceBox_AroundAllFaces()
    {
        var box = FaceBox.Around([new([0, 0, 0], [5, 5, 0]), new([-1, 2, 0], [3, 8, 4])]);
        Assert.Equal([-1, 0, 0], box!.Min);
        Assert.Equal([5, 8, 4], box.Max);
        Assert.Null(FaceBox.Around([]));
    }

    [Theory]
    [InlineData(0, 90, 90)]
    [InlineData(0, 180, 0)]
    [InlineData(0, -45, 135)]
    [InlineData(0, 179.9999, 0)]
    [InlineData(1, 0, 45)] // aligned: the direction of its two points
    public void LinearGeometry_AngleFrom0ToUnder180(int kind, double angle, double expected)
    {
        var g = LinearGeometry.Of(new DxfDimension(kind, angle, 10, null, null, new Point2(1, 1), new Point2(4, 4), null));
        Assert.Equal(expected, g!.Angle, 3);
        Assert.Equal((new Point2(1, 1), new Point2(4, 4)), (g.From, g.To));
    }

    [Fact]
    public void LinearGeometry_OrdinateDimensionsAsCreoWritesThem()
    {
        // Group 70: 6 = ordinate, bit 64 = measures in X. The zero has no group 42.
        static string Entity(int flags, string? measure, double x, double y) =>
            $"0\nDIMENSION\n70\n{flags}\n10\n35.8\n20\n172.5\n11\n1\n21\n2\n13\n{x}\n23\n{y}\n14\n0\n24\n0\n" + (measure is null ? "" : $"42\n{measure}\n");
        var d = DxfDimensions.Parse(FormattableString.Invariant($"{Entity(230, "105.0", 141, 175)}{Entity(166, "81.0", 133, 253)}{Entity(230, null, 36, 172)}0\nEOF\n"));
        Assert.Equal([(6, 105.0), (6, 81.0), (6, 0.0)], d.Select(x => (x.Kind, x.Measure)));
        Assert.Equal([new LinearGeometry(0, new(35.8, 172.5), new(141, 175), true), new LinearGeometry(90, new(35.8, 172.5), new(133, 253), true)], d.Take(2).Select(x => LinearGeometry.Of(x)!));
    }

    [Fact]
    public void LinearGeometry_OnlyForLinearDimensionsWithBothPoints()
    {
        Assert.Null(LinearGeometry.Of(null));
        Assert.Null(LinearGeometry.Of(new DxfDimension(4, 0, 10, null, null, new Point2(1, 1), new Point2(4, 4), null)));
        Assert.Null(LinearGeometry.Of(new DxfDimension(0, 0, 10, null, null, new Point2(1, 1), null, null)));
    }
}
