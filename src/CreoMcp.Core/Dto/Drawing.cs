using CreoMcp.Core.Drawing;
namespace CreoMcp.Core.Dto;

/// <summary>Result of new_drawing_from_template. Sheet positions are in sheet units (normally mm) from the sheet's lower-left corner.</summary>
public sealed record NewDrawingResult
{
    /// <summary>The new drawing (not saved yet).</summary>
    public required ModelSummary Model { get; init; }
    /// <summary>The part or assembly shown in the drawing.</summary>
    public required string DrawingModel { get; init; }
    public required string Template { get; init; }
    /// <summary>Format (frame and title block) the template put on sheet 1, e.g. a4_format.frm. Null when none.</summary>
    public string? Format { get; init; }
    public DrawingSheet? Sheet { get; init; }
    /// <summary>Drawing scale as a factor (0.5) and as text ("1:2"). Null when no views were placed.</summary>
    public double? Scale { get; init; }
    public string? ScaleText { get; init; }
    public required IReadOnlyList<DrawingViewInfo> Views { get; init; }
    /// <summary>The call that removes the drawing again (close_model with discard_changes).</summary>
    public UndoCall? Undo { get; init; }
    public IReadOnlyList<string>? Warnings { get; init; }
}

public sealed record DrawingSheet
{
    public required double Width { get; init; }
    public required double Height { get; init; }
    /// <summary>Length unit of the sheet, e.g. "mm".</summary>
    public string? Unit { get; init; }
    /// <summary>portrait or landscape.</summary>
    public string? Orientation { get; init; }
}

public sealed record DrawingViewInfo
{
    /// <summary>Creo's view name, e.g. main_view, left_2, top_2.</summary>
    public required string Name { get; init; }
    /// <summary>front (general view), side (projection beside it), below (projection under it), or template.</summary>
    public required string Role { get; init; }
    /// <summary>Center of the view's outline on the sheet.</summary>
    public double[]? Center { get; init; }
    /// <summary>Width and height of the view's outline on the sheet.</summary>
    public double[]? Size { get; init; }
    public double? Scale { get; init; }
}

/// <summary>A field of the title block: a parameter callout (&amp;NAME) in the sheet format's notes.</summary>
public sealed record TitleBlockField
{
    /// <summary>Parameter name as the format writes it, e.g. DESCRIPTION.</summary>
    public required string Field { get; init; }
    /// <summary>model (the drawn part or assembly has it), system (Creo fills it, e.g. scale), or missing.</summary>
    public required string Source { get; init; }
    /// <summary>The value when Source is model.</summary>
    public string? Value { get; init; }
    /// <summary>True when the sheet shows a value; false when it still shows "&amp;NAME".</summary>
    public bool Filled { get; init; }
}

/// <summary>A note this server added to a drawing.</summary>
public sealed record DrawingNoteInfo
{
    public required int Id { get; init; }
    public required string Text { get; init; }
    /// <summary>Where the note was placed: sheet units from the lower-left corner (start of the first line).</summary>
    public double[]? Position { get; init; }
}

/// <summary>A model dimension shown in a drawing view.</summary>
public sealed record DrawingDimensionInfo
{
    /// <summary>The model's dimension symbol, e.g. d20. Use it with move_drawing_dimension.</summary>
    public required string Symbol { get; init; }
    public required double Value { get; init; }
    /// <summary>linear, radial, diameter or angular.</summary>
    public required string Type { get; init; }
    public string? View { get; init; }
    /// <summary>Position of the dimension text on the sheet (sheet units from the lower-left corner).</summary>
    public double[]? Position { get; init; }
    /// <summary>show_hole_notes only: the hole's note already gives this diameter or depth.</summary>
    public bool? InNote { get; init; }
}

public sealed record SkippedDimension
{
    public required string Symbol { get; init; }
    public double? Value { get; init; }
    public required string Reason { get; init; }
}

/// <summary>Result of list_drawing_annotations.</summary>
public sealed record DrawingAnnotations
{
    public required string Model { get; init; }
    public string? DrawingModel { get; init; }
    public required IReadOnlyList<TitleBlockField> TitleBlock { get; init; }
    /// <summary>Notes added by this server (since it started).</summary>
    public required IReadOnlyList<DrawingNoteInfo> Notes { get; init; }
    /// <summary>Other notes on sheet 1 (the format's texts and notes made in Creo).</summary>
    public int OtherNoteCount { get; init; }
    public required IReadOnlyList<DrawingDimensionInfo> Dimensions { get; init; }
    public IReadOnlyList<string>? Warnings { get; init; }
}

public sealed record DrawingNoteResult
{
    public required string Model { get; init; }
    public required DrawingNoteInfo Note { get; init; }
    public UndoCall? Undo { get; init; }
    public IReadOnlyList<string>? Warnings { get; init; }
}

public sealed record RemoveNoteResult
{
    public required string Model { get; init; }
    /// <summary>Ids of the notes that are gone now.</summary>
    public required IReadOnlyList<int> NoteIds { get; init; }
}

/// <summary>A dimension that add_hole_position_dimensions made.</summary>
public sealed record HolePositionInfo
{
    /// <summary>Creo's symbol, e.g. ad66. Works with the move and hide dimension tools.</summary>
    public required string Symbol { get; init; }
    public required double Value { get; init; }
    public string? View { get; init; }
    /// <summary>horizontal or vertical on the sheet.</summary>
    public required string Direction { get; init; }
    /// <summary>The part's edge, or the hole before it (by its note).</summary>
    public required string From { get; init; }
    public required string To { get; init; }
    public double[]? Position { get; init; }
}

public sealed record HolePositionsResult
{
    public required string Model { get; init; }
    public required IReadOnlyList<HolePositionInfo> Added { get; init; }
    public UndoCall? Undo { get; init; }
    public IReadOnlyList<DimensionCollision>? Collisions { get; init; }
    public IReadOnlyList<string>? Warnings { get; init; }
}

/// <summary>The side of a view where the part's base point is.</summary>
public sealed record BaseSide
{
    public required string View { get; init; }
    /// <summary>left or right.</summary>
    public required string X { get; init; }
    /// <summary>bottom or top.</summary>
    public required string Y { get; init; }
}

public sealed record BaseDimensionsResult
{
    public required string Model { get; init; }
    /// <summary>The same corner of the part in every view.</summary>
    public required IReadOnlyList<BaseSide> Base { get; init; }
    public required IReadOnlyList<HolePositionInfo> Added { get; init; }
    /// <summary>Dimensions from the opposite side that left the drawing.</summary>
    public required IReadOnlyList<DrawingDimensionInfo> Replaced { get; init; }
    /// <summary>Calls that take the change back, in this order.</summary>
    public IReadOnlyList<UndoCall>? Undo { get; init; }
    public IReadOnlyList<DimensionCollision>? Collisions { get; init; }
    public IReadOnlyList<string>? Warnings { get; init; }
}

/// <summary>A dimension that dimension_chamfers made.</summary>
public sealed record ChamferDimensionInfo
{
    public required string Symbol { get; init; }
    public required double Value { get; init; }
    /// <summary>As it reads on the sheet, e.g. "1x45° (2x)".</summary>
    public required string Text { get; init; }
    public required int Count { get; init; }
    public string? View { get; init; }
    public double[]? Position { get; init; }
}

public sealed record ChamferDimensionsResult
{
    public required string Model { get; init; }
    public required IReadOnlyList<ChamferDimensionInfo> Added { get; init; }
    /// <summary>The model's own dimensions of these chamfers; they left the drawing.</summary>
    public required IReadOnlyList<DrawingDimensionInfo> Replaced { get; init; }
    /// <summary>Calls that take the change back, in this order.</summary>
    public IReadOnlyList<UndoCall>? Undo { get; init; }
    public IReadOnlyList<DimensionCollision>? Collisions { get; init; }
    public IReadOnlyList<string>? Warnings { get; init; }
}

public sealed record MoveNoteResult
{
    public required string Model { get; init; }
    public required DrawingNoteInfo Note { get; init; }
    public UndoCall? Undo { get; init; }
    public IReadOnlyList<string>? Warnings { get; init; }
}

public sealed record AddViewResult
{
    public required string Model { get; init; }
    public required DrawingViewDetails View { get; init; }
    public UndoCall? Undo { get; init; }
    public IReadOnlyList<string>? Warnings { get; init; }
}

/// <summary>A view that center_drawing_views moved: its center before and after, sheet units.</summary>
public sealed record MovedView
{
    public required string View { get; init; }
    public required double[] From { get; init; }
    public required double[] To { get; init; }
}

/// <summary>Result of center_drawing_views. Boxes are [min x, min y, max x, max y] in sheet units.</summary>
public sealed record CenterViewsResult
{
    public required string Model { get; init; }
    /// <summary>How far everything moved, [dx, dy]; [0, 0] when it was already centered.</summary>
    public required double[] Shift { get; init; }
    public required IReadOnlyList<MovedView> Views { get; init; }
    /// <summary>Free notes that moved along (notes with a leader follow their view by themselves).</summary>
    public required IReadOnlyList<DrawingNoteInfo> Notes { get; init; }
    /// <summary>The views with their dimensions and notes, after the move.</summary>
    public required double[] Block { get; init; }
    /// <summary>The free area of the sheet; null when an offset was given.</summary>
    public double[]? FreeArea { get; init; }
    /// <summary>center_drawing_views with the opposite offset.</summary>
    public UndoCall? Undo { get; init; }
    public IReadOnlyList<string>? Warnings { get; init; }
}

/// <summary>A hole note that show_hole_notes added to a view.</summary>
public sealed record HoleNoteInfo
{
    public required int NoteId { get; init; }
    public required string Text { get; init; }
    public required string View { get; init; }
    /// <summary>Lower-left corner of the first line, sheet units from the lower-left corner of the sheet.</summary>
    public double[]? Position { get; init; }
}

public sealed record ShowHoleNotesResult
{
    public required string Model { get; init; }
    public required IReadOnlyList<HoleNoteInfo> Shown { get; init; }
    /// <summary>Hole notes that were in the drawing before (their view is not known).</summary>
    public IReadOnlyList<DrawingNoteInfo>? AlreadyShown { get; init; }
    /// <summary>Dimensions of the same holes that the drawing shows too; in_note marks those a note repeats.</summary>
    public required IReadOnlyList<DrawingDimensionInfo> HoleDimensions { get; init; }
    public UndoCall? Undo { get; init; }
    public IReadOnlyList<string>? Warnings { get; init; }
}

public sealed record ShowDimensionsResult
{
    public required string Model { get; init; }
    public required IReadOnlyList<DrawingDimensionInfo> Shown { get; init; }
    public required IReadOnlyList<SkippedDimension> Skipped { get; init; }
    public IReadOnlyList<string>? Warnings { get; init; }
    /// <summary>Dimension texts that touch another text, another dimension's line or a view (from Creo's drawn geometry).</summary>
    public IReadOnlyList<DimensionCollision>? Collisions { get; init; }
}

public sealed record MoveDimensionResult
{
    public required string Model { get; init; }
    public required DrawingDimensionInfo Dimension { get; init; }
    /// <summary>move_drawing_dimension back to the old position.</summary>
    public UndoCall? Undo { get; init; }
    /// <summary>Dimension texts that touch another text, another dimension's line or a view (from Creo's drawn geometry).</summary>
    public IReadOnlyList<DimensionCollision>? Collisions { get; init; }
}

/// <summary>One move of move_drawing_dimensions.</summary>
public sealed record DimensionPositionInput
{
    public required string Dimension { get; init; }
    public required double[] Position { get; init; }
}

public sealed record ArrangedDimension
{
    public required string Symbol { get; init; }
    public double[]? From { get; init; }
    public double[]? To { get; init; }
    /// <summary>Where it went, e.g. "below top_2, row 1".</summary>
    public string? Placement { get; init; }
}

/// <summary>Result of arrange_drawing_dimensions, cleanup_drawing_dimensions and move_drawing_dimensions.</summary>
public sealed record ArrangeDimensionsResult
{
    public required string Model { get; init; }
    public required IReadOnlyList<ArrangedDimension> Moved { get; init; }
    /// <summary>Dimensions not moved, with the reason.</summary>
    public required IReadOnlyList<SkippedDimension> Left { get; init; }
    /// <summary>move_drawing_dimensions back to the old positions.</summary>
    public UndoCall? Undo { get; init; }
    public IReadOnlyList<string>? Warnings { get; init; }
    /// <summary>Dimension texts that touch another text, another dimension's line or a view (from Creo's drawn geometry).</summary>
    public IReadOnlyList<DimensionCollision>? Collisions { get; init; }
}

/// <summary>Result of hide_drawing_dimensions.</summary>
public sealed record HideDimensionsResult
{
    public required string Model { get; init; }
    /// <summary>The hidden dimensions with the view and position they had.</summary>
    public required IReadOnlyList<DrawingDimensionInfo> Hidden { get; init; }
    /// <summary>show_model_dimensions for these symbols (they come back at Creo's default place).</summary>
    public UndoCall? Undo { get; init; }
    public IReadOnlyList<string>? Warnings { get; init; }
}

/// <summary>One centerline drawn by add_center_lines (sheet coordinates).</summary>
public sealed record CenterLineInfo
{
    public required int Id { get; init; }
    public required string View { get; init; }
    /// <summary>cross (a hole seen as a circle) or axis (the axis lies in the view).</summary>
    public required string Kind { get; init; }
    public required double[] From { get; init; }
    public required double[] To { get; init; }
}

public sealed record CenterLinesResult
{
    public required string Model { get; init; }
    public required IReadOnlyList<CenterLineInfo> Created { get; init; }
    /// <summary>Axes not drawn, with the reason (e.g. oblique to the view).</summary>
    public IReadOnlyList<string>? Skipped { get; init; }
    /// <summary>remove_center_lines with the created ids.</summary>
    public UndoCall? Undo { get; init; }
    public IReadOnlyList<string>? Warnings { get; init; }
}

public sealed record RemoveCenterLinesResult
{
    public required string Model { get; init; }
    public required IReadOnlyList<int> Removed { get; init; }
    /// <summary>Ids that were not found (already gone).</summary>
    public IReadOnlyList<int>? Missing { get; init; }
}

/// <summary>One view handled by show_model_axes: the axes offered to Creo there.</summary>
public sealed record ShowAxesView
{
    public required string View { get; init; }
    /// <summary>The axes that Creo counts as displayed after the call.</summary>
    public required IReadOnlyList<string> Axes { get; init; }
    /// <summary>True when the view had its axes before the call; not written otherwise.</summary>
    public bool? AlreadyShown { get; init; }
}

public sealed record ShowAxesResult
{
    public required string Model { get; init; }
    public required IReadOnlyList<ShowAxesView> Views { get; init; }
    /// <summary>Views in which Creo showed no axis although the part has some for them.</summary>
    public IReadOnlyList<string>? NotShown { get; init; }
    public IReadOnlyList<string>? Warnings { get; init; }
}

/// <summary>One view of list_drawing_views.</summary>
public sealed record DrawingViewDetails
{
    public required string Name { get; init; }
    public int Sheet { get; init; }
    /// <summary>The part or assembly the view shows.</summary>
    public string? ViewModel { get; init; }
    public double[]? Center { get; init; }
    public double[]? Size { get; init; }
    public double? Scale { get; init; }
    /// <summary>hidden_line, no_hidden, wireframe, shaded, shaded_with_edges, follow_environment or default.</summary>
    public string? Style { get; init; }
    public string? TangentEdges { get; init; }
    /// <summary>Symbols of the dimensions shown in the view.</summary>
    public required IReadOnlyList<string> Dimensions { get; init; }
    /// <summary>Notes and symbols whose leader points into the view.</summary>
    public int Notes { get; init; }
    /// <summary>True when delete_drawing_views with empty_only would remove it.</summary>
    public bool Empty { get; init; }
    /// <summary>Why the view is not empty.</summary>
    public string? KeepReason { get; init; }
}

public sealed record DrawingViewList
{
    public required string Model { get; init; }
    public required IReadOnlyList<DrawingViewDetails> Views { get; init; }
}

/// <summary>One view changed by set_view_display: the display it has now and had before.</summary>
public sealed record ViewDisplayChange
{
    public required string View { get; init; }
    public string? Style { get; init; }
    public string? TangentEdges { get; init; }
    public string? PreviousStyle { get; init; }
    public string? PreviousTangentEdges { get; init; }
}

public sealed record ViewDisplayResult
{
    public required string Model { get; init; }
    public required IReadOnlyList<ViewDisplayChange> Views { get; init; }
    /// <summary>set_view_display back; only when all changed views had the same display before.</summary>
    public UndoCall? Undo { get; init; }
    public IReadOnlyList<string>? Warnings { get; init; }
}

public sealed record KeptView
{
    public required string View { get; init; }
    public required string Reason { get; init; }
}

public sealed record DeleteViewsResult
{
    public required string Model { get; init; }
    /// <summary>The deleted views with what they carried.</summary>
    public required IReadOnlyList<DrawingViewDetails> Deleted { get; init; }
    public required IReadOnlyList<KeptView> Kept { get; init; }
    public IReadOnlyList<string>? Warnings { get; init; }
}
