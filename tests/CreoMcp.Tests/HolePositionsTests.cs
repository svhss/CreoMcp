using CreoMcp.Core.Drawing;
using CreoMcp.Core.Errors;

namespace CreoMcp.Tests;

public sealed class HolePositionsTests
{
    // The user's block (sgu0015) seen from below at 2:1: two D6 holes 18 apart, an M6 between them, all on the middle line.
    private static readonly Box View = new(58.5, 260, 122.5, 284);
    private static readonly SheetHole[] Holes = [new("D6", new(108.5, 272), 2), new("D6", new(72.5, 272), 1), new("M6", new(90.5, 272), 3)];
    private static readonly ReferenceEdge[] Edges = [new(true, 58.5, 10, "left edge"), new(false, 260, 11, "bottom edge")];
    private static readonly Box Main = new(58.5, 150, 122.5, 240);

    private static List<(bool Horizontal, string From, string To, double Size)> Plan(IReadOnlyList<SheetHole> holes, IReadOnlyList<ReferenceEdge> edges, params MeasuredPair[] existing)
        => HolePositions.Plan(View, holes, edges, existing, [Main], 210, 297).Select(d => (d.Horizontal, d.From, d.To, Math.Abs(d.A - d.B) / 2)).ToList();

    [Fact]
    public void EveryHoleGetsAPositionOnce()
    {
        var plan = Plan(Holes, Edges);
        Assert.Equal(4, plan.Count);
        Assert.Contains((true, "left edge", "D6", 7.0), plan);
        Assert.Contains((true, "D6", "D6", 18.0), plan);
        Assert.Contains((true, "left edge", "M6", 16.0), plan);
        // All holes are on one line: one vertical dimension is enough.
        Assert.Contains((false, "left edge".Replace("left", "bottom"), "D6", 6.0), plan);
    }

    [Fact]
    public void ShownSpacingsAreNotRepeated()
    {
        var plan = Plan(Holes, Edges, new MeasuredPair(true, 108.5, 72.5, new(90, 288)));
        Assert.DoesNotContain(plan, d => d.From == "D6");
        Assert.Contains((true, "left edge", "D6", 7.0), plan);
        // The same value in the other direction is another dimension.
        Assert.Equal(3, plan.Count);
        Assert.Equal(3, Plan(Holes, Edges, new MeasuredPair(true, 108.5, 72.5, new(90, 288)), new MeasuredPair(true, 0, 12, new(5, 5))).Count);
        // The far hole is given from the edge: the spacing then gives the near one.
        Assert.DoesNotContain(Plan(Holes, Edges, new(true, 58.5, 108.5, new(90, 288)), new(true, 72.5, 108.5, new(90, 295))), d => d.To == "D6" && d.Horizontal);
    }

    [Fact]
    public void FromTheRightEdge_StartsWithTheNearestHole()
    {
        var plan = Plan(Holes, [new(true, 122.5, 10, "right edge")]);
        Assert.Equal([(true, "right edge", "D6", 7.0), (true, "D6", "D6", 18.0), (true, "right edge", "M6", 16.0)], plan.OrderBy(p => p.To).ThenByDescending(p => p.From));
        Assert.Empty(Plan(Holes, []));
    }

    [Fact]
    public void RowsAreOutsideTheViewWithRoomForEachKind()
    {
        // Another view close above, so the rows go below.
        var plan = HolePositions.Plan(Main, [new("a", new(70, 200), 1), new("a", new(100, 200), 2), new("b", new(80, 200), 3)], [new(true, 58.5, 9, "left edge")], [], [View], 210, 297);
        Assert.All(plan, d => Assert.True(d.Text.Y < Main.MinY));
        Assert.Equal(2, plan.Select(d => d.Text.Y).Distinct().Count());
        Assert.Single(plan.Where(d => d.To == "a").Select(d => d.Text.Y).Distinct());
        // The shorter row is next to the view.
        Assert.True(plan.First(d => d.To == "b").Text.Y > plan.First(d => d.To == "a").Text.Y);
        // A dimension that is there already keeps its row.
        var beside = HolePositions.Plan(Main, [new("b", new(80, 200), 3)], [new(true, 58.5, 9, "left edge")], [new(true, 58.5, 122.5, new(90, 140))], [View], 210, 297);
        Assert.Equal(133, Assert.Single(beside).Text.Y);
    }

    [Fact]
    public void SidesAreChecked()
    {
        Assert.Equal(("left", "bottom"), HolePositions.ParseSides(null, ""));
        Assert.Equal(("right", "top"), HolePositions.ParseSides("Right", "TOP"));
        Assert.Throws<CreoException>(() => HolePositions.ParseSides("top", null));
    }
}
