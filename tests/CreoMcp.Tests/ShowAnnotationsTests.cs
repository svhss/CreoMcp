using CreoMcp.Core.Drawing;
using CreoMcp.Core.Errors;

namespace CreoMcp.Tests;

/// <summary>The macros of show_model_axes and show_hole_notes, and the check of what Creo made of them.</summary>
public sealed class ShowAnnotationsTests
{
    // The side view of the angle bracket and one of its axes, read live from an A4 sheet.
    private static readonly Box Left = new(117.5, 166.67, 167.5, 250.67);
    private static readonly SheetLine Edge = new(new(117.5, 166.67), new(167.5, 166.67), "CONTINUOUS");
    private static readonly SheetLine Axis = new(new(154.5, 190.67), new(170.5, 190.67), "CENTER");
    private static readonly SheetLine AxisOfMainView = new(new(82.5, 190.67), new(91, 190.67), "CENTER");

    /// <summary>The ribbon button (Annotate:ProCmdDwgShowAllAnnots) was ignored when several drawings were made one after another.</summary>
    [Fact]
    public void Macros_call_the_command_by_name_and_close_the_dialog()
    {
        foreach (var macro in new[] { ShowAnnotations.AxesMacro, ShowAnnotations.NotesMacro })
        {
            Assert.Contains("~ Command `ProCmdDwgShowAllAnnots`;", macro);
            Assert.DoesNotContain("Annotate:ProCmdDwgShowAllAnnots", macro);
            Assert.EndsWith("`psh_cancel`;", macro);
        }
        Assert.Contains("`lay_datum`;~ Activate `show_model_annotations` `psh_sel_all_dtm`", ShowAnnotations.AxesMacro);
        Assert.Contains("`lay_note`;~ Activate `show_model_annotations` `psh_sel_all_note`", ShowAnnotations.NotesMacro);
    }

    [Fact]
    public void New_lines_in_the_view_are_shown_axes()
    {
        Assert.Equal(AxesOutcome.Shown, ShowAnnotations.Judge([Edge], [Edge, Axis], Left, 6));
        // The line type depends on the drawing's settings.
        Assert.Equal(AxesOutcome.Shown, ShowAnnotations.Judge([Edge], [Edge, Axis with { LineType = "PHANTOM" }], Left, 6));
    }

    [Fact]
    public void The_same_sheet_as_before_means_ignored_or_already_there()
    {
        Assert.Equal(AxesOutcome.NotShown, ShowAnnotations.Judge([Edge], [Edge], Left, 6));
        Assert.Equal(AxesOutcome.AlreadyShown, ShowAnnotations.Judge([Edge, Axis], [Edge, Axis], Left, 6));
    }

    [Fact]
    public void Axes_of_another_view_do_not_count()
    {
        // Creo counts an axis as displayed as soon as one view shows it.
        Assert.Equal(AxesOutcome.NotShown, ShowAnnotations.Judge([Edge, AxisOfMainView], [Edge, AxisOfMainView], Left, 4));
        Assert.Equal(AxesOutcome.NotShown, ShowAnnotations.Judge([Edge], [Edge, AxisOfMainView], Left, 4));
    }

    /// <summary>E.g. centerlines from add_center_lines, while the drawing shows no axis at all.</summary>
    [Fact]
    public void Lines_without_a_displayed_axis_do_not_count() =>
        Assert.Equal(AxesOutcome.NotShown, ShowAnnotations.Judge([Edge, Axis], [Edge, Axis], Left, 0));

    [Fact]
    public void Lines_of_the_sheet_come_with_their_type_and_without_those_in_blocks()
    {
        var dxf = string.Join("\r\n",
            "0", "SECTION", "2", "BLOCKS",
            "0", "BLOCK", "2", "SYM", "10", "0", "20", "0", "0", "LINE", "6", "CENTER", "10", "1", "20", "1", "11", "2", "21", "2", "0", "ENDBLK",
            "0", "ENDSEC", "0", "SECTION", "2", "ENTITIES",
            "0", "INSERT", "2", "SYM", "10", "20", "20", "30",
            "0", "LINE", "8", "DEFAULT_1", "62", "7", "6", "CENTER", "10", "154.5", "20", "190.67", "30", "0.0", "11", "170.5", "21", "190.67", "31", "0.0",
            "0", "LINE", "10", "0", "20", "0", "11", "5", "21", "0",
            "0", "ENDSEC", "0", "EOF") + "\r\n";
        Assert.Equal([Axis, new SheetLine(new(0, 0), new(5, 0), null)], SheetScene.Lines(dxf));
    }

    [Fact]
    public void Ignored_macro_is_an_error_that_says_what_to_do()
    {
        var error = ShowAnnotations.Ignored("bracket.drw", "hole notes (M4)", "use show_model_dimensions instead").Error;
        Assert.Equal(ErrorCode.CreoError, error.Code);
        Assert.Contains("no hole notes (M4) in bracket.drw", error.Message);
        Assert.Contains("open dialog", error.Hint);
        Assert.Contains("show_model_dimensions", error.Hint);
    }
}
