using CreoMcp.Core.Drawing;
using CreoMcp.Core.Errors;

namespace CreoMcp.Tests;

/// <summary>The rules of center_drawing_views that need no Creo.</summary>
public sealed class ViewCenteringTests
{
    // Sizes from an A4 portrait sheet read live: frame 5..205 x 5..292, title block up to 60, sheet notes up to 80.
    private static readonly SheetItem[] A4 =
    [
        new("LINE", new Box(5, 5, 5, 292)), new("LINE", new Box(205, 5, 205, 292)),
        new("LINE", new Box(17.8, 5, 205, 5)), new("LINE", new Box(5, 292, 205, 292)),
        new("ACAD_TABLE", new Box(5, 5, 205, 60)),
        new("TEXT", new Box(6.7, 76.7, 27, 80)), new("TEXT", new Box(6.7, 70.5, 68, 74)),
        new("LWPOLYLINE", new Box(76.1, 68.8, 98.6, 75.8)), new("INSERT", new Box(126, 60, 205, 79)),
    ];

    private static string Dxf(params string[] codes) => string.Join("\r\n", codes) + "\r\n";

    private static double[] Corners(Box b) => [Math.Round(b.MinX, 2), Math.Round(b.MinY, 2), Math.Round(b.MaxX, 2), Math.Round(b.MaxY, 2)];

    [Fact]
    public void Scene_resolves_symbols_with_base_point_scale_and_nesting()
    {
        var items = SheetScene.Parse(Dxf(
            "0", "SECTION", "2", "BLOCKS",
            "0", "BLOCK", "2", "INNER", "10", "100", "20", "100", "0", "LINE", "10", "100", "20", "100", "11", "104", "21", "102", "0", "ENDBLK",
            "0", "BLOCK", "2", "SYM", "10", "0", "20", "0", "0", "INSERT", "2", "INNER", "10", "1", "20", "1", "0", "ENDBLK",
            "0", "BLOCK", "2", "*D0", "10", "0", "20", "0", "0", "LINE", "10", "30", "20", "40", "11", "50", "21", "40", "0", "ENDBLK",
            "0", "ENDSEC", "0", "SECTION", "2", "ENTITIES",
            "0", "INSERT", "2", "SYM", "10", "20", "20", "30", "41", "2", "42", "2",
            "0", "DIMENSION", "2", "*D0", "10", "7", "20", "7",
            "0", "HATCH", "10", "0", "20", "0",
            "0", "TEXT", "10", "5", "20", "5", "40", "3",
            "0", "CIRCLE", "10", "60", "20", "60", "40", "5",
            "0", "ENDSEC", "0", "EOF"));
        Assert.Equal(["INSERT", "DIMENSION", "CIRCLE"], items.Select(i => i.Kind)); // the hatch and the empty text draw nothing
        Assert.Equal(new Box(22, 32, 30, 36), items[0].Box);
        Assert.Equal(new Box(30, 40, 50, 40), items[1].Box);
        Assert.Equal([55.0, 55, 65, 65], Corners(items[2].Box));
    }

    [Fact]
    public void Scene_turns_a_symbol()
    {
        var items = SheetScene.Parse(Dxf("0", "SECTION", "2", "BLOCKS", "0", "BLOCK", "2", "S", "10", "0", "20", "0",
            "0", "LINE", "10", "0", "20", "0", "11", "10", "21", "2", "0", "ENDBLK", "0", "ENDSEC",
            "0", "SECTION", "2", "ENTITIES", "0", "INSERT", "2", "S", "10", "50", "20", "50", "50", "90", "0", "ENDSEC"));
        Assert.Equal([48.0, 50, 50, 60], Corners(Assert.Single(items).Box));
    }

    [Fact]
    public void Scene_measures_only_the_drawn_part_of_an_arc()
    {
        // Seen live: the brackets of the general roughness symbol are short arcs of large circles.
        var items = SheetScene.Parse(Dxf("0", "SECTION", "2", "ENTITIES",
            "0", "ARC", "10", "100", "20", "50", "40", "20", "50", "330", "51", "30",
            "0", "TEXT", "10", "10", "20", "20", "40", "5", "41", "0.5", "1", "ABCDE", "0", "ENDSEC"));
        Assert.Equal([117.32, 40, 120, 60], Corners(items[0].Box));
        Assert.Equal([10.0, 20, 20, 25], Corners(items[1].Box));
    }

    [Fact]
    public void Free_area_is_inside_the_frame_and_above_title_block_and_notes()
    {
        var block = new Box(38.6, 82.6, 191.6, 240.5);
        Assert.Equal(new Box(5, 80, 205, 292), ViewCentering.FreeArea(A4, 210, 297, [block]));
        var plan = ViewCentering.Plan(A4, 210, 297, [block]);
        Assert.True(plan.FitsX && plan.FitsY);
        Assert.Equal(-10.1, plan.Shift.X, 2);
        Assert.Equal(24.45, plan.Shift.Y, 2);
    }

    [Fact]
    public void Things_inside_the_block_are_no_obstacles_but_the_title_block_always_is()
    {
        var block = new Box(40, 40, 160, 200); // reaches into the title block
        var items = A4.Concat([new SheetItem("LINE", new Box(60, 150, 120, 150)), new SheetItem("INSERT", new Box(90, 140, 95, 145))]).ToList();
        var area = ViewCentering.FreeArea(items, 210, 297, [block]);
        Assert.Equal(292, area.MaxY);
        Assert.True(area.MinY >= 60);
    }

    [Fact]
    public void A_note_beside_the_views_narrows_the_area_where_the_block_still_fits()
    {
        // Cutting above the note would leave more area, but not enough height for the block.
        var items = A4.Append(new SheetItem("MTEXT", new Box(180, 150, 200, 160))).ToList();
        var area = ViewCentering.FreeArea(items, 210, 297, [new Box(20, 85, 140, 275)]);
        Assert.Equal(new Box(5, 80, 180, 292), area);
    }

    [Fact]
    public void A_block_that_is_too_high_moves_only_sideways()
    {
        var plan = ViewCentering.Plan(A4, 210, 297, [new Box(20, 85, 100, 320)]);
        Assert.False(plan.FitsY);
        Assert.Equal(0, plan.Shift.Y);
        Assert.Equal(45, plan.Shift.X, 2);
    }

    [Fact]
    public void Sheet_notes_between_parts_of_the_block_stay_obstacles()
    {
        // The box around both parts covers the sheet's note, but the note is near neither.
        Box[] parts = [new(20, 90, 60, 150), new(100, 62, 120, 85)];
        Assert.False(ViewCentering.Belongs(parts, new Box(76.1, 68.8, 90, 75.8)));
        Assert.True(ViewCentering.Belongs(parts, new Box(121, 80, 125, 84)));
        Assert.Equal(80, ViewCentering.FreeArea(A4, 210, 297, parts).MinY);
    }

    [Fact]
    public void A_centered_block_does_not_move_again()
    {
        var plan = ViewCentering.Plan(A4, 210, 297, [new Box(55.03, 136, 155.03, 236)]);
        Assert.Equal(new Point2(0, 0), plan.Shift);
    }

    [Fact]
    public void A_sheet_without_a_frame_gets_a_margin()
    {
        Assert.Equal(new Box(10, 10, 410, 287), ViewCentering.FreeArea([], 420, 297, [new Box(100, 100, 200, 200)]));
    }

    [Fact]
    public void Offset_is_checked()
    {
        Assert.Null(ViewCentering.Offset(null, 210, 297));
        Assert.Equal(new Point2(-10, 25), ViewCentering.Offset([-10, 25], 210, 297));
        foreach (var bad in new[] { new double[] { 1 }, [1, 2, 3], [double.NaN, 0], [211, 0], [0, -298] })
            Assert.Equal(ErrorCode.InvalidArgument, Assert.Throws<CreoException>(() => ViewCentering.Offset(bad, 210, 297)).Error.Code);
    }
}
