using System.ComponentModel;
using CreoMcp.Core;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace CreoMcp.Host.Tools;

/// <summary>Read-only structure tools: features, references, parameters, dimensions, model info.</summary>
[McpServerToolType]
public sealed class StructureTools(ICreoBackend backend, ToolRunner runner)
{
    private const string ModelArg = "File name of an open model, e.g. piston.prt. Leave empty for the active model.";
    private const string ReadOnlyNote = "Read-only: works on any open model, also models outside the work folder, and changes nothing.";

    [McpServerTool(Name = "list_features", Title = "List features", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description($"""
        Lists the features of a part or assembly in model tree order (the order Creo regenerates them).
        Use it to explain how a model is built, to find feature IDs for list_dimensions and get_parameters,
        and to find failed or suppressed features.
        Each feature has: id (use it in other tools), name (e.g. EXTRUDE_1, TOP), number (regeneration order,
        null when suppressed), type (PROTRUSION = adds material, CUT = removes material, HOLE, ROUND, CHAMFER,
        DATUM_PLANE, DATUM_AXIS, COORD_SYS, COMPONENT in assemblies, ...), subtype (e.g. Extrude, Revolve),
        status (active, suppressed, unregenerated = failed or after a failed feature), visible, parents (IDs of the
        features it depends on), children (IDs of listed features that depend on it: check them before a delete,
        suppress or big change), component (file name, for assembly components).
        failed_feature_ids lists features that failed regeneration.
        include_hidden: also list internal construction features (rarely needed).
        {ReadOnlyNote}
        """)]
    public Task<CallToolResult> ListFeatures(
        [Description(ModelArg)] string? model = null,
        [Description("True to include internal construction features. Default false.")] bool include_hidden = false,
        CancellationToken ct = default)
        => runner.RunAsync("list_features", () => backend.ListFeaturesAsync(model, include_hidden, ct));

    [McpServerTool(Name = "list_references", Title = "List references", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description($"""
        Lists the geometry of a part or assembly that can be referenced: datum planes, datum axes, coordinate
        systems, datum points, and the largest solid surfaces. Use it before you reason about positions,
        directions or sizes; never guess a reference.
        Each item has a ref string to use in other tools: datum:TOP, datum:A_1, csys:PRT_CSYS_DEF, or
        geom:surface:123 for a surface. Prefer named datums: surface IDs are valid only until the model changes.
        Coordinates are in length_unit, in the model's own coordinate system; vectors are unit vectors [x, y, z].
        datum_planes: origin (a point on the plane, not its visible center) and normal.
        axes: origin and direction when the axis runs through a cylinder (holes, shafts; radius only when the axis
        knows its own cylinder); Creo gives no geometry for free datum axes.
        surfaces: kind (plane, cylinder, ...), area, center (center of the surface's bounding box, not always on
        the surface), normal (planes, pointing out of the material), radius and axis_direction (cylinders),
        feature_id/feature_name (the feature that made it). Sorted by area, largest first; surface_count is the total.
        Creo splits one cylinder into several faces (a hole is normally two half-cylinder faces), so do NOT count
        holes from surfaces. Use these instead:
        cylinders: whole cylinders merged from those faces: kind (hole = material outside, full circle: hole or
        bore; boss = shaft, pin, outer cylinder; partial_concave = inner fillet or slot end; partial_convex = outer
        round), diameter, start/end (axis points), direction, length, sweep_deg, surfaces (the face refs),
        axis_group (same number = same axis line, e.g. the drill and counterbore of one hole, or a tube's bore and
        outside).
        holes: the hole count you can trust: touching coaxial hole cylinders joined into one hole, with diameter
        (smallest step = drill), steps (diameters along direction, e.g. [15, 9] for a counterbore), start, end,
        length. A tube's bore is a hole too.
        max_surfaces: how many surfaces to return (default 40, max 500, 0 for none). cylinders and holes are
        always returned in full (cylinders up to 300).
        {ReadOnlyNote}
        """)]
    public Task<CallToolResult> ListReferences(
        [Description(ModelArg)] string? model = null,
        [Description("How many solid surfaces to return, largest first. Default 40, max 500, 0 for none.")] int max_surfaces = 40,
        CancellationToken ct = default)
        => runner.RunAsync("list_references", () => backend.ListReferencesAsync(model, max_surfaces, ct));

    [McpServerTool(Name = "get_parameters", Title = "Get parameters", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description($"""
        Lists the parameters of a model (for example DESCRIPTION, PART_NUMBER, MATERIAL), or of one feature
        when feature_id is given (feature IDs come from list_features).
        Each parameter has: name, type (string, integer, real, boolean, note, not_set), value, units (real values
        with a unit), description, relation_driven (true when a relation sets the value, so changing it has no
        lasting effect), designated (shared with PDM/Windchill).
        {ReadOnlyNote}
        """)]
    public Task<CallToolResult> GetParameters(
        [Description(ModelArg)] string? model = null,
        [Description("Feature ID from list_features to get that feature's parameters. Leave empty for model parameters.")] int? feature_id = null,
        CancellationToken ct = default)
        => runner.RunAsync("get_parameters", () => backend.GetParametersAsync(model, feature_id, ct));

    [McpServerTool(Name = "list_dimensions", Title = "List dimensions", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description($"""
        Lists the driving dimensions of a part or assembly, or of one feature when feature_id is given.
        Use it to find a dimension (for example the depth of EXTRUDE_1) and its current value.
        Each dimension has: id, symbol (e.g. d12), value (in length_unit; angular dimensions in degrees), type
        (linear, radial, diameter, angular), feature_id and feature_name (the feature it belongs to),
        relation_driven (true when a relation sets the value: changing it has no lasting effect).
        Dimension names in Creo are only symbols (d0, d1, ...): use feature_name, type and value to tell them apart,
        and check with list_references when unsure which one is which. A diameter dimension of an extrude can be
        the outside or the bore: compare with list_references cylinders (kind boss or hole).
        Pattern members and UDF group heads may hold placeholder dimensions Creo cannot read: those are left out
        with a warning; change the pattern leader's or the member feature's dimension instead.
        {ReadOnlyNote}
        """)]
    public Task<CallToolResult> ListDimensions(
        [Description(ModelArg)] string? model = null,
        [Description("Feature ID from list_features to list only that feature's dimensions. Leave empty for all.")] int? feature_id = null,
        CancellationToken ct = default)
        => runner.RunAsync("list_dimensions", () => backend.ListDimensionsAsync(model, feature_id, ct));

    [McpServerTool(Name = "model_info", Title = "Model info", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description($"""
        Summary of a model: the model (file name, type, path, units), units (system, length, mass), material
        (name and density, null when none is assigned), mass_properties (volume, surface_area, density, mass,
        center_of_gravity, mass_is_real), bounding_box (min, max, size of the solid geometry, datums not included, in the length unit and the model's
        coordinate system; null for a part without solid geometry), feature_count, suppressed_feature_count, failed_feature_count, and warnings.
        mass_is_real is false when no material is assigned, or only Creo's placeholder PTC_SYSTEM_MTRL_PROPS with
        density 1: then mass equals volume;
        do not report it as a real mass. Drawings return only the model.
        {ReadOnlyNote}
        """)]
    public Task<CallToolResult> ModelInfo(
        [Description(ModelArg)] string? model = null,
        CancellationToken ct = default)
        => runner.RunAsync("model_info", () => backend.GetModelInfoAsync(model, ct));
}
