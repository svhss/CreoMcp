using System.ComponentModel;
using System.Text.Json.Serialization;
using CreoMcp.Core;
using CreoMcp.Core.Assembly;
using CreoMcp.Core.Dto;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace CreoMcp.Host.Tools;

/// <summary>Fallback creation tools: list_udfs, place_udf, assemble_component, interference_check, run_mapkey.</summary>
[McpServerToolType]
public sealed class CreationTools(ICreoBackend backend, ToolRunner runner)
{
    private const string NoDeleteNote = """
        Removing the result again needs delete_feature, which works only when Creo runs in resolve mode (not the
        default). Otherwise the only way back is close_model with discard_changes: true and opening the model again,
        which also loses every other unsaved change: ask the user first. So check the references before the call.
        """;

    [McpServerTool(Name = "list_udfs", Title = "List UDFs", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("""
        Lists the UDFs (user-defined features, Creo .gph files) that place_udf can place, from the work folder's udf
        folder. Call it before place_udf.
        Each UDF has: name, description, references (each with prompt, type and description: place_udf needs one
        reference for every prompt, keyed by the exact prompt text), variant_dimensions (names you may set while
        placing; often none), scale (default: same_dims keeps the UDF's numbers in model units, same_size keeps its
        physical size), quadrant_required (then place_udf needs a quadrant point), length_unit, notes.
        UDFs without a description file are not listed (warnings name them): the server cannot place them safely.
        """)]
    public Task<CallToolResult> ListUdfs(CancellationToken ct)
        => runner.RunAsync("list_udfs", () => backend.ListUdfsAsync(ct));

    [McpServerTool(Name = "place_udf", Title = "Place a UDF", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description($$"""
        Places a UDF (a saved group of features, e.g. a hole with its position) in a part or assembly, then regenerates.
        This is the way to add geometry until the TOOLKIT backend exists.
        udf: the name from list_udfs.
        references: one entry per prompt of the UDF: {"<prompt>": "<reference>"}, e.g.
        {"embedding surface?": "geom:surface:271", "right surface": "datum:RIGHT", "front surface": "datum:FRONT"}.
        References come from list_references (datum:NAME, csys:NAME, geom:surface:ID, geom:edge:ID, geom:axis:ID);
        never guess an id. Each must be the kind list_udfs gives for the prompt.
        variant_dimensions: optional {"<name>": value} for the UDF's variant dimensions (model units). Most UDFs have
        none: then place it and change the returned dimensions with set_dimension.
        scale: optional same_dims, same_size or a factor such as "0.5"; leave empty for the UDF's default.
        quadrant: [x, y, z] in model coordinates, on the placement surface, on the side of the references where the
        UDF should go. Needed when list_udfs says quadrant_required.
        Only models in the work folder can be changed; nothing is saved.
        Returns model, udf, group_id, features (the created features: the undo information), dimensions (their
        dimensions, for set_dimension), regen and undo. If regeneration fails, the call returns REGEN_FAILED and the
        features stay in the model.
        {{NoDeleteNote}}
        Check the result with export_image or model_info.
        """)]
    public Task<CallToolResult> PlaceUdf(
        [Description("UDF name from list_udfs, e.g. hole_quadrant.")] string udf,
        [Description("Prompt → reference, one entry for every prompt of the UDF.")] Dictionary<string, string> references,
        [Description("Optional variant dimension name → value in model units.")] Dictionary<string, double>? variant_dimensions = null,
        [Description("Optional: same_dims, same_size or a factor such as \"0.5\". Leave empty for the UDF's default.")] string? scale = null,
        [Description("Optional point [x, y, z] in model coordinates that picks the side (quadrant) where the UDF goes.")] double[]? quadrant = null,
        [Description("File name of an open part or assembly, e.g. plate.prt. Leave empty for the active model.")] string? model = null,
        CancellationToken ct = default)
        => runner.RunAsync("place_udf", () => backend.PlaceUdfAsync(model, new PlaceUdfInput
        {
            Udf = udf, References = references, VariantDimensions = variant_dimensions,
            Scale = string.IsNullOrWhiteSpace(scale) ? null : scale, Quadrant = quadrant,
        }, ct));

    /// <summary>One constraint as the AI writes it.</summary>
    public sealed record ConstraintArg
    {
        [JsonPropertyName("type")]
        [Description("Constraint type, e.g. align, mate, mate_offset, insert, csys, default.")]
        public required string Type { get; init; }

        [JsonPropertyName("assembly_ref")]
        [Description("Reference in the assembly (datum:ASM_TOP) or in a placed component (comp:40/datum:TOP).")]
        public string? AssemblyRef { get; init; }

        [JsonPropertyName("component_ref")]
        [Description("Reference in the new component, e.g. datum:TOP, csys:CS0, geom:surface:271.")]
        public string? ComponentRef { get; init; }

        [JsonPropertyName("offset")]
        [Description("Distance in model units; only for mate_offset and align_offset.")]
        public double? Offset { get; init; }
    }

    [McpServerTool(Name = "assemble_component", Title = "Assemble a component", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description($$"""
        Adds a part or subassembly to an assembly and places it with constraints, then regenerates.
        component: path of the .prt or .asm relative to the work folder, e.g. plate.prt or parts/plate.prt.
        assembly: file name of an open assembly in the work folder (leave empty for the active model). Create one
        with new_assembly_from_template.
        constraints: a list of {type, assembly_ref, component_ref, offset}. Types: {{ConstraintTypesList}}.
        assembly_ref names geometry of the assembly (datum:ASM_FRONT, csys:ASM_DEF_CSYS from list_references on the
        assembly) or of a component placed before, as comp:<component id>/<ref> (component ids are the COMPONENT feature
        ids from list_features on the assembly; the ref comes from list_references on that component's model).
        component_ref names geometry of the new component (list_references on its model; open it first if needed).
        Typical: three align constraints between the datum planes of assembly and part (RIGHT, TOP, FRONT); or one
        csys constraint between two coordinate systems; or one default constraint. Datum planes: align = same
        direction, mate = facing each other.
        The same file can be added several times. Only assemblies in the work folder can be changed; nothing is saved.
        Returns assembly, component, component_id, constraint_count, fully_constrained (false: it can still move;
        add constraints), origin (of the component's csys in assembly coordinates), regen and undo.
        All references are checked before the component is added; a constraint Creo refuses leaves the component
        in the assembly unconstrained.
        {{NoDeleteNote}}
        """)]
    public Task<CallToolResult> AssembleComponent(
        [Description("Path of the part or assembly to add, relative to the work folder, e.g. plate.prt.")] string component,
        [Description("The placement constraints, in order.")] ConstraintArg[] constraints,
        [Description("File name of an open assembly, e.g. station.asm. Leave empty for the active model.")] string? assembly = null,
        CancellationToken ct = default)
        => runner.RunAsync("assemble_component", () => backend.AssembleComponentAsync(assembly, component,
            (constraints ?? []).Select(c => new ConstraintInput { Type = c.Type, AssemblyRef = c.AssemblyRef, ComponentRef = c.ComponentRef, Offset = c.Offset }).ToList(), ct));

    /// <summary>The types of <see cref="ConstraintTypes.All"/> in words (a unit test keeps the two in step).</summary>
    internal const string ConstraintTypesList =
        "mate (two planes face each other), mate_offset (facing, at offset distance), align (two planes point the same " +
        "way and coincide, or two axes in line), align_offset (same direction, at offset), insert (two cylindrical " +
        "surfaces on one axis), orient (planes parallel, same direction), csys (two coordinate systems coincide: fixes " +
        "everything), tangent (two surfaces touch), point_on_surface, edge_on_surface, point_on_line, default (component " +
        "csys on the assembly csys; alone) and fix (stays where it is; alone)";

    [McpServerTool(Name = "interference_check", Title = "Check interference", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("""
        Checks an assembly for components whose solid geometry overlaps (global interference).
        Use it after assembling, or when the user asks whether parts collide.
        assembly: file name of an open assembly; leave empty for the active model. Works on any open assembly and
        changes nothing.
        Returns assembly, interferes, pairs (first and second: model file name and path = component ids from the top
        assembly down; volume of the overlap in length_unit³), total_volume, length_unit.
        Parts that only touch do not interfere. Parts only: does not check clearance distances.
        """)]
    public Task<CallToolResult> InterferenceCheck(
        [Description("File name of an open assembly, e.g. station.asm. Leave empty for the active model.")] string? assembly = null,
        CancellationToken ct = default)
        => runner.RunAsync("interference_check", () => backend.InterferenceCheckAsync(assembly, ct));

    [McpServerTool(Name = "run_mapkey", Title = "Run a mapkey", ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("""
        Runs a Creo mapkey (a recorded macro of menu clicks) by name. Last fallback only: use the other tools first.
        Only mapkeys in mapkeys.pro in the work folder can be run; the user writes that file. An unknown name returns
        the list of available mapkeys.
        A macro acts on the active model and Creo's user interface like the user would: it can do anything the
        mapkey does, including changes the server's safety rules would refuse. Run only a mapkey the user asked for or
        whose label clearly fits the task.
        Creo reports no result: the call returns name, label, active_model, feature_count_before and
        feature_count_after (of the active model) and a warning. Check the outcome with list_features or export_image;
        if nothing changed, Creo may show a dialog that waits for the user.
        """)]
    public Task<CallToolResult> RunMapkey(
        [Description("Mapkey name (its key sequence) from mapkeys.pro, e.g. mcp_regen.")] string name,
        CancellationToken ct = default)
        => runner.RunAsync("run_mapkey", () => backend.RunMapkeyAsync(name, ct));
}
