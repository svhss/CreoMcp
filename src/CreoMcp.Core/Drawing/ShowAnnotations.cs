using CreoMcp.Core.Errors;

namespace CreoMcp.Core.Drawing;

/// <summary>What happened to the axes of one view after the Show Model Annotations macro ran.</summary>
public enum AxesOutcome { Shown, AlreadyShown, NotShown }

/// <summary>
/// Creo's Show Model Annotations dialog as a macro, and the check of what it did. A macro
/// reports nothing back, so show_model_axes and show_hole_notes only report what they find in the drawing afterwards.
/// </summary>
public static class ShowAnnotations
{
    /// <summary>The Datums tab, select all.</summary>
    public static string AxesMacro { get; } = Macro("lay_datum", "psh_sel_all_dtm");

    /// <summary>The Notes tab, select all.</summary>
    public static string NotesMacro { get; } = Macro("lay_note", "psh_sel_all_note");

    /// <summary>
    /// Dialog and button names come from a Creo 12.4 trail file: not a documented interface, check them after a Creo update.
    /// The command is called by its name, not by its ribbon button: when several drawings were made one after another,
    /// Creo skipped the button without a word. The last Cancel closes the dialog when OK is
    /// disabled (nothing to show), so that no dialog stays open.
    /// </summary>
    private static string Macro(string tab, string selectAll) =>
        "~ Activate `main_dlg_cur` `page_Annotate_control_btn` 1;" +
        "~ Command `ProCmdDwgShowAllAnnots`;" +
        $"~ Select `show_model_annotations` `tab_dtl_types` 1 `{tab}`;" +
        $"~ Activate `show_model_annotations` `{selectAll}`;" +
        "~ Activate `show_model_annotations` `psh_ok`;" +
        "~ Activate `show_model_annotations` `psh_cancel`;";

    /// <summary>Compares the lines on the sheet before and after the macro.</summary>
    /// <param name="view">The view's box on the sheet in mm.</param>
    /// <param name="displayedAxes">How many of the asked axes Creo counts as displayed anywhere in the drawing.</param>
    public static AxesOutcome Judge(IReadOnlyList<SheetLine> before, IReadOnlyList<SheetLine> after, Box view, int displayedAxes)
    {
        if (displayedAxes == 0) return AxesOutcome.NotShown;
        const double margin = 3; // an axis line sticks out of its view, its middle hardly does
        var inView = after.Where(l => view.Contains(l.Middle, margin)).ToList();
        var old = before.ToHashSet();
        // Any line type: a drawing's settings can give axes another one than CENTER.
        if (inView.Any(l => !old.Contains(l))) return AxesOutcome.Shown;
        return inView.Any(l => l.LineType?.StartsWith("CENTER", StringComparison.OrdinalIgnoreCase) == true) ? AxesOutcome.AlreadyShown : AxesOutcome.NotShown;
    }

    /// <summary>The error for a macro that changed nothing.</summary>
    /// <param name="what">What should be there now, e.g. "axes" or "hole notes".</param>
    /// <param name="otherTool">What to use when Creo cannot show it at all.</param>
    public static CreoException Ignored(string drawing, string what, string otherTool) =>
        new(ErrorCode.CreoError,
            $"Creo showed no {what} in {drawing}: its Show Model Annotations command ran without an effect (checked in the drawing afterwards).",
            $"Ask the user to look for an open dialog or an unfinished command in Creo, then call the tool again for {drawing}. If it fails again, {otherTool}.");
}
