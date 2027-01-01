namespace CreoMcp.Core.Dto;

// ---- UDF

/// <summary>The UDFs the server can place: the .gph files in the work folder's "udf" folder with their description file.</summary>
public sealed record UdfList
{
    /// <summary>The UDF folder, relative to the work folder ("udf").</summary>
    public required string Folder { get; init; }
    public required IReadOnlyList<UdfInfo> Udfs { get; init; }
    public IReadOnlyList<string>? Warnings { get; init; }
}

/// <summary>One placeable UDF, from its description file (udf/&lt;name&gt;.json).</summary>
public sealed record UdfInfo
{
    /// <summary>Name to pass to place_udf, e.g. "hole_quadrant".</summary>
    public required string Name { get; init; }
    public string? Description { get; init; }
    /// <summary>The references the UDF asks for, in Creo's prompt order. Every one must be given to place_udf.</summary>
    public required IReadOnlyList<UdfReferenceSpec> References { get; init; }
    /// <summary>Dimensions that can be set while placing (variant_dimensions in place_udf).</summary>
    public IReadOnlyList<UdfVariantSpec>? VariantDimensions { get; init; }
    /// <summary>Default scale: same_dims (keep the numbers in model units), same_size (keep the physical size) or a factor.</summary>
    public string? Scale { get; init; }
    /// <summary>True when place_udf needs a quadrant point.</summary>
    public bool QuadrantRequired { get; init; }
    /// <summary>The length unit the UDF was made in, e.g. inch.</summary>
    public string? LengthUnit { get; init; }
    /// <summary>Hints for using the UDF, e.g. which created dimension is the diameter.</summary>
    public IReadOnlyList<string>? Notes { get; init; }
}

public sealed record UdfReferenceSpec
{
    /// <summary>The prompt text the UDF was defined with; the key in place_udf's references.</summary>
    public required string Prompt { get; init; }
    public string? Description { get; init; }
    /// <summary>Expected reference kind: surface, datum_plane, plane (surface or datum plane), axis, edge, csys, point; null = any.</summary>
    public string? Type { get; init; }
}

public sealed record UdfVariantSpec
{
    /// <summary>The dimension name the UDF was defined with, e.g. d11; the key in place_udf's variant_dimensions.</summary>
    public required string Name { get; init; }
    public string? Description { get; init; }
    public double? Default { get; init; }
}

/// <summary>Input of place_udf after the tool layer has read it.</summary>
public sealed record PlaceUdfInput
{
    public required string Udf { get; init; }
    /// <summary>Prompt → reference string (datum:NAME, csys:NAME, geom:surface:ID, ...).</summary>
    public required IReadOnlyDictionary<string, string> References { get; init; }
    public IReadOnlyDictionary<string, double>? VariantDimensions { get; init; }
    /// <summary>same_dims, same_size, or a positive factor as text; null = the UDF's default.</summary>
    public string? Scale { get; init; }
    /// <summary>A point (x, y, z in model coordinates) on the side where the UDF goes, for UDFs that ask for a quadrant.</summary>
    public IReadOnlyList<double>? Quadrant { get; init; }
}

public sealed record PlaceUdfResult
{
    public required string Model { get; init; }
    public required string Udf { get; init; }
    /// <summary>Id of the group feature that holds the UDF's features (the first of FeatureIds).</summary>
    public required int GroupId { get; init; }
    /// <summary>The features the placement created, in tree order (the undo information: features to remove).</summary>
    public required IReadOnlyList<FeatureInfo> Features { get; init; }
    /// <summary>The dimensions of the created features: change them with set_dimension.</summary>
    public required IReadOnlyList<DimensionInfo> Dimensions { get; init; }
    public required RegenResult Regen { get; init; }
    public UndoCall? Undo { get; init; }
    public IReadOnlyList<string>? Warnings { get; init; }
}

// ---- assembly

/// <summary>One placement constraint from the AI.</summary>
public sealed record ConstraintInput
{
    /// <summary>mate, mate_offset, align, align_offset, insert, orient, csys, tangent, point_on_surface, edge_on_surface, default, fix, ...</summary>
    public required string Type { get; init; }
    /// <summary>Reference in the assembly: datum:ASM_TOP, csys:ASM_DEF_CSYS, or one in a placed component: comp:40/datum:TOP.</summary>
    public string? AssemblyRef { get; init; }
    /// <summary>Reference in the new component: datum:TOP, csys:CS0, geom:surface:271.</summary>
    public string? ComponentRef { get; init; }
    /// <summary>Distance for mate_offset / align_offset (model units).</summary>
    public double? Offset { get; init; }
}

public sealed record AssembleResult
{
    public required string Assembly { get; init; }
    /// <summary>File name of the placed model, e.g. plate.prt.</summary>
    public required string Component { get; init; }
    /// <summary>Feature id of the new component in the assembly; use it as comp:&lt;id&gt;/... in later references.</summary>
    public required int ComponentId { get; init; }
    public required int ConstraintCount { get; init; }
    /// <summary>False when the constraints do not fix the component in all directions (it is then packaged).</summary>
    public required bool FullyConstrained { get; init; }
    /// <summary>Origin of the component's coordinate system in assembly coordinates.</summary>
    public IReadOnlyList<double>? Origin { get; init; }
    public required RegenResult Regen { get; init; }
    public UndoCall? Undo { get; init; }
    public IReadOnlyList<string>? Warnings { get; init; }
}

public sealed record InterferenceResult
{
    public required string Assembly { get; init; }
    public required bool Interferes { get; init; }
    public required IReadOnlyList<InterferencePair> Pairs { get; init; }
    /// <summary>Sum of the pair volumes, in length_unit³.</summary>
    public required double TotalVolume { get; init; }
    public string? LengthUnit { get; init; }
    public IReadOnlyList<string>? Warnings { get; init; }
}

public sealed record InterferencePair
{
    public required ComponentRef First { get; init; }
    public required ComponentRef Second { get; init; }
    /// <summary>Volume of the overlap; null when Creo cannot compute it.</summary>
    public double? Volume { get; init; }
}

public sealed record ComponentRef
{
    public required string Model { get; init; }
    /// <summary>Component feature ids from the top assembly down, e.g. [40] or [12, 7] for a part in a subassembly.</summary>
    public required IReadOnlyList<int> Path { get; init; }
}

// ---- mapkeys

public sealed record MapkeyResult
{
    public required string Name { get; init; }
    public string? Label { get; init; }
    /// <summary>The active model after the macro ran (null when none).</summary>
    public string? ActiveModel { get; init; }
    /// <summary>Feature count of the active model before and after, when it stayed the same model.</summary>
    public int? FeatureCountBefore { get; init; }
    public int? FeatureCountAfter { get; init; }
    public IReadOnlyList<string>? Warnings { get; init; }
}
