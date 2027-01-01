using CreoMcp.Core.Dto;

namespace CreoMcp.Core;

/// <summary>
/// All Creo work goes through this interface. MCP tools never call the VB API
/// or TOOLKIT directly. Implementations report expected failures with <see cref="Errors.CreoException"/>.
/// </summary>
/// <remarks>
/// Grown one tool group per milestone. Methods return plain DTOs, never COM objects.
/// Model names are file names with extension ("piston.prt"); paths are relative to the work folder.
/// </remarks>
public interface ICreoBackend : IDisposable
{
    /// <summary>Short backend name, e.g. "vbapi".</summary>
    string Name { get; }

    // ---- session

    /// <summary>Connection state. Does not throw when Creo is not running; returns Connected = false with a hint.</summary>
    Task<CreoStatus> GetStatusAsync(CancellationToken ct);

    /// <summary>Drops the current connection (if any) and connects again.</summary>
    Task<CreoStatus> ReconnectAsync(CancellationToken ct);

    // ---- models

    /// <summary>All models in the Creo session.</summary>
    Task<ModelList> ListOpenModelsAsync(CancellationToken ct);

    /// <summary>Opens a model file from the work folder (path relative to it), displays it and makes it active.</summary>
    Task<ModelResult> OpenModelAsync(string path, CancellationToken ct);

    /// <summary>Makes a model that is already in session the active one (displays it if needed).</summary>
    Task<ModelResult> ActivateModelAsync(string fileName, CancellationToken ct);

    /// <summary>
    /// Creates a new part as a copy of a template part, in the work folder root, and makes it active.
    /// <paramref name="template"/> null means the configured default template.
    /// </summary>
    Task<ModelResult> NewPartFromTemplateAsync(string name, string? template, CancellationToken ct);

    /// <summary>Closes the model's window and removes it from the session. Refuses unsaved changes unless discardChanges.</summary>
    Task<CloseResult> CloseModelAsync(string fileName, bool discardChanges, CancellationToken ct);

    // ---- structure, read-only. model null = the active model. Read-only works on any open model.

    /// <summary>Features in model tree order. includeHidden also lists internal construction features.</summary>
    Task<FeatureList> ListFeaturesAsync(string? model, bool includeHidden, CancellationToken ct);

    /// <summary>Datum planes, axes, coordinate systems, points, and up to maxSurfaces solid surfaces (largest first).</summary>
    Task<ReferenceList> ListReferencesAsync(string? model, int maxSurfaces, CancellationToken ct);

    /// <summary>Parameters of the model, or of one feature when featureId is given.</summary>
    Task<ParameterList> GetParametersAsync(string? model, int? featureId, CancellationToken ct);

    /// <summary>Driving dimensions of the model, or of one feature when featureId is given.</summary>
    Task<DimensionList> ListDimensionsAsync(string? model, int? featureId, CancellationToken ct);

    /// <summary>Type, units, material, mass properties, bounding box and feature counts.</summary>
    Task<ModelInfo> GetModelInfoAsync(string? model, CancellationToken ct);

    /// <summary>
    /// What the drawing library compares: box, holes, features and outer cylinders of a part (model may also be a drawing of
    /// it). Read-only. NOT_SUPPORTED_BY_BACKEND for assemblies and for parts that are not in mm.
    /// </summary>
    Task<DrawingLibrary.RawPart> GetPartFactsAsync(string? model, CancellationToken ct);

    // ---- regeneration and output

    /// <summary>
    /// Regenerates a model in the work folder. Throws REGEN_FAILED (with the first failed feature's id) when any
    /// feature fails; the model stays in session with the failed features.
    /// </summary>
    Task<RegenResult> RegenerateAsync(string? model, CancellationToken ct);

    /// <summary>
    /// Exports a part or assembly to STEP. path is relative to the work folder (null = "&lt;model name&gt;.stp"); it is
    /// checked with <see cref="Paths.OutputFiles.Prepare"/> before Creo is called.
    /// </summary>
    Task<ExportResult> ExportStepAsync(string? model, string? path, bool overwrite, CancellationToken ct);

    /// <summary>Exports a drawing to PDF (all sheets in one file) or DXF in the work folder.</summary>
    Task<ExportResult> ExportDrawingAsync(string? model, string format, string? path, bool overwrite, CancellationToken ct);

    /// <summary>
    /// Renders the model's window to a PNG of width × height pixels. view null keeps the window's orientation;
    /// otherwise the window is switched to that saved view (and stays in it). path (relative to the
    /// work folder, checked like export_step) also writes the PNG to disk; null only returns it.
    /// </summary>
    Task<ImageResult> ExportImageAsync(string? model, string? view, int width, int height, string? path, bool overwrite, CancellationToken ct);

    // ---- changes. Only models in the work folder. Each change regenerates; on REGEN_FAILED it is undone first.

    /// <summary>Sets a dimension (symbol like "d9", or its id as text) and regenerates. featureId, if given, must own it.</summary>
    Task<ChangeResult> SetDimensionAsync(string? model, int? featureId, string dimension, double value, CancellationToken ct);

    /// <summary>Sets a model (or feature) parameter, keeping its type; create adds it when missing. Regenerates parts and assemblies.</summary>
    Task<ChangeResult> SetParameterAsync(string? model, int? featureId, string name, ParameterInput value, bool create, CancellationToken ct);

    /// <summary>Suppresses a feature (and its children) and regenerates.</summary>
    Task<ChangeResult> SuppressFeatureAsync(string? model, int featureId, CancellationToken ct);

    /// <summary>Resumes a suppressed feature (and its suppressed parents) and regenerates.</summary>
    Task<ChangeResult> ResumeFeatureAsync(string? model, int featureId, CancellationToken ct);

    /// <summary>Deletes a feature (and its children) and regenerates. Cannot be undone except by closing without saving.</summary>
    Task<ChangeResult> DeleteFeatureAsync(string? model, int featureId, CancellationToken ct);

    /// <summary>
    /// The only call that writes a model to disk. name null saves a new version in place; a new name
    /// renames the model in session and saves it next to the old file (FILE_EXISTS for an existing name unless overwrite).
    /// </summary>
    Task<SaveResult> SaveModelAsync(string? model, string? name, bool overwrite, CancellationToken ct);

    // ---- fallback creation

    /// <summary>The UDFs in the work folder's udf folder that have a description file (prompts, variant dimensions).</summary>
    Task<UdfList> ListUdfsAsync(CancellationToken ct);

    /// <summary>
    /// Places a UDF from the work folder's udf folder in a part or assembly of the work folder, checked against its
    /// description file first, and regenerates. Returns the created features and their dimensions.
    /// </summary>
    Task<PlaceUdfResult> PlaceUdfAsync(string? model, PlaceUdfInput input, CancellationToken ct);

    /// <summary>Creates a new assembly as a copy of a template assembly, in the work folder root, and makes it active.</summary>
    Task<ModelResult> NewAssemblyFromTemplateAsync(string name, string? template, CancellationToken ct);

    /// <summary>
    /// Creates a drawing of an open part or assembly (model, default the active one) from a drawing template, displays
    /// it and places views (standard, front or none) at an automatic or given scale. Nothing is saved.
    /// </summary>
    Task<NewDrawingResult> NewDrawingFromTemplateAsync(string? model, string? name, string? template, string? views,
                                                       double? scale, string? frontView, CancellationToken ct);

    /// <summary>Title block fields, notes added by this server, and shown dimensions of a drawing.</summary>
    Task<DrawingAnnotations> ListDrawingAnnotationsAsync(string? model, CancellationToken ct);

    /// <summary>Adds a free note at a sheet position (sheet units from the lower-left corner).</summary>
    Task<DrawingNoteResult> AddDrawingNoteAsync(string? model, string text, double[] position, CancellationToken ct);

    /// <summary>Removes a note this server added.</summary>
    Task<RemoveNoteResult> RemoveDrawingNoteAsync(string? model, IReadOnlyList<int> noteIds, CancellationToken ct);

    /// <summary>Shows the drawn model's dimensions in the drawing views (largest view first, or one named view).</summary>
    Task<ShowDimensionsResult> ShowModelDimensionsAsync(string? model, string? view, IReadOnlyList<string>? dimensions, CancellationToken ct);

    /// <summary>Calls any VB API member on an object of a model in the test folder (test mode only).</summary>
    Task<ApiCallResult> ApiCallAsync(string? model, string path, Generic.ApiArg? value, CancellationToken ct);

    /// <summary>The drawing's views: display style, dimensions, and whether the view is empty.</summary>
    Task<DrawingViewList> ListDrawingViewsAsync(string? model, CancellationToken ct);

    /// <summary>Sets the display style and/or tangent edge style of drawing views (all views when none are named).</summary>
    Task<ViewDisplayResult> SetViewDisplayAsync(string? model, IReadOnlyList<string>? views, string? style, string? tangentEdges, CancellationToken ct);

    /// <summary>Deletes the named views, or with emptyOnly every view that carries nothing.</summary>
    Task<DeleteViewsResult> DeleteDrawingViewsAsync(string? model, IReadOnlyList<string>? views, bool emptyOnly, CancellationToken ct);

    /// <summary>Shows the model's own datum axes in drawing views (Show Model Annotations → Datums).</summary>
    Task<ShowAxesResult> ShowModelAxesAsync(string? model, string? view, bool includeDatumAxes, CancellationToken ct);

    /// <summary>Shows the notes of the model's hole features in the views that see the holes as circles.</summary>
    Task<ShowHoleNotesResult> ShowHoleNotesAsync(string? model, string? view, CancellationToken ct);

    /// <summary>Moves a note of the drawing; a leader stays on its hole.</summary>
    Task<MoveNoteResult> MoveDrawingNoteAsync(string? model, int noteId, double[] position, CancellationToken ct);

    /// <summary>Makes drawing dimensions for the holes' positions in the views that show them open.</summary>
    Task<HolePositionsResult> AddHolePositionDimensionsAsync(string? model, string? view, string? fromX, string? fromY, CancellationToken ct);

    /// <summary>Measures everything from one corner of the part. keep: symbols that stay as they are.</summary>
    Task<BaseDimensionsResult> DimensionFromBaseAsync(string? model, string? view, string? fromX, string? fromY, IReadOnlyList<string>? keep, CancellationToken ct);

    /// <summary>Dimensions the 45° chamfers in the drawing, with "x45°" behind the value.</summary>
    Task<ChamferDimensionsResult> DimensionChamfersAsync(string? model, string? view, CancellationToken ct);

    /// <summary>Adds a view projected from another one.</summary>
    Task<AddViewResult> AddProjectedViewAsync(string? model, string side, string? parent, double gap, CancellationToken ct);

    /// <summary>
    /// Moves all views of the sheet as one block, with their dimensions and notes: to the middle of the free area, or by
    /// <paramref name="offset"/> [dx, dy] in sheet mm.
    /// </summary>
    Task<CenterViewsResult> CenterDrawingViewsAsync(string? model, double[]? offset, CancellationToken ct);

    /// <summary>Draws centerlines for the drawn part's holes and cylinders (detail lines in the centerline font).</summary>
    Task<CenterLinesResult> AddCenterLinesAsync(string? model, string? view, CancellationToken ct);

    /// <summary>Removes centerlines made by add_center_lines.</summary>
    Task<RemoveCenterLinesResult> RemoveCenterLinesAsync(string? model, IReadOnlyList<int> ids, CancellationToken ct);

    /// <summary>Members of a VB API type from the interop metadata (no Creo needed), or a name search.</summary>
    Task<ApiTypeInfo> DescribeApiAsync(string? type, string? search, CancellationToken ct);

    /// <summary>Reads along a path of allowlisted read-only VB API members (vbapi_get).</summary>
    Task<ApiGetResult> ApiGetAsync(string? model, string path, int offset, int limit, CancellationToken ct);

    /// <summary>Hides shown dimensions from the drawing (the model keeps them; show_model_dimensions brings them back).</summary>
    Task<HideDimensionsResult> HideDrawingDimensionsAsync(string? model, IReadOnlyList<string> dimensions, CancellationToken ct);

    /// <summary>Moves a shown dimension's text to a sheet position.</summary>
    Task<MoveDimensionResult> MoveDrawingDimensionAsync(string? model, string dimension, double[] position, CancellationToken ct);

    /// <summary>Moves several shown dimensions at once (all checked before any is moved).</summary>
    Task<ArrangeDimensionsResult> MoveDrawingDimensionsAsync(string? model, IReadOnlyList<DimensionPositionInput> moves, CancellationToken ct);

    /// <summary>Lays out the shown dimensions beside their views (one view or all).</summary>
    Task<ArrangeDimensionsResult> ArrangeDrawingDimensionsAsync(string? model, string? view, CancellationToken ct);

    /// <summary>Creo's own Cleanup Dimensions on the shown dimensions (one view or all), by default after our own layout.</summary>
    Task<ArrangeDimensionsResult> CleanupDrawingDimensionsAsync(string? model, string? view, double? offset, double? increment, bool arrangeFirst, CancellationToken ct);

    /// <summary>
    /// Adds a part or assembly from the work folder (path relative to it) to an assembly of the work folder with the given
    /// constraints, and regenerates.
    /// </summary>
    Task<AssembleResult> AssembleComponentAsync(string? assembly, string component, IReadOnlyList<ConstraintInput> constraints, CancellationToken ct);

    /// <summary>Global interference of the assembly's solid components. Read-only.</summary>
    Task<InterferenceResult> InterferenceCheckAsync(string? assembly, CancellationToken ct);

    /// <summary>Runs a mapkey from mapkeys.pro in the work folder (last-resort fallback; Creo reports no result).</summary>
    Task<MapkeyResult> RunMapkeyAsync(string name, CancellationToken ct);
}
