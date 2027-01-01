using System.ComponentModel;
using System.Text.Json.Serialization;
using CreoMcp.Core.Dto;
using CreoMcp.Core;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace CreoMcp.Host.Tools;

/// <summary>Drawing annotation tools: title block fields, notes, model dimensions.</summary>
[McpServerToolType]
public sealed class DrawingTools(ICreoBackend backend, ToolRunner runner)
{
    private const string DrawingArg = "File name of an open drawing, e.g. bracket.drw. Leave empty for the active model (it must be a drawing).";
    private const string PositionText = "Positions are [x, y] in sheet units (normally mm) from the sheet's lower-left corner, the same as the view centers from new_drawing_from_template.";

    [McpServerTool(Name = "list_drawing_annotations", Title = "List drawing annotations", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description($"""
        Lists what a drawing says besides its views: the title block fields, the notes added with add_drawing_note or
        show_hole_notes, and the model dimensions shown in the views.
        Use it after new_drawing_from_template to see which title block fields are empty, and before moving dimensions.
        Returns: model, drawing_model (the part or assembly), title_block (field, source, value), notes (id, text,
        position), other_note_count, dimensions (symbol, value, type, view, position), warnings.
        title_block: field, source, value, filled. source model = the drawing_model has a parameter of that name;
        system = Creo fills it (e.g. scale); missing = no parameter. filled = the sheet shows a value (false: it still
        shows "&NAME"). Title block fields come from the drawing_model's parameters, NOT the drawing's, and Creo fills
        a field only when the drawing is made: to fill one, set the parameter on the drawing_model with set_parameter
        (create: true), then make the drawing again (close_model with discard_changes, new_drawing_from_template).
        So set all title block parameters BEFORE new_drawing_from_template. Changing a field that is already filled
        updates the sheet at once. The model must be saved (save_model) before the drawing can be saved.
        {PositionText}
        """)]
    public Task<CallToolResult> ListDrawingAnnotations(
        [Description(DrawingArg)] string? model = null,
        CancellationToken ct = default)
        => runner.RunAsync("list_drawing_annotations", () => backend.ListDrawingAnnotationsAsync(model, ct));

    [McpServerTool(Name = "add_drawing_note", Title = "Add drawing note", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description($"""
        Adds a text note to sheet 1 of a drawing, e.g. general tolerances, "Break all sharp edges", material notes.
        text: the note; use \n between lines. Parameter callouts such as &SIZE or &MATERIAL are replaced by the
        drawing model's parameter values on the sheet.
        position: where the first line starts. {PositionText} Keep notes off the views and off the title block
        (the bottom ~22 % of the sheet on company formats); a free area is usually left of or below the views.
        Returns model, note (id, text, position), undo (remove_drawing_note) and warnings. Check the result with
        export_image. Nothing is saved.
        Common mistakes: placing the note on top of the title block's own "Note:" text; letters such as ő and ű may
        show as boxes in Creo's default note font (read the warnings, check the image).
        """)]
    public Task<CallToolResult> AddDrawingNote(
        [Description("Note text; \\n separates lines.")] string text,
        [Description("[x, y] of the note's first line, sheet units from the lower-left corner, e.g. [20, 80].")] double[] position,
        [Description(DrawingArg)] string? model = null,
        CancellationToken ct = default)
        => runner.RunAsync("add_drawing_note", () => backend.AddDrawingNoteAsync(model, text, position, ct));

    [McpServerTool(Name = "remove_drawing_note", Title = "Remove drawing note", ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("""
        Removes notes that add_drawing_note or show_hole_notes added, by id (from their results or from
        list_drawing_annotations). Give note_id for one or note_ids for several. A hole note goes from the drawing
        only; the part keeps it. Notes of the format or notes the user made in Creo are refused, and then nothing is
        removed. Returns model and note_ids. Nothing is saved.
        """)]
    public Task<CallToolResult> RemoveDrawingNote(
        [Description("One note id.")] int? note_id = null,
        [Description("Several note ids, e.g. from the undo of show_hole_notes.")] int[]? note_ids = null,
        [Description(DrawingArg)] string? model = null,
        CancellationToken ct = default)
        => runner.RunAsync("remove_drawing_note", () => backend.RemoveDrawingNoteAsync(model, [.. note_ids ?? [], .. note_id is { } id ? new[] { id } : []], ct));

    [McpServerTool(Name = "show_model_dimensions", Title = "Show model dimensions", ReadOnly = false, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description($"""
        Shows the drawn part's own dimensions (the sketch and feature dimensions, e.g. 56, 40, 8, Ø6.6) in the drawing
        views, like Creo's Show Annotations. Each dimension goes into the largest view that can show it, so hole
        positions land in the view where the holes are circles. view: only this view (e.g. top_2); omit for all.
        dimensions: only these symbols (e.g. to show hidden ones again, or one in a chosen view); omit for all.
        Dimensions with value 0 and those no view can show (e.g. pattern dimensions) are skipped and listed.
        Returns model, shown (symbol, value, type, view, position), skipped (symbol, value, reason), collisions
        (texts on texts, lines or views), warnings.
        Creo puts each dimension where the sketch had it, so some overlap the views or each other: ALWAYS look with
        export_image afterwards; next call dimension_from_base, then dimension_chamfers, then cleanup_drawing_dimensions.
        Unwanted ones (duplicates, wrong view) can be hidden with hide_drawing_dimensions. Nothing is saved. {PositionText}
        """)]
    public Task<CallToolResult> ShowModelDimensions(
        [Description("Only this view, e.g. top_2 (see new_drawing_from_template's views). Omit for all views.")] string? view = null,
        [Description(DrawingArg)] string? model = null,
        [Description("Only these dimension symbols, e.g. [\"d22\"] (to show hidden ones again). Omit for all.")] string[]? dimensions = null,
        CancellationToken ct = default)
        => runner.RunAsync("show_model_dimensions", () => backend.ShowModelDimensionsAsync(model, view, dimensions, ct));

    [McpServerTool(Name = "show_hole_notes", Title = "Show hole notes", ReadOnly = false, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description($"""
        Shows the notes that Creo keeps for the drawn part's hole features (e.g. M6x12, ⌀6.0 H7 ↧18.0, M4-durch) in the
        drawing, each with a leader to its hole, like Annotate > Show Model Annotations > Notes in Creo. Each note goes
        to the view that looks at the hole's open side, where it is a circle. When a warning says that no view does,
        add one with add_projected_view first. view: put them all in this view instead; omit normally.
        This is the way to annotate holes "with the hole note": one note gives the thread or diameter, fit and depth.
        A note that stands for more than one hole (a hole feature on several points, a pattern) gets the count as its
        last line, "(2x)": do not add a separate note for it. The count is in the drawing only and does not follow later
        changes of the number of holes. Separate hole features each have their own note, without a count.
        A note already in the drawing is not shown twice, so calling it again is harmless.
        Returns model, shown (note_id, text, view, position), already_shown (hole notes that were there before),
        hole_dimensions (dimensions of the same holes that the drawing also shows; in_note: true = a diameter or depth
        the note already gives, so it can go with hide_drawing_dimensions; keep those that give the hole's position),
        undo (remove_drawing_note with the ids), warnings (e.g. holes that have no note, or notes that Creo did not
        show). Only notes found in the drawing afterwards are listed; when there is none although the holes have notes,
        the call fails with CREO_ERROR. Works for parts. ALWAYS check
        with export_image afterwards and move notes that lie on edges or texts with move_drawing_note. For where the
        holes are, use dimension_from_base. Nothing is saved. {PositionText}
        """)]
    public Task<CallToolResult> ShowHoleNotes(
        [Description("Put all notes in this view, e.g. top_2. Omit to let each note go to the view where its hole is a circle.")] string? view = null,
        [Description(DrawingArg)] string? model = null,
        CancellationToken ct = default)
        => runner.RunAsync("show_hole_notes", () => backend.ShowHoleNotesAsync(model, view, ct));

    [McpServerTool(Name = "add_hole_position_dimensions", Title = "Add hole position dimensions", ReadOnly = false, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description($"""
        Dimensions WHERE the holes are, in the same views as their hole notes: for each kind of hole one dimension from
        the part's edge to the first hole, then the spacing to the next ones, horizontally and vertically. It creates
        the dimensions in the drawing, so it also works where the part has no such dimension (holes placed on a sketch
        or on datums). They are measured, follow the part when it changes, and cannot drive it.
        Positions the view already shows are not repeated, so first show the model's own position dimensions in that
        view (show_model_dimensions with view and dimensions) when it has them, then call this for the rest.
        For a whole drawing prefer dimension_from_base: it also replaces dimensions from the opposite side.
        view: only this view; omit for all. from_x: left (default) or right edge; from_y: bottom (default) or top edge.
        Works for drawings of parts and for hole features seen as circles from their open side; when a warning says no
        view shows a hole open, add the view with add_projected_view. Not for holes made as extruded cuts.
        Returns model, added (symbol like ad66, value, view, direction, from, to, position), collisions, undo
        (hide_drawing_dimensions: they leave the drawing), warnings (e.g. that the part must be saved too).
        ALWAYS check with export_image. Nothing is saved. {PositionText}
        """)]
    public Task<CallToolResult> AddHolePositionDimensions(
        [Description("Only this view, e.g. bottom_2. Omit for all views.")] string? view = null,
        [Description("Edge for the horizontal positions: left (default) or right.")] string? from_x = null,
        [Description("Edge for the vertical positions: bottom (default) or top.")] string? from_y = null,
        [Description(DrawingArg)] string? model = null,
        CancellationToken ct = default)
        => runner.RunAsync("add_hole_position_dimensions", () => backend.AddHolePositionDimensionsAsync(model, view, from_x, from_y, ct));

    [McpServerTool(Name = "dimension_from_base", Title = "Dimension from one base point", ReadOnly = false, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description($"""
        Measures the part from ONE base point: the same corner of the part in every view, whichever way it was modelled.
        Call it after show_model_dimensions (and hole notes), before cleanup_drawing_dimensions. The model's own
        dimensions come from its sketches, so some start at the opposite side. This tool keeps those that fit (from the
        base point, overall sizes, sizes and spacings inside the part) and replaces the ones from the opposite side with
        new dimensions made in the drawing from the base point. It also ties loose sizes to the base point, and gives
        every hole its position like add_hole_position_dimensions, so you do not need both.
        from_x: left (default) or right; from_y: bottom (default) or top: the corner in the main view. The other views
        follow, so a view from behind may start at its right or top edge; the result's base says so.
        A dimension from the opposite side stays when it has its own tolerance, when nothing can be measured to its end
        (a hole depth), when it ends in the middle (same value from both sides) or when keep names it. CHECK the
        replaced ones: a pocket's depth belongs to the side it is cut from; if one was replaced, undo and use keep.
        New dimensions are measured: they follow the part, but cannot drive it.
        Returns model, base (view, x, y), added (symbol like ad66, value, view, direction, from, to, position), replaced
        (symbol, value, view), undo (a LIST: call all, in this order), collisions, warnings. Drawings of parts only.
        ALWAYS check with export_image. Nothing is saved. {PositionText}
        """)]
    public Task<CallToolResult> DimensionFromBase(
        [Description("Change only this view, e.g. top_2. Omit for all views.")] string? view = null,
        [Description("Side of the main view for the base point: left (default) or right.")] string? from_x = null,
        [Description("Side of the main view for the base point: bottom (default) or top.")] string? from_y = null,
        [Description("Symbols that must stay as they are, e.g. [\"d12\"].")] string[]? keep = null,
        [Description(DrawingArg)] string? model = null,
        CancellationToken ct = default)
        => runner.RunAsync("dimension_from_base", () => backend.DimensionFromBaseAsync(model, view, from_x, from_y, keep, ct));

    [McpServerTool(Name = "dimension_chamfers", Title = "Dimension chamfers", ReadOnly = false, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description($"""
        Dimensions the part's 45° chamfers like any other size: a linear dimension with arrows outside the view, reading
        "1x45°", and "(2x)" under it when the part has more chamfers of that size (one dimension per size).
        Creo's own chamfer dimension is a bare "1" on a leader that cannot be moved freely, so this one replaces it.
        Call it after show_model_dimensions and dimension_from_base, before cleanup_drawing_dimensions. Works for chamfer
        features on straight and on round edges; not for chamfers drawn in a sketch, nor other angles (a warning
        names those: keep their model dimensions). A chamfer dimension with its own tolerance is left alone.
        The new dimension is measured: it follows the part, but cannot drive it.
        Returns model, added (symbol like ad36, value, text, count, view, position), replaced (symbol, value, view), undo
        (a LIST: call all, in this order), collisions, warnings. Drawings of parts only.
        ALWAYS check with export_image. Nothing is saved. {PositionText}
        """)]
    public Task<CallToolResult> DimensionChamfers(
        [Description("Only in this view, e.g. top_2. Omit: the first view that shows the chamfer from the side, main view first.")] string? view = null,
        [Description(DrawingArg)] string? model = null,
        CancellationToken ct = default)
        => runner.RunAsync("dimension_chamfers", () => backend.DimensionChamfersAsync(model, view, ct));

    [McpServerTool(Name = "move_drawing_note", Title = "Move drawing note", ReadOnly = false, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description($"""
        Moves a note of the drawing: one from add_drawing_note or a hole note from show_hole_notes. The arrow of a hole
        note stays on its hole. position: the lower-left corner of the text's first line. Put hole notes outside the
        view, close to their hole, so that leaders are short and cross no other hole, dimension or text.
        Returns model, note (id, text, position), undo (move_drawing_note back). Check with export_image. Nothing is
        saved. {PositionText}
        """)]
    public Task<CallToolResult> MoveDrawingNote(
        [Description("Note id from show_hole_notes (shown or already_shown), add_drawing_note or list_drawing_annotations.")] int note_id,
        [Description("[x, y] of the first line's lower-left corner, sheet units from the lower-left corner of the sheet.")] double[] position,
        [Description(DrawingArg)] string? model = null,
        CancellationToken ct = default)
        => runner.RunAsync("move_drawing_note", () => backend.MoveDrawingNoteAsync(model, note_id, position, ct));

    [McpServerTool(Name = "add_projected_view", Title = "Add projected view", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("""
        Adds a view projected from another view, aligned with it and at its scale, e.g. to show holes that open to a
        side no view looks at. side: where it goes on the sheet, seen from the parent. Creo turns the part to match
        the drawing's projection method: in first angle (ISO, the usual one in Europe) the view placed ABOVE the front
        view looks at the part from BELOW, and the one placed on the RIGHT looks from the LEFT; in third angle it is
        the other way round. The view's name tells what you got (bottom_2, top_2, left_2...).
        parent: default the main view. gap: free space to the parent in sheet mm, default 15; leave more when
        dimensions lie between them. Refused when it would lie on another view.
        Returns model, view (name, center, size, style...), undo (delete_drawing_views), warnings (past the sheet edge,
        dimensions under the view). Then call show_model_axes with this view. Nothing is saved.
        """)]
    public Task<CallToolResult> AddProjectedView(
        [Description("above, below, left or right of the parent view.")] string side,
        [Description("View to project from, e.g. main_view. Omit for the main view.")] string? parent = null,
        [Description("Free space between the two views, sheet mm. Default 15.")] double gap = 15,
        [Description(DrawingArg)] string? model = null,
        CancellationToken ct = default)
        => runner.RunAsync("add_projected_view", () => backend.AddProjectedViewAsync(model, side, parent, gap, ct));

    [McpServerTool(Name = "list_drawing_views", Title = "List drawing views", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("""
        Lists the views of a drawing: name, sheet, view_model (the part or assembly shown), center and size in sheet
        mm, scale, style (hidden_line, no_hidden, ...), tangent_edges, dimensions (symbols shown in the view), notes
        (notes and symbols whose leader points to the view), empty and keep_reason.
        empty = nothing is dimensioned or noted in the view, and it is a plain front/side/top view. Isometric,
        auxiliary and own-scale (detail) views never count as empty. Use it for the view names, and before
        delete_drawing_views.
        """)]
    public Task<CallToolResult> ListDrawingViews(
        [Description(DrawingArg)] string? model = null,
        CancellationToken ct = default)
        => runner.RunAsync("list_drawing_views", () => backend.ListDrawingViewsAsync(model, ct));

    [McpServerTool(Name = "set_view_display", Title = "Set view display style", ReadOnly = false, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("""
        Sets how drawing views are displayed, like Drawing View > View Display in Creo.
        style: hidden_line (hidden edges dashed: use it when holes, pockets or steps are not visible in a view),
        no_hidden (visible edges only), wireframe, shaded, shaded_with_edges or follow_environment (Creo's screen
        setting). tangent_edges: none, solid, dimmed, centerline, phantom or default. Give at least one of the two;
        the other stays as it is. views: names, e.g. ["main_view"]; omit for all views. Each view has its own style:
        a projected view does not follow its parent.
        Returns model, views (style and tangent_edges now, and previous_*), undo (only when all these views had the
        same display before), warnings. Check with export_image. Nothing is saved.
        """)]
    public Task<CallToolResult> SetViewDisplay(
        [Description("hidden_line, no_hidden, wireframe, shaded, shaded_with_edges or follow_environment.")] string? style = null,
        [Description("none, solid, dimmed, centerline, phantom or default.")] string? tangent_edges = null,
        [Description("View names from list_drawing_views. Omit for all views.")] string[]? views = null,
        [Description(DrawingArg)] string? model = null,
        CancellationToken ct = default)
        => runner.RunAsync("set_view_display", () => backend.SetViewDisplayAsync(model, views, style, tangent_edges, ct));

    [McpServerTool(Name = "delete_drawing_views", Title = "Delete drawing views", ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("""
        Deletes views from a drawing. The part or assembly is not changed. Give exactly one of:
        empty_only: true = every empty view (see list_drawing_views: no dimensions, notes or symbols; isometric,
        auxiliary and detail views stay). Call show_model_dimensions first: it is refused while no view has content.
        A section view without dimensions counts as empty, so look at list_drawing_views first when there is one.
        views = these views by name, whatever they carry. Their dimensions leave the drawing (show_model_dimensions
        can show them in another view). Creo keeps a view that others are projected from: name those too.
        Returns model, deleted (with their dimensions), kept (view, reason), warnings. There is NO undo: the server
        cannot place a single view again. Nothing is saved, so the drawing file still has the views until save_model.
        """)]
    public Task<CallToolResult> DeleteDrawingViews(
        [Description("View names from list_drawing_views, e.g. [\"left_2\"]. Do not combine with empty_only.")] string[]? views = null,
        [Description("True: delete every empty view.")] bool empty_only = false,
        [Description(DrawingArg)] string? model = null,
        CancellationToken ct = default)
        => runner.RunAsync("delete_drawing_views", () => backend.DeleteDrawingViewsAsync(model, views, empty_only, ct));

    [McpServerTool(Name = "show_model_axes", Title = "Show model axes", ReadOnly = false, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("""
        Shows the model's own datum axes in drawing views, like Annotate > Show Model Annotations > Datums > select
        all > OK in Creo: hole and cylinder axes as a centerline where the axis lies in the view, and as a cross
        where it points out of the view (center marks on circles). They are real Creo axes and follow the model.
        Use it on every new drawing after the views are placed, before dimensioning.
        view: only this view (e.g. top_2); omit for all views. include_datum_axes: also show standalone datum axis
        features (the template's X/Y/Z); default false. Calling it again is harmless.
        A view without hidden lines (style no_hidden) gets only the axes of holes it shows as circles: those on the far
        side or lying in the view are left out. So set the style first (set_view_display).
        Which axes exist depends on the part: holes and revolves have them; extruded arcs only when the part was
        built with show_axes_for_extr_arcs YES. Where a part has no axes, use add_center_lines instead.
        Returns model, views (view, axes, already_shown: true when they were there before), not_shown (views where
        Creo showed none), warnings. Only axes found in the drawing afterwards are listed; when Creo ignores the
        command in every view, the call fails with CREO_ERROR. The server cannot erase shown axes again: ask the user
        to erase unwanted ones in Creo. Check with export_image. Nothing is saved.
        """)]
    public Task<CallToolResult> ShowModelAxes(
        [Description("Only this view, e.g. top_2. Omit for all views.")] string? view = null,
        [Description("Also show datum axis features such as the template's X/Y/Z. Default false.")] bool include_datum_axes = false,
        [Description(DrawingArg)] string? model = null,
        CancellationToken ct = default)
        => runner.RunAsync("show_model_axes", () => backend.ShowModelAxesAsync(model, view, include_datum_axes, ct));

    [McpServerTool(Name = "add_center_lines", Title = "Add centerlines", ReadOnly = false, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("""
        Draws centerlines (detail lines) for the drawn part's holes, pins and bosses; prefer show_model_axes, which shows the model's real axes, and use this where the part has no axes (full cylinders; rounds are left
        out): a cross over each circle where the axis points out of the view, and a line along the axis where it lies
        in the view, 3 mm past the edge, in Creo's centerline font. Creo's API cannot show the model's own axes in a
        view, so these are detail lines: they do not follow later model changes (remove and add them again then).
        view: only this view (e.g. top_2); omit for all views. Lines already drawn are not drawn twice, so calling it
        again is safe. Parts only (an assembly's component holes are not found).
        Returns model, created (id, view, kind: cross/axis, from, to in sheet mm), skipped (axes oblique to a
        view), undo (remove_center_lines with the ids), warnings. Check with export_image. Nothing is saved.
        """)]
    public Task<CallToolResult> AddCenterLines(
        [Description("Only this view, e.g. top_2. Omit for all views.")] string? view = null,
        [Description(DrawingArg)] string? model = null,
        CancellationToken ct = default)
        => runner.RunAsync("add_center_lines", () => backend.AddCenterLinesAsync(model, view, ct));

    [McpServerTool(Name = "remove_center_lines", Title = "Remove centerlines", ReadOnly = false, Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("""
        Removes centerlines made by add_center_lines, by id (the undo of add_center_lines has them). Only detail lines
        in the centerline font are removed; any other id is refused and nothing is removed. Returns model, removed
        (ids) and missing (ids already gone). Nothing is saved.
        """)]
    public Task<CallToolResult> RemoveCenterLines(
        [Description("Ids of the centerlines, from add_center_lines.")] int[] ids,
        [Description(DrawingArg)] string? model = null,
        CancellationToken ct = default)
        => runner.RunAsync("remove_center_lines", () => backend.RemoveCenterLinesAsync(model, ids ?? [], ct));

    [McpServerTool(Name = "hide_drawing_dimensions", Title = "Hide drawing dimensions", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("""
        Removes shown model dimensions from the drawing, e.g. duplicates (the same hole depth shown four times),
        dimensions in the wrong view, or ones a drafter would not show. Only the drawing changes: the part keeps its
        dimensions unchanged and is not marked modified. All symbols are checked first; an unknown one hides nothing.
        dimensions: the symbols, e.g. ["d22", "d58"] (from show_model_dimensions or list_drawing_annotations).
        Returns model, hidden (symbol, value, type, view, position they had), undo (show_model_dimensions with these
        symbols; they come back at Creo's default place, so move them back with move_drawing_dimensions using the
        old positions), warnings. Nothing is saved. To show one in another view: hide it, then
        show_model_dimensions with view and dimensions.
        """)]
    public Task<CallToolResult> HideDrawingDimensions(
        [Description("Dimension symbols to hide, e.g. [\"d22\"].")] string[] dimensions,
        [Description(DrawingArg)] string? model = null,
        CancellationToken ct = default)
        => runner.RunAsync("hide_drawing_dimensions", () => backend.HideDrawingDimensionsAsync(model, dimensions ?? [], ct));

    [McpServerTool(Name = "move_drawing_dimension", Title = "Move drawing dimension", ReadOnly = false, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description($"""
        Moves a shown dimension's text to a new place on the sheet; the dimension line follows. Use it to tidy up after
        show_model_dimensions: a horizontal dimension (measuring left-right) goes above or below its view, a vertical
        one left or right of it, about 8-10 mm from the view's edge, with 7-8 mm between stacked dimensions.
        dimension: the symbol, e.g. d19 (from show_model_dimensions or list_drawing_annotations).
        position: the new text position. {PositionText}
        Returns model, dimension (symbol, value, type, view, the final position), collisions (its text on another text,
        another dimension's line or a view; empty = clear) and undo (the move back). Check with
        export_image. Nothing is saved.
        Common mistake: putting a vertical dimension above the view (its line then runs through the view).
        """)]
    public Task<CallToolResult> MoveDrawingDimension(
        [Description("Dimension symbol, e.g. d19.")] string dimension,
        [Description("[x, y] of the dimension text, sheet units from the lower-left corner, e.g. [40, 165].")] double[] position,
        [Description(DrawingArg)] string? model = null,
        CancellationToken ct = default)
        => runner.RunAsync("move_drawing_dimension", () => backend.MoveDrawingDimensionAsync(model, dimension, position, ct));

    public sealed record DimensionMoveArg
    {
        [JsonPropertyName("dimension")]
        [Description("Dimension symbol, e.g. d19.")]
        public required string Dimension { get; init; }

        [JsonPropertyName("position")]
        [Description("[x, y] of the dimension text, sheet units from the lower-left corner.")]
        public required double[] Position { get; init; }
    }

    [McpServerTool(Name = "move_drawing_dimensions", Title = "Move several drawing dimensions", ReadOnly = false, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description($"""
        Moves several shown dimensions in one call, like move_drawing_dimension for each. All entries are checked
        first: if one symbol is not shown or a position is off the sheet, nothing moves. Also the undo call of
        arrange_drawing_dimensions and cleanup_drawing_dimensions. {PositionText}
        Returns model, moved (symbol, from, to = final position), left (empty), collisions that involve the moved
        dimensions (empty = clear), undo (the moves back).
        """)]
    public Task<CallToolResult> MoveDrawingDimensions(
        [Description("The moves: a list of {dimension, position}.")] DimensionMoveArg[] moves,
        [Description(DrawingArg)] string? model = null,
        CancellationToken ct = default)
        => runner.RunAsync("move_drawing_dimensions", () => backend.MoveDrawingDimensionsAsync(model,
            (moves ?? []).Select(m => new DimensionPositionInput { Dimension = m.Dimension, Position = m.Position }).ToList(), ct));

    [McpServerTool(Name = "arrange_drawing_dimensions", Title = "Arrange drawing dimensions", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description($"""
        Lays out the shown model dimensions of a drawing tidily, after show_model_dimensions: horizontal dimensions in
        rows above or below their view, vertical ones in columns left or right of it, on the side nearer the measured
        edges while there is room (10 mm from the view, 7 mm between rows, short spans nearest the view, chains such
        as 22 + 22 in one row). Then it checks what Creo actually drew: a text on another text, on another
        dimension's line or on a view is moved (a diameter/radius text to the nearest free spot along its leader,
        a linear dimension one row further out). Angular and slanted dimensions are not moved. view: only this
        view's dimensions (e.g. top_2); omit for all views. Other views and dimensions already placed are kept clear of.
        Returns model, moved (symbol, from, to, placement), left (symbol, value, reason: not moved), collisions that
        remain (symbol, with, kind), undo (move_drawing_dimensions back to the old positions), warnings (also the
        dimensions shown more than once, e.g. one hole size on four holes: hide the repeats).
        It is a first layout from rules, not a drafter's judgment: check each view with export_image (view = the
        view name), hide repeats with hide_drawing_dimensions, and fix single dimensions with
        move_drawing_dimension (its result lists the collisions left). Calling it again starts from the current positions. Nothing is saved. {PositionText}
        """)]
    public Task<CallToolResult> ArrangeDrawingDimensions(
        [Description("Only this view's dimensions, e.g. top_2. Omit for all views.")] string? view = null,
        [Description(DrawingArg)] string? model = null,
        CancellationToken ct = default)
        => runner.RunAsync("arrange_drawing_dimensions", () => backend.ArrangeDrawingDimensionsAsync(model, view, ct));

    [McpServerTool(Name = "cleanup_drawing_dimensions", Title = "Clean up drawing dimensions", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description($"""
        Spaces the shown dimensions of a drawing evenly with Creo's own Cleanup Dimensions (Annotate > Cleanup
        Dimensions). Use it after show_model_dimensions and dimension_from_base, when all dimensions are shown
        and the repeats are hidden. First it lays the dimensions out like arrange_drawing_dimensions, which picks the
        side of the view; then Creo puts them in evenly spaced rows and joins chains such as 33 + 30 + 199 in one row.
        So you do not need arrange_drawing_dimensions before it.
        arrange_first: false = skip that layout and only let Creo space the dimensions on the side where they are now;
        use it when dimensions were already placed by hand or by the user.
        offset: first row to the view's outline; increment: row to row; both sheet mm, 1-100, default 10.
        view: only this view's dimensions; omit for all views. Radius, diameter and chamfer texts mostly stay.
        Returns model, moved (symbol, from, to), left (symbol, value, reason: Creo could not select it), collisions
        that remain between dimensions and views, undo (move_drawing_dimensions back to the old positions), warnings.
        Notes are NOT checked: a row can land on a hole note, so ALWAYS look with export_image and move such notes with
        move_drawing_note. No snap lines or broken witness lines are made. Last step: center_drawing_views. Nothing is saved. {PositionText}
        """)]
    public Task<CallToolResult> CleanupDrawingDimensions(
        [Description("Only this view's dimensions, e.g. top_2. Omit for all views.")] string? view = null,
        [Description("Distance from the view's outline to the first row, sheet mm. Default 10.")] double? offset = null,
        [Description("Distance between the rows, sheet mm. Default 10.")] double? increment = null,
        [Description("True (default): lay the dimensions out first. False: keep the sides they are on.")] bool arrange_first = true,
        [Description(DrawingArg)] string? model = null,
        CancellationToken ct = default)
        => runner.RunAsync("cleanup_drawing_dimensions", () => backend.CleanupDrawingDimensionsAsync(model, view, offset, increment, arrange_first, ct));

    [McpServerTool(Name = "center_drawing_views", Title = "Center drawing views", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description($"""
        Moves all views of the current sheet together, with their dimensions, axes and notes, to the middle of the free
        area: inside the frame, clear of the title block and the sheet's own notes and symbols. Use it as the last
        layout step of a drawing, after cleanup_drawing_dimensions and after the notes are placed, because the
        dimensions and notes count as part of the block that is centered. The gaps between the views stay the same.
        A long hole note at one side pulls the views to the other side: move it closer first (move_drawing_note).
        offset: [dx, dy] in sheet mm moves everything by that much instead of centering, e.g. [-10, 0] = 10 mm to the
        left. This is also the undo.
        Returns model, shift ([dx, dy]; [0, 0] = nothing moved), views (view, from, to), notes (free notes that moved
        along), block (the views with dimensions and notes, now) and free_area, both [min x, min y, max x, max y], undo,
        warnings: when the block is larger than the free area in one direction, it does not move in that direction.
        Check with export_image. Nothing is saved. {PositionText}
        """)]
    public Task<CallToolResult> CenterDrawingViews(
        [Description("[dx, dy] in sheet mm: move by this much instead of centering. Omit to center.")] double[]? offset = null,
        [Description(DrawingArg)] string? model = null,
        CancellationToken ct = default)
        => runner.RunAsync("center_drawing_views", () => backend.CenterDrawingViewsAsync(model, offset, ct));
}
