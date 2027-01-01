using System.ComponentModel;
using CreoMcp.Core;
using CreoMcp.Library;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace CreoMcp.Host.Tools;

/// <summary>Search in the drawing library. Reads the database only; creomcp-index fills it.</summary>
[McpServerToolType]
public sealed class LibraryTools(ICreoBackend backend, CreoMcpOptions options, ToolRunner runner)
{
    [McpServerTool(Name = "find_similar_drawings", Title = "Find similar drawings", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("""
        Finds finished drawings of parts like an open part, in the local library of the user's own drawings. Use it BEFORE
        new_drawing_from_template and take from it: sheet size and scale, which views, which dimensions go in which view,
        hole notes or dimensions, notes and symbols.
        Compares only parts of the same shape class (plate, block, turned, bracket, sheet_metal): where the material is
        (at least half of it must be at the same place), proportions, large round outer shapes, holes and the sides they
        run along, size and features. How the part lies in space does not matter. No match is a normal answer. The part's
        own drawing is never a match.
        Returns: model, part (shape, size, holes), library (drawings, same_shape), matches (id, drawing, quality,
        similarity 0-1, why, part, sheets, views, holes, view_notes, sheet_notes, sheet_symbols), common_pattern (what more than half of
        the matches do, e.g. "4 of 5 use 2 views"), newest_standard_pattern, or a message when nothing is close enough.
        quality newest_standard = drawn to the user's newest standard. These matches come first, also before closer older
        ones, and when there are two or more only they count in common_pattern. For the sheet, the way views, holes,
        tolerances and notes are given, follow them; use an older match only for what the newest ones do not show, e.g.
        which views a part of that form needs. newest_standard_pattern: what more than half of ALL newest drawings of
        this shape class do, also when none is similar; it is about the way of drawing, not about this part's form.
        views: role (main, projected_below, isometric, ...), looks_at (largest_face, middle_face or smallest_face of the
        part's box; along_axis or across_axis for turned parts), style, dimensions (purpose: count; "other" = purpose not
        known), hole_notes (count), symbols (company name: count, mostly surface finish; no tool can place them, so tell
        the user which ones the views may need). sheet_notes and sheet_symbols belong to no view and mostly come with
        the drawing template: do not add them before you have seen that the new drawing does not have them.
        The matches are examples, not rules: what the user says and the user profile win over them, and the dimensions
        must fit THIS part. common_pattern says more than one match. Never copy values, materials or tolerances.
        LIBRARY_NOT_AVAILABLE means there is no library: work without it. Changes nothing; takes a few seconds.
        """)]
    public Task<CallToolResult> FindSimilarDrawings(
        [Description("File name of an open part, or of an open drawing of it. Leave empty for the active model.")] string? model = null,
        [Description("Most matches to return, 1 to 10.")] int limit = 5,
        CancellationToken ct = default)
        => runner.RunAsync("find_similar_drawings", async () =>
        {
            // First the library: without one there is no reason to ask Creo.
            using var store = LibraryStore.OpenForReading(options.LibraryFile);
            return DrawingExamples.Find(store, await backend.GetPartFactsAsync(model, ct), limit);
        });

    [McpServerTool(Name = "get_drawing_example", Title = "Get drawing example", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("""
        Returns everything the library knows about one finished drawing: views with their place on the sheet, every
        dimension (text, purpose, view, side of the view, distance from it), notes, symbols and title block fields.
        Use it after find_similar_drawings, for the one or two best matches, when you need to see how the dimensions are
        placed. id: from the matches of find_similar_drawings; do not guess it.
        Positions and boxes are sheet mm from the lower-left corner; distance is sheet mm from the view's outline to the
        text. type ordinate = measured from a common zero (purpose ordinate_zero). source: model = shown from the part, drawing = made in the drawing. title_block_fields: names of the filled
        fields. Needs no open model. Never copy values, materials or tolerances to another part.
        """)]
    public Task<CallToolResult> GetDrawingExample(
        [Description("Id of a match from find_similar_drawings.")] long id,
        CancellationToken ct = default)
        => runner.RunAsync("get_drawing_example", () =>
        {
            using var store = LibraryStore.OpenForReading(options.LibraryFile);
            return Task.FromResult(DrawingExamples.Get(store, id));
        });
}
