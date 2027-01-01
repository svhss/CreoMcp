using CreoMcp.Core.Drawing;

namespace CreoMcp.Tests;

public sealed class HoleNotesTests
{
    private static readonly Box Box = new(0, 0, 10, 10);
    // Scale 2: the front view looks along Z, the side view along X, the iso view along no axis.
    private static readonly ViewProjection Front = new("front", Box, [2, 0, 0, 50], [0, 2, 0, 100]);
    private static readonly ViewProjection Side = new("side", Box, [0, 0, 2, 50], [0, 2, 0, 100]);
    private static readonly ViewProjection Iso = new("iso", Box, [1.4142, 0, -1.4142, 50], [-0.8165, 1.633, -0.8165, 100]);

    private static HoleAxis Through(double x, double y, double z) => new(new Vec3(x, y, z), false);
    private static HoleAxis Blind(double x, double y, double z) => new(new Vec3(x, y, z), true);

    [Fact]
    public void ChooseView_TakesTheFirstViewWhereTheHoleIsACircle()
    {
        Assert.Equal(new HoleView("side", true), HoleNotes.ChooseView(Through(-1, 0, 1e-17), [Front, Side]));
        Assert.Equal(new HoleView("front", true), HoleNotes.ChooseView(Through(0, 0, 5), [Iso, Front, Side]));
    }

    [Fact]
    public void ChooseView_WithoutACircleTakesAViewAlongTheAxis()
    {
        Assert.Equal(new HoleView("front", false), HoleNotes.ChooseView(Through(0, 1, 0), [Iso, Front, Side]));
        Assert.Equal("iso", HoleNotes.ChooseView(Through(1, 2, 3), [Iso, Front])!.View);
        Assert.Equal(new HoleView("front", false), HoleNotes.ChooseView(null, [Front, Side]));
        Assert.Null(HoleNotes.ChooseView(Through(1, 0, 0), []));
    }

    // First angle, main view looking along -Z: the view below it looks from above, the one above it from below.
    private static readonly ViewProjection FromAbove = new("top_2", Box, [2, 0, 0, 50], [0, 0, -2, 40]);
    private static readonly ViewProjection FromBelow = new("bottom_2", Box, [2, 0, 0, 50], [0, 0, 2, 160]);

    [Fact]
    public void ChooseView_ACounterboredThroughHoleGoesWhereTheCounterboreIs()
    {
        // 5.5 through, 10 x 6 counterbore from above. The view from below comes first on the sheet.
        var bore = new HoleSurface(2.75, new Vec3(0, 1, 0), new(-2.75, 0, -2.75), new(2.75, 34, 2.75));
        var wide = new HoleSurface(5, new Vec3(0, 1, 0), new(-5, 34, -5), new(5, 40, 5));
        var axis = HoleNotes.AxisOf([bore, wide])!;
        Assert.True(axis.Stepped);
        Assert.Equal(new HoleView("top_2", true), HoleNotes.ChooseView(axis, [Front, FromBelow, FromAbove]));
        // No view from above: the one from below, marked so that the tool can say that the counterbore is behind.
        Assert.Equal(new HoleView("bottom_2", true, Narrow: true), HoleNotes.ChooseView(axis, [Front, FromBelow]));
        Assert.False(HoleNotes.AxisOf([bore])!.Stepped);
    }

    [Fact]
    public void ChooseView_ABlindHoleGoesWhereItIsOpen()
    {
        Assert.Equal(new Vec3(0, 1, 0), FromAbove.TowardViewer);
        Assert.Equal(new HoleView("bottom_2", true), HoleNotes.ChooseView(Blind(0, -1, 0), [Front, FromAbove, FromBelow]));
        Assert.Equal(new HoleView("top_2", true), HoleNotes.ChooseView(Blind(0, 1, 0), [Front, FromAbove, FromBelow]));
        Assert.Equal(new HoleView("top_2", true, true), HoleNotes.ChooseView(Blind(0, -1, 0), [Front, FromAbove]));
        Assert.Equal(new HoleView("top_2", true), HoleNotes.ChooseView(Through(0, -1, 0), [Front, FromAbove]));
    }

    [Fact]
    public void InvisibleIn_FromTheClosedEndOrFromTheSide()
    {
        // A through hole along Y: a circle from above and from below, only hidden lines from the front.
        Assert.False(Through(0, 1, 0).InvisibleIn(FromAbove));
        Assert.False(Through(0, 1, 0).InvisibleIn(FromBelow));
        Assert.True(Through(0, 1, 0).InvisibleIn(Front));
        // A blind one only where it is open; an isometric view shows its opening too.
        Assert.False(Blind(0, 1, 0).InvisibleIn(FromAbove));
        Assert.True(Blind(0, 1, 0).InvisibleIn(FromBelow));
        Assert.False(Blind(0, 1, 0).InvisibleIn(Iso));
    }

    [Fact]
    public void AxisOf_FindsTheOpenEndAndTheBottom()
    {
        // As read live: a hole of 18 mm from the face y = 0, and its drill tip.
        var hole = new HoleSurface(3, new Vec3(0, -1, 0), new Vec3(-3, 0, 6), new Vec3(3, 18, 9));
        var tip = new HoleSurface(0, null, new Vec3(-3, 18, 6), new Vec3(3, 19.8, 9));
        Assert.Equal(new HoleAxis(new Vec3(0, -1, 0), true), HoleNotes.AxisOf([tip, hole]));
        Assert.False(HoleNotes.AxisOf([hole])!.Blind);
        // A countersink at the open end does not make a through hole blind; a flat bottom does.
        var sink = new HoleSurface(0, null, new Vec3(-5, -2, 4), new Vec3(5, 0, 14));
        Assert.False(HoleNotes.AxisOf([hole, sink])!.Blind);
        Assert.True(HoleNotes.AxisOf([hole, new HoleSurface(0, null, new Vec3(-3, 18, 6), new Vec3(3, 18, 12))])!.Blind);
        Assert.Null(HoleNotes.AxisOf([tip]));
    }

    [Fact]
    public void AxisOf_CountsTheHolesOfOneFeature()
    {
        // One hole feature on two points, 6.6 through with an 11 x 7 counterbore, each cylinder in two halves.
        static IEnumerable<HoleSurface> Hole(double z)
        {
            Vec3 along = new(1, 0, 0);
            foreach (var (r, from, to) in new[] { (3.3, 0.0, 33.0), (5.5, 33.0, 40.0) })
            {
                yield return new HoleSurface(r, along, new(from, -r, z - r), new(to, r, z), new(from, 0, z));
                yield return new HoleSurface(r, along, new(from, -r, z), new(to, r, z + r), new(to, 0, z));
            }
        }
        Assert.Equal(new HoleAxis(new Vec3(1, 0, 0), false, true, 2), HoleNotes.AxisOf([.. Hole(-10), .. Hole(10)]));
        Assert.Equal(1, HoleNotes.AxisOf([.. Hole(10)])!.Count);
        // Through two walls: two cylinders on one line are one hole.
        Assert.Equal(1, HoleNotes.AxisOf([
            new HoleSurface(3, new(0, 1, 0), new(-3, 0, -3), new(3, 5, 3), new(0, 0, 0)),
            new HoleSurface(3, new(0, 1, 0), new(-3, 20, -3), new(3, 25, 3), new(0, 20, 0))])!.Count);
    }

    [Theory]
    [InlineData("⌀6.6 - THRU; ⌴⌀11.0↧7.0", 2, "(2x)")]
    [InlineData("M8x1.25 6H", 12, "(12x)")]
    [InlineData("⌀6.6 - THRU; ⌵⌀12.0 x90.000°", 2, "(2x)")]
    [InlineData("M8 - THRU", 1, null)]
    [InlineData("4x M5-10-tief", 4, null)]
    [InlineData("M6 - THRU / (4x)", 4, null)]
    [InlineData("2 x ⌀6.6", 2, null)]
    public void CountLine_OnlyForMoreHolesAndNotTwice(string note, int count, string? expected) => Assert.Equal(expected, HoleNotes.CountLine(note, count));

    [Theory]
    [InlineData("M6↧12.0", true)]
    [InlineData("M6↧12.0\n(2x)", true)]
    [InlineData("M6↧12.05", false)]
    [InlineData("M6↧12.0 (2x)", false)]
    [InlineData("(2x)", false)]
    public void IsNoteOf_AlsoWithLinesUnderIt(string shown, bool expected) => Assert.Equal(expected, HoleNotes.IsNoteOf(shown, "M6↧12.0"));

    [Theory]
    [InlineData("&Note_1:FID_416", 416)]
    [InlineData("&Note_1:FID_416\n(2x)", 416)]
    [InlineData("M8 - THRU", null)]
    [InlineData("See &Note_1:FID_416", null)]
    public void FeatureOf_ReadsTheCallout(string raw, int? expected) => Assert.Equal(expected, HoleNotes.FeatureOf(raw));

    [Theory]
    [InlineData("⌀6.0 H7 ↧18.0", 6, "diameter", true)]
    [InlineData("⌀6.0 H7 ↧18.0", 18, "linear", true)]
    [InlineData("⌀6.0 H7 ↧18.0", 7, "linear", false)]
    [InlineData("M6↧12.0", 6, "diameter", true)]
    [InlineData("M6↧12.0", 12, "linear", true)]
    [InlineData("M6↧12.0", 15, "linear", false)]
    [InlineData("M6↧12.0", 5, "diameter", false)]
    [InlineData("M8x1.25 6H", 8, "diameter", true)]
    [InlineData("M8x1.25 6H", 6, "linear", false)]
    [InlineData("4x M5-10-tief", 4, "linear", false)]
    [InlineData("4x M5-10-tief", 10, "linear", true)]
    [InlineData("M6↧12.0", 12, "angular", false)]
    public void Repeats_OnlyWhatTheNoteSays(string note, double value, string type, bool expected)
        => Assert.Equal(expected, HoleNotes.Repeats(note, value, type, [(value, type), (99, "linear")]));

    [Fact]
    public void Repeats_NotWhenTwoLengthsHaveTheSameValue()
        => Assert.False(HoleNotes.Repeats("M6↧12.0", 12, "linear", [(12, "linear"), (12, "linear")]));

    [Fact]
    public void ProjectedView_IsAlignedWithItsParent()
    {
        var parent = new ViewProjection("main_view", new Box(60, 150, 124, 240), [2, 0, 0, 90], [0, 2, 0, 150]);
        Vec3 lo = new(-16, 0, -6), hi = new(16, 45, 6);
        Assert.Equal(new Box(60, 260, 124, 284), ProjectedView.Place(parent, lo, hi, ViewSide.Above, 20));
        Assert.Equal(new Box(60, 111, 124, 135), ProjectedView.Place(parent, lo, hi, ViewSide.Below, 15));
        Assert.Equal(new Box(139, 150, 163, 240), ProjectedView.Place(parent, lo, hi, ViewSide.Right, 15));
        Assert.Equal(new Box(21, 150, 45, 240), ProjectedView.Place(parent, lo, hi, ViewSide.Left, 15));
        Assert.Throws<CreoMcp.Core.Errors.CreoException>(() => ProjectedView.Place(parent, lo, hi, ViewSide.Left, -1));
        Assert.Throws<CreoMcp.Core.Errors.CreoException>(() => ProjectedView.ParseSide("behind"));
    }

    [Theory]
    [InlineData("\u0001n\u00026.0 H7 \u0001x\u000218.0", "⌀6.0 H7 ↧18.0")]
    [InlineData("M6\u0001x\u000212.0", "M6↧12.0")]
    [InlineData("M4-durch", "M4-durch")]
    [InlineData("4x \u0001n", "4x n")]
    public void PlainText_ReplacesCreosSymbols(string raw, string expected) => Assert.Equal(expected, HoleNotes.PlainText(raw));
}
