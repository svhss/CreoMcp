using System.ComponentModel;
using CreoMcp.Core;
using CreoMcp.Core.Dto;
using CreoMcp.Core.Errors;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace CreoMcp.Host.Tools;

/// <summary>Regeneration and output tools: regenerate, export_step, export_image.</summary>
[McpServerToolType]
public sealed class OutputTools(ICreoBackend backend, ToolRunner runner)
{
    private const string ModelArg = "File name of an open model, e.g. piston.prt. Leave empty for the active model.";
    public const int MinSize = 100, MaxSize = 2000;

    [McpServerTool(Name = "regenerate", Title = "Regenerate", ReadOnly = false, Idempotent = true, OpenWorld = false)]
    [Description("""
        Regenerates a part or assembly so that changed dimensions and parameters take effect, and checks that every
        feature still builds. Use it after a change, or to check a model.
        Only models in the work folder can be regenerated (in_work_folder in list_open_models). Nothing is saved.
        Returns model, regenerated (true), feature_count, duration_ms and warnings.
        If a feature fails, the call returns a REGEN_FAILED error with feature_id of the first failed feature and the
        failed features in the message. The model stays in session with the failed features: fix the cause
        (for example set the changed dimension back) and regenerate again. Use list_features to see their status.
        """)]
    public Task<CallToolResult> Regenerate(
        [Description(ModelArg)] string? model = null,
        CancellationToken ct = default)
        => runner.RunAsync("regenerate", () => backend.RegenerateAsync(model, ct));

    [McpServerTool(Name = "export_step", Title = "Export STEP", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("""
        Exports a part or assembly to a STEP file in the work folder. The model itself is not changed or saved.
        path: file name or path relative to the work folder, ending in .stp or .step, e.g. "out/bracket.stp".
        Leave empty for "<model name>.stp" in the work folder. Folders are created when needed.
        An existing file is refused unless overwrite is true; pass overwrite: true only when the user agreed.
        STEP options (AP214/AP242 etc.) come from Creo's export settings, not from this tool.
        The model is shown in a Creo window if it is not shown yet (Creo exports only displayed models).
        Regenerate first if you changed the model: the export uses the last regenerated geometry.
        Returns model, format, path (relative to the work folder), bytes, overwritten.
        """)]
    public Task<CallToolResult> ExportStep(
        [Description(ModelArg)] string? model = null,
        [Description("Output file relative to the work folder, .stp or .step. Default: <model name>.stp.")] string? path = null,
        [Description("True to replace an existing file. Default false.")] bool overwrite = false,
        CancellationToken ct = default)
        => runner.RunAsync("export_step", () => backend.ExportStepAsync(model, path, overwrite, ct));

    [McpServerTool(Name = "export_drawing", Title = "Export drawing (PDF/DXF)", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("""
        Exports a drawing (.drw) to a PDF or DXF file in the work folder, e.g. to send it to a customer or a workshop.
        The drawing itself is not changed or saved (an unsaved drawing can be exported).
        format: pdf (default; all sheets in one file, as on screen) or dxf (2D CAD exchange; DWG is not available).
        path: file name or path relative to the work folder with the matching extension, e.g. "out/bracket.pdf".
        Leave empty for "<drawing name>.pdf" / ".dxf" in the work folder. Folders are created when needed.
        An existing file is refused unless overwrite is true; pass overwrite: true only when the user agreed.
        The drawing is brought to the front in Creo for the export.
        Returns model, format, path (relative to the work folder), bytes, overwritten, sheets, more_files (extra
        files Creo wrote, e.g. one DXF per sheet), warnings.
        Common mistakes: passing the part instead of the .drw (use export_step for parts); exporting before
        checking the sheet with export_image.
        """)]
    public Task<CallToolResult> ExportDrawing(
        [Description("File name of an open drawing, e.g. bracket.drw. Leave empty for the active model.")] string? model = null,
        [Description("pdf (default) or dxf.")] string? format = null,
        [Description("Output file relative to the work folder, .pdf or .dxf. Default: <drawing name>.<format>.")] string? path = null,
        [Description("True to replace an existing file. Default false.")] bool overwrite = false,
        CancellationToken ct = default)
        => runner.RunAsync("export_drawing", () => backend.ExportDrawingAsync(model, format ?? "pdf", path, overwrite, ct));

    [McpServerTool(Name = "export_image", Title = "Export image", ReadOnly = false, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description($"""
        Renders a model's Creo window to a PNG and returns it as an image, so you can see the model.
        Use it after a change to check the result, and before you reason about shapes or directions.
        view: a saved view of the model, e.g. DEFAULT (3D view), FRONT, TOP, RIGHT, BACK, BOTTOM, LEFT, or the names in
        available_views; leave empty to keep the window's current orientation. The Creo window stays in the chosen view
        afterwards (the model itself is not changed). Use DEFAULT for a 3D overview, FRONT/TOP/RIGHT to check positions.
        width, height: image size in pixels, {MinSizeText}, default 800 × 600.
        path: also save the PNG in the work folder (relative path ending in .png); leave empty to only return it.
        An existing file is refused unless overwrite is true.
        The model is shown and made active in Creo for the picture. Nothing is saved.
        Drawings (.drw): the image shows the current sheet as printed (frame, title block, views), keeping the sheet's
        proportions inside width × height (e.g. width 700, height 990 for a portrait A-size sheet). view: a drawing
        view name (e.g. top_2) crops the image to that view and its dimensions; use it to check each view after
        placing a few dimensions, and the whole sheet at the end. Small sizes (e.g. 600 × 450) are enough per view.
        Returns the image, plus model, view, width, height, path, available_views and warnings.
        """)]
    public Task<CallToolResult> ExportImage(
        [Description(ModelArg)] string? model = null,
        [Description("Saved view name, e.g. FRONT (parts, assemblies); a drawing view, e.g. top_2 (drawings). Leave empty for the current orientation or the whole sheet.")] string? view = null,
        [Description($"Width in pixels, {MinSizeText}. Default 800.")] int width = 800,
        [Description($"Height in pixels, {MinSizeText}. Default 600.")] int height = 600,
        [Description("Optional PNG file relative to the work folder, e.g. out/bracket.png. Leave empty to only return the image.")] string? path = null,
        [Description("True to replace an existing PNG file. Default false.")] bool overwrite = false,
        CancellationToken ct = default)
    {
        return RunImage();

        async Task<CallToolResult> RunImage()
        {
            ImageResult? result = null;
            var call = await runner.RunAsync("export_image", async () =>
            {
                CheckSize(width, "width");
                CheckSize(height, "height");
                result = await backend.ExportImageAsync(model, string.IsNullOrWhiteSpace(view) ? null : view.Trim(), width, height,
                    string.IsNullOrWhiteSpace(path) ? null : path, overwrite, ct).ConfigureAwait(false);
                return result;
            }).ConfigureAwait(false);
            if (call.IsError != true && result is { Png.Length: > 0 })
            {
                call.Content.Add(ImageContentBlock.FromBytes(result.Png, "image/png"));
            }
            return call;
        }
    }

    private const string MinSizeText = "100–2000";

    private static void CheckSize(int value, string name)
    {
        if (value is < MinSize or > MaxSize)
        {
            throw new CreoException(ErrorCode.InvalidArgument, $"{name} {value} is out of range.",
                $"Use {MinSize}–{MaxSize} pixels, e.g. 800 × 600.");
        }
    }
}
