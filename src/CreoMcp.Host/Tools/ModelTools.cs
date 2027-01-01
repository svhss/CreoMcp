using System.ComponentModel;
using CreoMcp.Core;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace CreoMcp.Host.Tools;

/// <summary>Model tools: open, list, activate, create from template, close.</summary>
[McpServerToolType]
public sealed class ModelTools(ICreoBackend backend, ToolRunner runner, ProfileText profile)
{
    private const string ModelFields = """
        Each model has: file_name (use it to name the model in other tools, e.g. piston.prt), name, type
        (part/assembly/drawing), path (relative to the work folder when inside it), in_work_folder (only such
        models may be changed or saved), is_modified, displayed, active, units.
        """;

    [McpServerTool(Name = "list_open_models", Title = "List open models", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description($"""
        Lists all models in the Creo session, including models the user opened, and says which one is active.
        Use it to find the file_name of a model before calling activate_model or close_model.
        {ModelFields}
        """)]
    public Task<CallToolResult> ListOpenModels(CancellationToken ct)
        => runner.RunAsync("list_open_models", () => backend.ListOpenModelsAsync(ct));

    [McpServerTool(Name = "open_model", Title = "Open a model", ReadOnly = false, Idempotent = true, OpenWorld = false)]
    [Description($"""
        Opens a part (.prt), assembly (.asm) or drawing (.drw) file from the work folder, shows it in a Creo window
        and makes it the active model. Most other tools work on the active model.
        path: file name or path relative to the work folder, e.g. "bracket.prt" or "parts/bracket.prt".
        Do not add a version number; the newest version (bracket.prt.3) is opened automatically.
        Files outside the work folder are refused: ask the user to copy them into the work folder.
        If the model is already open it is just made active. Creo holds only one model per name: if a model with
        the same file name from another folder is open, the call is refused; close that one first.
        Opening does not change or save anything.
        Returns the model (see below) and warnings (for example features that failed on retrieval).
        {ModelFields}
        """)]
    public Task<CallToolResult> OpenModel(
        [Description("File name or path relative to the work folder, e.g. bracket.prt or parts/bracket.prt.")] string path,
        CancellationToken ct)
        => runner.RunAsync("open_model", () => backend.OpenModelAsync(path, ct));

    [McpServerTool(Name = "activate_model", Title = "Activate an open model", ReadOnly = false, Idempotent = true, OpenWorld = false)]
    [Description($"""
        Makes a model that is already open in Creo the active model (shows its window). Use it to switch between
        open models; use open_model for a model that is not open yet.
        name: the file_name from list_open_models, e.g. piston.prt. A name without extension works when it is unique.
        {ModelFields}
        """)]
    public Task<CallToolResult> ActivateModel(
        [Description("File name of an open model, e.g. piston.prt (see list_open_models).")] string name,
        CancellationToken ct)
        => runner.RunAsync("activate_model", () => backend.ActivateModelAsync(name, ct));

    [McpServerTool(Name = "new_part_from_template", Title = "New part from template", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description($"""
        Creates a new part as a copy of a template part and makes it the active model. The template gives the
        start datums (planes, coordinate system), units and parameters.
        name: new part name without folder, 1–31 characters (letters, digits, '_' or '-'), e.g. bracket_01.
        The ".prt" extension is optional. The part is created in the work folder root. Fails with FILE_EXISTS
        if a file or open model with that name exists: then choose another name.
        template: optional template name (without folder). Templates are searched in the work folder's
        "templates" folder, then in the configured template folders. Omit it to use the default template
        (normally PTC's solid_part_mmks_abs: datum planes TOP, FRONT, RIGHT through the origin, one coordinate
        system, units mm-kg-s; no solid features).
        If the template is not found, the error lists the available templates.
        The new file is written once to the work folder when it is created; later changes are saved only with save_model.
        {ModelFields}
        """)]
    public Task<CallToolResult> NewPartFromTemplate(
        [Description("New part name, e.g. bracket_01.")] string name,
        [Description("Template part name, e.g. solid_part_mmks_abs. Omit for the default template.")] string? template = null,
        CancellationToken ct = default)
        => runner.RunAsync("new_part_from_template", () => backend.NewPartFromTemplateAsync(name, template, ct));

    [McpServerTool(Name = "new_assembly_from_template", Title = "New assembly from template", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description($"""
        Creates a new, empty assembly as a copy of a template assembly and makes it the active model. Add parts to it
        with assemble_component.
        name: new assembly name without folder, 1–31 characters (letters, digits, '_' or '-'), e.g. station_01.
        The ".asm" extension is optional. It is created in the work folder root; FILE_EXISTS if the name is taken.
        template: optional template assembly name, searched like part templates. Omit it for the default
        mmks_asm_design_abs: datum planes ASM_RIGHT, ASM_TOP, ASM_FRONT and csys ASM_DEF_CSYS, units mm-kg-s.
        The new file is written once to the work folder; later changes are saved only with save_model.
        {ModelFields}
        """)]
    public Task<CallToolResult> NewAssemblyFromTemplate(
        [Description("New assembly name, e.g. station_01.")] string name,
        [Description("Template assembly name, e.g. mmks_asm_design_abs. Omit for the default.")] string? template = null,
        CancellationToken ct = default)
        => runner.RunAsync("new_assembly_from_template", () => backend.NewAssemblyFromTemplateAsync(name, template, ct));

    [McpServerTool(Name = "new_drawing_from_template", Title = "New drawing from template", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description($$"""
        Creates a 2D drawing (.drw) of an open part or assembly from a drawing template, shows it in Creo, and places
        the views. Use it when the user asks for a drawing of a model.
        For a part, call find_similar_drawings first: it shows how the user's own drawings of similar parts look (sheet,
        scale, views, dimensions). Without a library it says so; then go on without.
        model: file name of the open part or assembly to draw (default: the active model). It may be a model outside
        the work folder: it is only read, never changed.
        name: drawing name without extension; default the model's name (bracket.prt -> bracket.drw). FILE_EXISTS if
        a file in the work folder root or an open model has that name.
        template: drawing template name without folder (default: the configured one). It gives the sheet size and the
        format (frame and title block). Company templates are found in the configured template
        folders; if the name is not found, the error lists the available templates.
        views: standard (default) = front view, the projection beside it and the projection under it, placed by Creo's
        projection convention (first angle: the left view goes to the right, the top view goes below);
        front = only the front view; none = only the template. If the template places views itself, none are added.
        scale: optional factor (0.5 = 1:2, 2 = 2:1). Default: the largest ISO scale (1:1, 1:2, 1:5, 2:1, ...) at which
        the views fit the sheet above the title block. The sheet scale is set to it, so the title block shows it.
        front_view: optional saved view of the model to use as the front orientation (see export_image's
        available_views, e.g. FRONT or ELöL; case and accents do not matter). Default: X to the right, Y up.
        When the user has a profile with standing preferences, it follows the result as a second text: follow it.
        Returns: model (the drawing), drawing_model, template, format, sheet (width, height, unit, orientation),
        scale and scale_text, views (name, role front/side/below/template, center and size on the sheet in sheet units
        from the lower-left corner), undo, warnings (template problems, views past the sheet edge, model outside the
        work folder).
        The drawing is NOT saved: look at it with export_image (model: the .drw), then save it with save_model
        (model: the .drw) when the user agrees. To throw it away use the undo call (close_model with discard_changes).
        Title block: its fields (drawing number, name, designer, ...) come from the model's parameters and are filled
        only now, when the drawing is made. Set them on the model first (set_parameter with create: true; see
        list_drawing_annotations for the field names a template uses).
        Next steps: show_model_dimensions, move_drawing_dimension, add_drawing_note, list_drawing_annotations.
        Common mistakes: passing the .drw as model; setting title block parameters after making the drawing (the field
        then keeps showing &NAME: make the drawing again); choosing a scale so large that views reach past the sheet
        edge (read the warnings).
        """)]
    public Task<CallToolResult> NewDrawingFromTemplate(
        [Description("File name of the open part or assembly to draw, e.g. bracket.prt. Omit for the active model.")] string? model = null,
        [Description("Drawing name, e.g. bracket. Omit to use the model's name.")] string? name = null,
        [Description("Drawing template name, e.g. a4_drawing or a3_drawing. Omit for the configured default.")] string? template = null,
        [Description("standard (front + 2 projections, default), front, or none.")] string? views = null,
        [Description("Scale factor, e.g. 0.5 for 1:2. Omit for the largest ISO scale that fits.")] double? scale = null,
        [Description("Saved view of the model to use as the front orientation, e.g. FRONT. Omit for X right, Y up.")] string? front_view = null,
        CancellationToken ct = default)
        => runner.RunAsync("new_drawing_from_template", () => backend.NewDrawingFromTemplateAsync(model, name, template, views, scale, front_view, ct), profile.Content());

    [McpServerTool(Name = "close_model", Title = "Close a model", ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("""
        Closes the model's window and removes the model from the Creo session. The file on disk is not changed.
        Use it to clean up models you opened or created and no longer need.
        name: the file_name from list_open_models, e.g. piston.prt.
        A model with unsaved changes is refused unless discard_changes is true; then the changes are lost.
        Never discard changes without the user's agreement. Changes to models outside the work folder, and to
        models never saved to a file, are never discarded. A part used by an open assembly cannot be closed before
        the assembly.
        Returns file_name and discarded_changes.
        """)]
    public Task<CallToolResult> CloseModel(
        [Description("File name of an open model, e.g. piston.prt.")] string name,
        [Description("True to close even with unsaved changes (they are lost). Default false.")] bool discard_changes = false,
        CancellationToken ct = default)
        => runner.RunAsync("close_model", () => backend.CloseModelAsync(name, discard_changes, ct));
}
