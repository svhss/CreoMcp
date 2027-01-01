using CreoMcp.Core.DrawingLibrary;
using CreoMcp.Core.Errors;
using CreoMcp.Library;

namespace CreoMcp.Tests.DrawingLibrary;

public sealed class DrawingExamplesTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "creomcp-examples-" + Guid.NewGuid().ToString("N"));
    private string Db => Path.Combine(_dir, "drawings.db");

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    private LibraryStore Store(params RawDrawing[] drawings)
    {
        var s = LibraryStore.OpenForWriting(Db);
        foreach (var d in drawings) s.SaveDone(Samples.Source($@"C:\in\customer\{d.FileName}", d.FileName), d);
        return s;
    }

    private static RawDrawing Plate(string name, double length = 60)
    {
        var d = Samples.PlateDrawing(name, Samples.Plate(length, file: name + ".prt"));
        return d with
        {
            Notes = [.. d.Notes, new RawNote { Id = 8, RawText = "General:  \n⌖\t  0.2 ", Position = [7, 40] }, new RawNote { Id = 9, RawText = "Laser cut", View = "top" }],
            Symbols = [new RawSymbol { Id = 1, Definition = "LOGO" }, new RawSymbol { Id = 2, Definition = "SURFACE_FINISH", View = "front" }],
        };
    }

    [Fact]
    public void Find_SummaryTellsWhatTheDrawingLooksLike()
    {
        using var s = Store(Plate("a"));
        var r = DrawingExamples.Find(s, Samples.Plate(60), 5);
        Assert.Equal(("plate.prt", new LibraryCounts(1, 1)), (r.Model, r.Library));
        Assert.Equal(["2x ⌀6.6"], r.Part.Holes);

        var m = Assert.Single(r.Matches);
        Assert.Equal(("a.drw", "good"), (m.Drawing, m.Quality));
        Assert.InRange(m.Similarity, 0.9, 1);
        Assert.Equal(new SheetSummary(1, "A4 portrait", "A4_FORMAT.frm", "1:1"), Assert.Single(m.Sheets));
        Assert.Equal([("main", "largest_face", "hidden_line", 1), ("projected_below", "middle_face", "no_hidden", null)],
            m.Views.Select(v => (v.Role, v.LooksAt!, v.Style!, v.HoleNotes)));
        Assert.Equal(new Dictionary<string, int> { ["hole_position"] = 1, ["overall_size"] = 1 }, m.Views[0].Dimensions);
        Assert.Equal("hole_notes", m.Holes!.Annotation);
        Assert.Equal(["Ø6.6 - THRU\n(2x)"], m.Holes.NoteExamples);
        Assert.Equal(1, m.Views[1].Symbols!["SURFACE_FINISH"]);
        Assert.Equal(["LOGO"], m.SheetSymbols!);
        Assert.Equal(["General: \n⌖ 0.2"], m.SheetNotes!);
        Assert.Equal(["Laser cut"], m.ViewNotes!);
        // One drawing is no pattern.
        Assert.Null(r.CommonPattern);
        Assert.Null(r.Message);
        Assert.Null(r.Warnings);
    }

    [Fact]
    public void Find_LeavesOutSheetsWithoutDimensionsAndHoleNotes()
    {
        using var s = Store(Plate("a"), Plate("bought", 61) with { Dimensions = [], Notes = [] }, Plate("notes", 62) with { Dimensions = [] });
        Assert.Equal(["a.drw", "notes.drw"], DrawingExamples.Find(s, Samples.Plate(), 5).Matches.Select(m => m.Drawing).Order());
    }

    [Fact]
    public void Find_TellsWhenHolesArePlacedWithOrdinateDimensions()
    {
        RawDrawing Ordinate(RawDrawing d) => d with { Dimensions = [.. d.Dimensions, .. new[] { 88.0, 120 }.Select((x, i) =>
            Samples.Linear("oadd" + i, x - 70, "top", 0, [70, 180], [x, 200], [x, 170]) with { Ordinate = true })] };
        using var s = Store(Ordinate(Plate("a")), Ordinate(Plate("b", 61)), Plate("c", 62));
        var r = DrawingExamples.Find(s, Samples.Plate(), 5);
        Assert.Contains("2 of 3 give most hole positions as ordinate dimensions from a common zero", r.CommonPattern!);
        Assert.Contains(DrawingExamples.Get(s, r.Matches.Single(m => m.Drawing == "a.drw").Id).Dimensions, x => x is { Type: "ordinate", Source: "drawing", Purpose: "hole_position" });
    }

    [Fact]
    public void Find_CommonPatternCountsWhatMostDo()
    {
        var other = Plate("c", 62) with { Views = [Samples.Top], Dimensions = [], Symbols = [] };
        using var s = Store(Plate("a"), Plate("b", 61), other);
        var p = DrawingExamples.Find(s, Samples.Plate(), 5).CommonPattern!;
        Assert.Contains("2 of 3 use 2 views", p);
        Assert.Contains("3 of 3 are on A4 portrait", p);
        Assert.Contains("3 of 3 have a main view that looks at the largest face", p);
        Assert.Contains("2 of 3 have a view below that looks at the middle face", p);
        Assert.Contains("3 of 3 show hidden lines in the main view only", p);
        Assert.Contains("3 of 3 give the holes with hole notes", p);
        Assert.Contains("2 of 2 with hole positions have most hole positions in the main view", p);
        Assert.Contains("2 of 3 have the symbol SURFACE_FINISH in a view", p);
        Assert.Contains("3 of 3 have the note \"Laser cut\" in a view", p);
        Assert.DoesNotContain(p, x => x.Contains("LOGO") || x.Contains("General"));
        Assert.DoesNotContain(p, x => x.StartsWith('1'));
    }

    private static void AddNewest(LibraryStore s, RawDrawing d) =>
        s.SaveDone(Samples.Source($@"Y:\in\{d.FileName}", d.FileName) with { Quality = DrawingQuality.NewestStandard }, d);

    /// <summary>The user wants the newest drawings to have priority.</summary>
    [Fact]
    public void Find_TheNewestStandardComesFirst()
    {
        using var s = Store(Plate("old1"), Plate("old2", 61), Plate("old3", 62));
        AddNewest(s, Plate("new1", 70) with { Views = [Samples.Top] });
        var r = DrawingExamples.Find(s, Samples.Plate(), 3);
        Assert.Equal(["new1.drw", "old1.drw", "old2.drw"], r.Matches.Select(m => m.Drawing));
        Assert.True(r.Matches[0].Similarity < r.Matches[1].Similarity);
        Assert.Contains("2 of 3 use 2 views", r.CommonPattern!);
        Assert.Null(r.NewestStandardPattern);

        // With two of them, the older ones do not count any more.
        AddNewest(s, Plate("new2", 71) with { Views = [Samples.Top] });
        r = DrawingExamples.Find(s, Samples.Plate(), 5);
        Assert.Equal(["new1.drw", "new2.drw", "old1.drw", "old2.drw", "old3.drw"], r.Matches.Select(m => m.Drawing));
        Assert.Contains("2 of 2 use 1 view", r.CommonPattern!);
        Assert.Contains("2 of 2 use 1 view", r.NewestStandardPattern!);
    }

    [Fact]
    public void Find_TheNewestStandardCountsWithoutASimilarPart()
    {
        var part = Samples.Plate() with { Holes = [] };
        using var s = Store();
        AddNewest(s, Plate("a", 900));
        AddNewest(s, Plate("b", 950));
        var r = DrawingExamples.Find(s, part, 5);
        Assert.Empty(r.Matches);
        Assert.Contains("2 of 2 give the holes with hole notes", r.NewestStandardPattern!);
        Assert.Contains("Follow newest_standard_pattern", r.Message);
        // Its own drawing is not its example, and a removed one does not count.
        s.SetRemoved([@"Y:\in\a.drw"]);
        Assert.Null(DrawingExamples.Find(s, part, 5).NewestStandardPattern);
    }

    [Fact]
    public void Find_NothingCloseGivesAMessageAndNoWeakMatches()
    {
        using var s = Store(Plate("a"));
        var r = DrawingExamples.Find(s, Samples.Shaft(), 5);
        Assert.Empty(r.Matches);
        Assert.Contains("0 of 1 drawings", r.Message);
        Assert.Contains("Work without examples", r.Message);
    }

    [Fact]
    public void Find_TheSameDrawingInTwoFoldersCountsOnce()
    {
        using var s = Store(Plate("a"), Plate("b", 61));
        s.SaveDone(Samples.Source(@"C:\in\copy\a.drw", "x"), Plate("a"));
        // Another part with the same drawing name is a match of its own.
        s.SaveDone(Samples.Source(@"C:\in\old\b.drw", "y"), Plate("b", 70));
        Assert.Equal(["a.drw", "b.drw", "b.drw"], DrawingExamples.Find(s, Samples.Plate(), 5).Matches.Select(m => m.Drawing));
    }

    [Fact]
    public void Find_Refusals()
    {
        using var s = Store();
        ErrorCode Code(Action a) => Assert.Throws<CreoException>(a).Error.Code;
        Assert.Equal(ErrorCode.InvalidArgument, Code(() => DrawingExamples.Find(s, Samples.Plate(), 0)));
        Assert.Equal(ErrorCode.InvalidArgument, Code(() => DrawingExamples.Find(s, Samples.Plate(), 11)));
        Assert.Equal(ErrorCode.InvalidArgument, Code(() => DrawingExamples.Find(s, new RawPart { FileName = "empty.prt" }, 5)));
        Assert.Equal(ErrorCode.InvalidArgument, Code(() => DrawingExamples.Get(s, 99)));
        var id = s.SaveNotRead(Samples.Source(@"C:\in\broken.drw"), DrawingStatus.Failed, "x");
        Assert.Equal(ErrorCode.InvalidArgument, Code(() => DrawingExamples.Get(s, id)));
    }

    [Fact]
    public void Get_HasEveryDimensionAndNoFolderName()
    {
        var cell = new RawNote { Id = 10, RawText = "A1", Text = "A1", InTable = true };
        var raw = Plate("a");
        using var s = Store(raw with { Notes = [.. raw.Notes, cell], Views = [Samples.Top, Samples.Front with { Box = [70, -500, 130, 154] }] });
        var d = DrawingExamples.Get(s, 1);
        Assert.Equal([("60", "overall_size", "top"), ("32 ±0.1", "hole_position", "top"), ("8", "overall_size", "front")], d.Dimensions.Select(x => (x.Text, x.Purpose, x.View!)));
        Assert.Equal(("below", 10d), (d.Dimensions[0].Side!, d.Dimensions[0].Distance!.Value));
        Assert.Equal(["hole_note", "general_note", "general_note"], d.Notes.Select(n => n.Kind));
        Assert.Equal(["A1"], d.TableCells!);
        Assert.Equal("1:1", d.Views[0].Scale);
        Assert.Equal([70, 146, 130, 154], d.Views[1].Box);
        Assert.DoesNotContain("customer", System.Text.Json.JsonSerializer.Serialize(d));
    }

    [Fact]
    public void DimensionText_AsOnTheSheet()
    {
        static RawDimension D(double v, string type = "linear") => new() { Symbol = "d1", Value = v, Type = type };
        Assert.Equal("⌀12 H7", DrawingExamples.DimensionText(D(12, "diameter") with { DiameterSign = true, Fit = "H7" }));
        Assert.Equal("M6 (4x)", DrawingExamples.DimensionText(D(6, "diameter") with { DiameterSign = true, Prefix = "M", Suffix = "\n(4x)" }));
        Assert.Equal("R3", DrawingExamples.DimensionText(D(3, "radial")));
        Assert.Equal("45°", DrawingExamples.DimensionText(D(45, "angular")));
        Assert.Equal("⌀42 -0.1/-0.2", DrawingExamples.DimensionText(D(42) with { DiameterSign = true, UpperDeviation = -0.1, LowerDeviation = -0.2 }));
        Assert.Equal("25 +0.1/0", DrawingExamples.DimensionText(D(25) with { UpperDeviation = 0.1, LowerDeviation = 0 }));
    }

    [Theory]
    [InlineData(210, 297, "A4 portrait")]
    [InlineData(420, 297, "A3 landscape")]
    [InlineData(300, 200, "300 x 200 mm")]
    public void PaperSize(double w, double h, string expected) => Assert.Equal(expected, DrawingExamples.PaperSize(w, h));

    [Theory]
    [InlineData(2, "2:1")]
    [InlineData(1, "1:1")]
    [InlineData(0.5, "1:2")]
    [InlineData(0.4, "1:2.5")]
    public void ScaleText(double scale, string expected) => Assert.Equal(expected, DrawingExamples.ScaleText(scale));
}
