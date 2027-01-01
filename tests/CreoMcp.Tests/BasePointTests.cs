using CreoMcp.Core.Drawing;

namespace CreoMcp.Tests;

/// <summary>One base point for a part, at 1:1 and with the view's corner at 0, 0.</summary>
public sealed class BasePointTests
{
    private static readonly Box Main = new(0, 0, 60, 24);
    private static readonly Point2 At = new(30, 34);
    private static readonly ReferenceEdge Left = new(true, 0, 100, "left edge");
    private static readonly ReferenceEdge Right = new(true, 60, 101, "right edge");
    private static readonly ReferenceEdge Bottom = new(false, 0, 102, "bottom edge");

    private static ShownLinear H(string symbol, double a, double b, string? keep = null) => new(symbol, Math.Abs(a - b), true, a, b, At, keep);
    private static AttachPoint Hole(double at, int key) => new(true, at, key, "hole center", true);
    private static AttachPoint Edge(double at, int key) => new(true, at, key, "edge", false);

    private static BasePlan Plan(SheetHole[] holes, ReferenceEdge edge, ShownLinear[] shown, params AttachPoint[] attach)
        => BasePoint.Plan(Main, holes, [edge], shown, attach, [], 210, 297);

    private static IEnumerable<(string From, string To, double Size)> Added(BasePlan p) => p.Add.Select(d => (d.From, d.To, Math.Round(Math.Abs(d.A - d.B), 3)));

    [Fact]
    public void A_dimension_from_the_opposite_side_is_replaced()
    {
        // 60 overall, 12 from the left, 7.5 from the right to the second hole and 20 back to the first.
        SheetHole[] holes = [new("D5", new(32.5, 12), 1), new("D5", new(52.5, 12), 2)];
        var plan = Plan(holes, Left, [H("d8", 0, 60), H("d18", 0, 12), H("d22", 52.5, 60), H("d23", 32.5, 52.5)], Hole(12, 3), Hole(32.5, 1), Hole(52.5, 2));
        Assert.Equal(["d22"], plan.Replace.Select(d => d.Symbol));
        // The spacing stays, so one new dimension is enough.
        Assert.Equal([("left edge", "D5", 32.5)], Added(plan));
        Assert.Empty(plan.Kept);
        Assert.True(plan.Add[0].ToHole);
    }

    [Fact]
    public void From_the_other_corner_the_other_ones_are_replaced()
    {
        SheetHole[] holes = [new("D5", new(32.5, 12), 1), new("D5", new(52.5, 12), 2)];
        var plan = Plan(holes, Right, [H("d8", 0, 60), H("d18", 0, 12), H("d22", 52.5, 60), H("d23", 32.5, 52.5)], Hole(12, 3));
        Assert.Equal(["d18"], plan.Replace.Select(d => d.Symbol));
        Assert.Equal([("right edge", "hole center", 48)], Added(plan));
    }

    [Fact]
    public void Loose_sizes_are_tied_to_the_base_point()
    {
        // A step 36 long that starts 2 from the edge: the model gives only the 36.
        var plan = Plan([], Left, [H("d12", 2, 38)], Edge(2, 5), Edge(38, 6));
        Assert.Empty(plan.Replace);
        Assert.Equal([("left edge", "edge", 2)], Added(plan));
        Assert.False(plan.Add[0].ToHole);
        // Nothing to attach to (a diameter seen from the side): left alone.
        Assert.Empty(Plan([], Left, [H("d19", 2, 20)]).Add);
    }

    [Fact]
    public void Two_steps_from_the_opposite_side_each_start_at_the_base_point()
    {
        var plan = Plan([], Left, [H("d1", 60, 40), H("d2", 60, 50)], Edge(40, 5), Edge(50, 6));
        Assert.Equal(2, plan.Replace.Count);
        Assert.Equal([40, 50], Added(plan).Select(x => x.Size).Order());
        Assert.All(plan.Add, d => Assert.Equal("left edge", d.From));
        Assert.Equal(2, plan.Add.Select(d => d.Text.Y).Distinct().Count());
    }

    [Fact]
    public void Some_dimensions_stay_and_say_why()
    {
        // Own tolerance; the end of a drilled hole; the middle.
        var plan = Plan([new("D8", new(30, 12), 1)], Left, [H("d1", 60, 40, "it has its own tolerance"), H("d2", 60, 43), H("d3", 60, 30)], Edge(40, 5));
        Assert.Empty(plan.Replace);
        Assert.Empty(plan.Add);
        Assert.Equal(["d1", "d2"], plan.Kept.Select(k => k.Dimension.Symbol));
        Assert.Contains("depth", plan.Kept[1].Reason);
    }

    [Fact]
    public void Small_differences_of_the_drawn_ends_do_not_matter()
    {
        var plan = Plan([new("D5", new(32.5, 12), 1)], Left, [H("d1", 0.03, 59.96), H("d2", 0.04, 32.46)]);
        Assert.Empty(plan.Add);
        Assert.Empty(plan.Replace);
    }

    [Fact]
    public void Directions_are_separate()
    {
        SheetHole[] holes = [new("D5", new(32.5, 6), 1)];
        var plan = BasePoint.Plan(Main, holes, [Left, Bottom], [new("d1", 18, false, 24, 6, At)], [], [], 210, 297);
        Assert.Equal(["d1"], plan.Replace.Select(d => d.Symbol));
        Assert.Equal([(true, 32.5), (false, 6.0)], plan.Add.Select(d => (d.Horizontal, Math.Abs(d.A - d.B))));
        // Without a straight edge at the base point the direction is left alone.
        Assert.Empty(BasePoint.Plan(Main, holes, [Left], [new("d1", 18, false, 24, 6, At)], [], [], 210, 297).Replace);
    }

    [Fact]
    public void Every_view_starts_at_the_same_corner_of_the_part()
    {
        var box = new Box(0, 0, 10, 10);
        // Main: x right, y up. Below it the front: x right, z up. From behind: x to the left, y up.
        ViewProjection main = new("main_view", box, [1, 0, 0, 0], [0, 1, 0, 0]), front = new("top_2", box, [1, 0, 0, 0], [0, 0, 1, 0]),
            back = new("back_3", box, [-1, 0, 0, 0], [0, 1, 0, 0]), below = new("top_4", box, [1, 0, 0, 0], [0, -1, 0, 0]);
        var sides = BasePoint.Sides([main, front, back, below], null, null);
        Assert.Equal(("left", "bottom"), sides["main_view"]);
        Assert.Equal(("left", "bottom"), sides["top_2"]);
        Assert.Equal(("right", "bottom"), sides["back_3"]);
        Assert.Equal(("left", "top"), sides["top_4"]);

        sides = BasePoint.Sides([main, front, back, below], "right", "top");
        Assert.Equal(("right", "top"), sides["main_view"]);
        Assert.Equal(("right", "bottom"), sides["top_2"]);
        Assert.Equal(("left", "top"), sides["back_3"]);
        Assert.Equal(("right", "bottom"), sides["top_4"]);
    }
}
