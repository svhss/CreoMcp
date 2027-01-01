using CreoMcp.Core.DrawingLibrary;

namespace CreoMcp.Tests.DrawingLibrary;

public sealed class DrawingRulesTests
{
    private static RawDimension Dim(string type, double value, string? owner = null, string? suffix = null, bool sign = false) =>
        new() { Symbol = "d1", Value = value, Type = type, FeatureType = owner, Suffix = suffix, DiameterSign = sign };

    [Theory]
    // Plate in the top view: holes at sheet x = 88 and 120, y = 200; outline 70..128 x 180..220.
    [InlineData(60, 0, 70, 180, 130, 180, "overall_size")]
    [InlineData(40, 90, 130, 180, 130, 220, "overall_size")]
    [InlineData(32, 0, 88, 200, 120, 200, "hole_position")]
    [InlineData(18, 180, 70, 180, 88, 200, "hole_position")]
    [InlineData(20, 90, 70, 180, 88, 200, "hole_position")]
    [InlineData(10, 0, 70, 180, 80, 180, "other")]
    public void Purpose_LinearInTheTopView(double value, double angle, double x1, double y1, double x2, double y2, string expected) =>
        Assert.Equal(expected, DimensionPurposes.Purpose(Samples.Linear("d1", value, "top", angle, [x1, y1], [x2, y2], [0, 0]), Samples.Top, Samples.Plate()));

    [Theory]
    // From the hole at 88: 32 to the other hole, 42 to the edge (the zero is not what it gives). From the edge at 70: the whole length.
    [InlineData(32, 88, 120, "hole_position")]
    [InlineData(42, 88, 130, "other")]
    [InlineData(60, 70, 130, "overall_size")]
    [InlineData(0, 88, 88, "ordinate_zero")]
    public void Purpose_OrdinateIsAboutThePointMeasuredTo(double value, double zero, double to, string expected) =>
        Assert.Equal(expected, DimensionPurposes.Purpose(Samples.Linear("oadd1", value, "top", 0, [zero, 200], [to, 200], [0, 0]) with { Ordinate = true }, Samples.Top, Samples.Plate()));

    [Theory]
    [InlineData("d12", "model")]
    [InlineData("ad12", "drawing")]
    [InlineData("add0", "drawing")]
    [InlineData("oadd2", "drawing")]
    [InlineData("odd1", "drawing")]
    public void Derive_SourceFromTheSymbol(string symbol, string source) =>
        Assert.Equal(source, DimensionPurposes.Derive(Dim("linear", 5) with { Symbol = symbol }, null, Samples.Plate()).Source);

    [Fact]
    public void Purpose_DepthOfABlindHoleSeenFromTheSide()
    {
        var part = Samples.Plate() with { Holes = [Samples.Hole(5, [0, -2, 0], [0, 4, 0], blind: true)] };
        // Front view: y = 0 of the part is at 150 on the sheet, so the hole goes from 148 to 154.
        var depth = Samples.Linear("d3", 6, "front", 90, [100, 148], [100, 154], [0, 0]);
        Assert.Equal(DimensionPurpose.HoleDepth, DimensionPurposes.Purpose(depth, Samples.Front, part));
        Assert.Equal(DimensionPurpose.OverallSize, DimensionPurposes.Purpose(depth with { Value = 8, From = [130, 146], To = [130, 154] }, Samples.Front, part));
    }

    /// <summary>A second part on the drawing, e.g. the folded one beside its flat pattern: the known geometry is not its own.</summary>
    [Fact]
    public void Purpose_OfAnotherPartNeverComesFromTheGeometry()
    {
        var length = Samples.Linear("d1", 60, "top", 0, [100, 200], [160, 200], [0, 0]);
        string Of(RawDimension d) => DimensionPurposes.Purpose(d with { Model = "folded.prt" }, Samples.Top, Samples.Plate());
        Assert.Equal(DimensionPurpose.Other, Of(length));
        Assert.Equal(DimensionPurpose.Other, Of(Dim("diameter", Samples.Plate().Holes[0].Diameter)));
        Assert.Equal(DimensionPurpose.HoleDiameter, Of(Dim("diameter", 5) with { FeatureType = "HOLE" }));
        Assert.Equal(DimensionPurpose.Radius, Of(Dim("radial", 5)));
        // Drawings of one part are stored as before.
        Assert.DoesNotContain("model", System.Text.Json.JsonSerializer.Serialize(length), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Purpose_ByTypeOwnerAndValue()
    {
        string Of(RawDimension d, RawPart? part = null) => DimensionPurposes.Purpose(d, null, part ?? Samples.Plate());
        Assert.Equal("angle", Of(Dim("angular", 90)));
        Assert.Equal("radius", Of(Dim("radial", 10)));
        Assert.Equal("chamfer", Of(Dim("linear", 1, "CHAMFER")));
        Assert.Equal("chamfer", Of(Dim("linear", 3, "PROTRUSION", "x45°")));
        Assert.Equal("other", Of(Dim("linear", 3, "PROTRUSION", "(4x)")));
        Assert.Equal("hole_diameter", Of(Dim("diameter", 6.6)));
        // Creo gives a drawing dimension with a diameter sign the type linear.
        Assert.Equal("hole_diameter", Of(Dim("linear", 6.6, sign: true)));
        Assert.Equal("other", Of(Dim("diameter", 33)));
        Assert.Equal("overall_size", Of(Dim("diameter", 12), Samples.Shaft()));
        Assert.Equal("overall_size", Of(Dim("linear", 150), Samples.Shaft()));
        Assert.Equal("hole_depth", Of(Dim("linear", 13, "HOLE"), Samples.Shaft()));
        Assert.Equal("other", Of(Dim("linear", 9, "HOLE"), Samples.Shaft()));
        var pin = Samples.Shaft() with { OuterCylinders = [.. Samples.Shaft().OuterCylinders, new RawCylinder { Diameter = 8, Axis = [0, 1, 0] }] };
        Assert.Equal("outer_diameter", Of(Dim("diameter", 8), pin));
        // A bore and a shaft of one diameter: not sure.
        Assert.Equal("other", Of(Dim("diameter", 8), pin with { Holes = [Samples.Hole(8, [0, 0, 0], [0, 5, 0])] }));
    }

    [Fact]
    public void Purpose_ThePrefixMIsTheThreadNotTheDrill()
    {
        var shaft = Samples.Shaft(); // M5 drilled 4.2
        string Of(double value) => DimensionPurposes.Purpose(Dim("linear", value) with { Prefix = "M" }, null, shaft);
        Assert.Equal("hole_diameter", Of(5));
        Assert.Equal("other", Of(4.2));
        Assert.Equal("hole_diameter", DimensionPurposes.Purpose(Dim("linear", 8) with { Prefix = "M" }, null,
            Samples.Plate() with { Holes = [Samples.Hole(7, [0, 0, 0], [0, 5, 0], thread: "M8x1")] }));
    }

    [Theory]
    // Top view: 70..128, 180..220. Front view: 70..128, 146..154.
    [InlineData(140, 210, true, "top")]
    [InlineData(140, 210, false, null)]
    [InlineData(140, 167, true, null)] // between the two views
    [InlineData(200, 210, true, null)] // far from both
    public void Derive_ANoteWithoutAKnownTargetGetsTheViewBesideIt(double x, double y, bool leader, string? view)
    {
        var note = new RawNote { Id = 1, RawText = "&Note_0:FID_118", HasLeader = leader, Position = [x, y] };
        Assert.Equal(view, Assert.Single(DrawingRules.Derive(Samples.PlateDrawing() with { Notes = [note] }).Notes).View);
    }

    [Theory]
    [InlineData(100, 170, "below", 10)]
    [InlineData(100, 230, "above", 10)]
    [InlineData(60, 200, "left", 10)]
    [InlineData(135, 200, "right", 5)]
    [InlineData(100, 200, "inside", 0)]
    public void Derive_SideAndDistanceFromTheView(double x, double y, string side, double distance)
    {
        var d = DimensionPurposes.Derive(Dim("linear", 5) with { View = "top", Position = [x, y] }, Samples.Top, Samples.Plate());
        Assert.Equal((side, distance), (d.Side, d.Distance));
    }

    [Theory]
    // Raw texts seen on real drawings.
    [InlineData("&Note_0:FID_118\\n(4x)", false, "hole_note", 118)]
    [InlineData("&G1", false, "geometric_tolerance", null)]
    [InlineData("&DG0", false, "datum_tag", null)]
    [InlineData("&xsec_name\\n&xsec_name_2", false, "view_label", null)]
    [InlineData("&view_name(&det_scale)", false, "view_label", null)]
    [InlineData("C-C", false, "view_label", null)]
    [InlineData("A-B", false, "general_note", null)]
    [InlineData("DIN76-B", false, "general_note", null)]
    [InlineData("&rpt.qty", true, "table_cell", null)]
    [InlineData("Megjegyzés:", false, "general_note", null)]
    [InlineData("&VENDOR", false, "general_note", null)]
    public void Note_KindFromTheRawText(string raw, bool inTable, string kind, int? feature)
    {
        var n = DrawingRules.Note(new RawNote { Id = 1, RawText = raw, InTable = inTable });
        Assert.Equal((kind, feature), (n.Kind, n.FeatureId));
    }

    [Fact]
    public void Derive_AnOutlineLargerThanThePartDoesNotCount()
    {
        // As on a real drawing: the front view's outline reaches far below its 8 mm.
        var front = Samples.Front with { Box = [70, -500, 130, 154] };
        var d = DrawingRules.Derive(Samples.PlateDrawing() with
        {
            Views = [front, Samples.Top], Dimensions = [Samples.Linear("d1", 60, "front", 0, [70, 146], [130, 146], [100, 136])],
        });
        Assert.Equal([ViewRole.ProjectedBelow, ViewRole.Main], d.Views.Select(v => v.Role));
        Assert.Equal(("below", 10), (d.Dimensions[0].Side, d.Dimensions[0].Distance));
    }

    [Fact]
    public void Derive_LabelsOfAHoleChart()
    {
        RawNote N(int id, string text, bool cell) => new() { Id = id, RawText = text, Text = text, InTable = cell };
        var d = DrawingRules.Derive(Samples.PlateDrawing() with { Notes = [N(1, "A1", true), N(2, "HOLE", true), N(3, "A1", false), N(4, "HOLE", false), N(5, "B1", false)] });
        Assert.Equal(["table_cell", "table_cell", "hole_chart_label", "general_note", "general_note"], d.Notes.Select(n => n.Kind));
    }

    [Fact]
    public void Derive_AWholeDrawing()
    {
        var d = DrawingRules.Derive(Samples.PlateDrawing());
        Assert.Equal(DrawingRules.Version, d.RulesVersion);
        Assert.Equal([("d1", "overall_size", "model"), ("ad5", "hole_position", "drawing"), ("d2", "overall_size", "model")], d.Dimensions.Select(x => (x.Symbol, x.Purpose, x.Source)));
        Assert.Equal([ViewRole.Main, ViewRole.ProjectedBelow], d.Views.Select(v => v.Role));
        Assert.Equal(NoteKind.HoleNote, Assert.Single(d.Notes).Kind);
    }
}
