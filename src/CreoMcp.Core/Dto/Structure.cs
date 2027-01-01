namespace CreoMcp.Core.Dto;

// DTOs of the read-only structure tools: list_features, list_references, get_parameters, list_dimensions,
// model_info. Lengths are in the model's length unit, coordinates in the model's own coordinate system.
// Vectors and points are arrays [x, y, z].

/// <summary>One feature of a part or assembly, in model tree (regeneration) order.</summary>
public sealed record FeatureInfo
{
    /// <summary>Feature ID. Stable for the life of the model; use it in other tools.</summary>
    public required int Id { get; init; }
    /// <summary>Feature name, e.g. "EXTRUDE_1" or "TOP". Null for unnamed internal features.</summary>
    public string? Name { get; init; }
    /// <summary>Regeneration number (1-based). Null for suppressed or unregenerated features.</summary>
    public int? Number { get; init; }
    /// <summary>Creo feature type, e.g. "PROTRUSION", "CUT", "HOLE", "DATUM_PLANE", "COMPONENT".</summary>
    public required string Type { get; init; }
    /// <summary>Sub type, e.g. "Extrude" or "Revolve" for a protrusion. Null when Creo gives none.</summary>
    public string? Subtype { get; init; }
    /// <summary>active, suppressed, unregenerated (failed or after a failed feature), inactive, family_table_suppressed, simp_rep_suppressed, program_suppressed.</summary>
    public required string Status { get; init; }
    /// <summary>False for internal (construction) features; listed only with include_hidden.</summary>
    public required bool Visible { get; init; }
    /// <summary>IDs of the direct parent features.</summary>
    public IReadOnlyList<int>? Parents { get; init; }
    /// <summary>IDs of the listed features that have this one as a direct parent (they fail or go when it changes or is deleted).</summary>
    public IReadOnlyList<int>? Children { get; init; }
    /// <summary>For assembly components: the component's file name, e.g. "bolt.prt".</summary>
    public string? Component { get; init; }
}

/// <summary>Result of list_features.</summary>
public sealed record FeatureList
{
    public required string Model { get; init; }
    public required IReadOnlyList<FeatureInfo> Features { get; init; }
    /// <summary>IDs of features that failed regeneration. Null when none failed.</summary>
    public IReadOnlyList<int>? FailedFeatureIds { get; init; }

    /// <summary>The features with <see cref="FeatureInfo.Children"/> filled from the parents of the listed features.</summary>
    public static IReadOnlyList<FeatureInfo> WithChildren(IReadOnlyList<FeatureInfo> features)
    {
        var children = features.SelectMany(f => (f.Parents ?? []).Select(p => (Parent: p, Child: f.Id)))
            .GroupBy(x => x.Parent).ToDictionary(g => g.Key, g => (IReadOnlyList<int>)g.Select(x => x.Child).Distinct().ToList());
        return features.Select(f => children.TryGetValue(f.Id, out var c) ? f with { Children = c } : f).ToList();
    }
}

/// <summary>A datum plane. Ref form: datum:NAME.</summary>
public sealed record DatumPlaneRef
{
    public required string Ref { get; init; }
    public required string Name { get; init; }
    public required int Id { get; init; }
    public int? FeatureId { get; init; }
    /// <summary>A point on the plane (the plane's own origin, not its visible center).</summary>
    public double[]? Origin { get; init; }
    /// <summary>Unit normal (the plane's Z axis).</summary>
    public double[]? Normal { get; init; }
}

/// <summary>A datum axis. Ref form: datum:NAME.</summary>
public sealed record AxisRef
{
    public required string Ref { get; init; }
    public required string Name { get; init; }
    public required int Id { get; init; }
    public int? FeatureId { get; init; }
    /// <summary>A point on the axis, when the axis runs through a cylindrical surface (Creo gives no geometry for free datum axes).</summary>
    public double[]? Origin { get; init; }
    /// <summary>Unit direction, when known (see origin).</summary>
    public double[]? Direction { get; init; }
    /// <summary>Radius of the cylinder the axis runs through, when there is one (holes, shafts).</summary>
    public double? Radius { get; init; }
}

/// <summary>A coordinate system. Ref form: csys:NAME.</summary>
public sealed record CsysRef
{
    public required string Ref { get; init; }
    public required string Name { get; init; }
    public required int Id { get; init; }
    public int? FeatureId { get; init; }
    public double[]? Origin { get; init; }
    public double[]? XAxis { get; init; }
    public double[]? YAxis { get; init; }
    public double[]? ZAxis { get; init; }
}

/// <summary>A datum point. Ref form: datum:NAME.</summary>
public sealed record PointRef
{
    public required string Ref { get; init; }
    public required string Name { get; init; }
    public required int Id { get; init; }
    public int? FeatureId { get; init; }
    public double[]? Position { get; init; }
}

/// <summary>A surface of the solid geometry. Ref form: geom:surface:ID (valid until the next change of the model).</summary>
public sealed record SurfaceRef
{
    public required string Ref { get; init; }
    public required int Id { get; init; }
    public int? FeatureId { get; init; }
    public string? FeatureName { get; init; }
    /// <summary>plane, cylinder, cone, torus, revolved, fillet, spline, nurbs, other.</summary>
    public required string Kind { get; init; }
    public double? Area { get; init; }
    /// <summary>Center of the surface's bounding box (not always on the surface).</summary>
    public double[]? Center { get; init; }
    /// <summary>Planes: unit normal pointing out of the material.</summary>
    public double[]? Normal { get; init; }
    /// <summary>Cylinders: radius.</summary>
    public double? Radius { get; init; }
    /// <summary>Cylinders and cones: unit axis direction (sign has no meaning).</summary>
    public double[]? AxisDirection { get; init; }
}

/// <summary>Result of list_references.</summary>
public sealed record ReferenceList
{
    public required string Model { get; init; }
    /// <summary>Length unit of all coordinates, e.g. "mm".</summary>
    public string? LengthUnit { get; init; }
    public required IReadOnlyList<DatumPlaneRef> DatumPlanes { get; init; }
    public required IReadOnlyList<AxisRef> Axes { get; init; }
    public required IReadOnlyList<CsysRef> CoordinateSystems { get; init; }
    public required IReadOnlyList<PointRef> Points { get; init; }
    /// <summary>Solid surfaces, largest area first, at most max_surfaces.</summary>
    public required IReadOnlyList<SurfaceRef> Surfaces { get; init; }
    /// <summary>Total number of solid surfaces with a measurable area (more than listed when cut at max_surfaces).</summary>
    public required int SurfaceCount { get; init; }
    /// <summary>Whole cylinders, merged from the split cylindrical faces (at most 300).</summary>
    public IReadOnlyList<CylinderRef>? Cylinders { get; init; }
    /// <summary>Total number of merged cylinders.</summary>
    public int? CylinderCount { get; init; }
    /// <summary>Holes: coaxial touching hole cylinders joined (a counterbored hole is one hole).</summary>
    public IReadOnlyList<HoleRef>? Holes { get; init; }
    public IReadOnlyList<string>? Warnings { get; init; }
}

/// <summary>A hole: one or more coaxial hole cylinders that touch (drill, counterbore, stepped bore).</summary>
public sealed record HoleRef
{
    public required int AxisGroup { get; init; }
    /// <summary>Smallest diameter (the drill).</summary>
    public required double Diameter { get; init; }
    /// <summary>Diameters of the steps, in order along direction.</summary>
    public required IReadOnlyList<double> Steps { get; init; }
    public required double[] Start { get; init; }
    public required double[] End { get; init; }
    public required double[] Direction { get; init; }
    public required double Length { get; init; }
    public required IReadOnlyList<string> Surfaces { get; init; }
    public required IReadOnlyList<int> FeatureIds { get; init; }
}

/// <summary>A whole cylinder of the solid, merged from the faces Creo splits it into.</summary>
public sealed record CylinderRef
{
    /// <summary>Cylinders on the same axis line share this number (a counterbored hole is one group).</summary>
    public required int AxisGroup { get; init; }
    /// <summary>hole (concave, full circle: hole, bore), boss (convex, full circle: shaft, pin),
    /// partial_concave (inner fillet, slot end), partial_convex (outer round).</summary>
    public required string Kind { get; init; }
    public required double Radius { get; init; }
    public required double Diameter { get; init; }
    /// <summary>Axis point where the cylinder starts.</summary>
    public required double[] Start { get; init; }
    /// <summary>Axis point where the cylinder ends.</summary>
    public required double[] End { get; init; }
    /// <summary>Unit axis direction, from start to end.</summary>
    public required double[] Direction { get; init; }
    public required double Length { get; init; }
    /// <summary>Angle covered by the faces, in degrees (360 for a full cylinder).</summary>
    public required double SweepDeg { get; init; }
    /// <summary>The face refs (geom:surface:ID) that make up this cylinder.</summary>
    public required IReadOnlyList<string> Surfaces { get; init; }
    public required IReadOnlyList<int> FeatureIds { get; init; }
}

/// <summary>One parameter.</summary>
public sealed record ParameterInfo
{
    public required string Name { get; init; }
    /// <summary>string, integer, real, boolean, note, not_set.</summary>
    public required string Type { get; init; }
    /// <summary>The value as a JSON string, number or boolean. Null when not set.</summary>
    public object? Value { get; init; }
    /// <summary>Real values: unit of the value, when the parameter has one.</summary>
    public string? Units { get; init; }
    public string? Description { get; init; }
    /// <summary>True when a relation sets the value (a set_parameter would be overwritten on regeneration).</summary>
    public required bool RelationDriven { get; init; }
    public required bool Designated { get; init; }
}

/// <summary>Result of get_parameters.</summary>
public sealed record ParameterList
{
    public required string Model { get; init; }
    /// <summary>Set when the parameters belong to one feature.</summary>
    public int? FeatureId { get; init; }
    public required IReadOnlyList<ParameterInfo> Parameters { get; init; }
}

/// <summary>One driving dimension of a feature.</summary>
public sealed record DimensionInfo
{
    /// <summary>Dimension ID (unique among the model's dimensions).</summary>
    public required int Id { get; init; }
    /// <summary>Symbol, e.g. "d12". Use it with set_dimension.</summary>
    public required string Symbol { get; init; }
    /// <summary>Value in the model's length unit (linear, radial, diameter) or degrees (angular).</summary>
    public required double Value { get; init; }
    /// <summary>linear, radial, diameter, angular.</summary>
    public required string Type { get; init; }
    public int? FeatureId { get; init; }
    public string? FeatureName { get; init; }
    /// <summary>True when a relation sets the value: changing it has no lasting effect.</summary>
    public required bool RelationDriven { get; init; }
}

/// <summary>Result of list_dimensions.</summary>
public sealed record DimensionList
{
    public required string Model { get; init; }
    public int? FeatureId { get; init; }
    public string? LengthUnit { get; init; }
    public required IReadOnlyList<DimensionInfo> Dimensions { get; init; }
    public IReadOnlyList<string>? Warnings { get; init; }
}

/// <summary>Units of a part or assembly.</summary>
public sealed record UnitsInfo
{
    /// <summary>Unit system name, e.g. "millimeter Kilogram Sec (mmKs)".</summary>
    public string? System { get; init; }
    public string? Length { get; init; }
    public string? Mass { get; init; }
}

/// <summary>Material assigned to a part.</summary>
public sealed record MaterialInfo
{
    public required string Name { get; init; }
    public double? Density { get; init; }
    public string? DensityUnits { get; init; }
}

/// <summary>Mass properties in the model's units, relative to the default coordinate system.</summary>
public sealed record MassInfo
{
    public required double Volume { get; init; }
    public required double SurfaceArea { get; init; }
    public required double Density { get; init; }
    public required double Mass { get; init; }
    public double[]? CenterOfGravity { get; init; }
    /// <summary>False when no material is assigned: Creo then uses density 1.0, so mass is only the volume.</summary>
    public required bool MassIsReal { get; init; }
}

/// <summary>Axis-aligned bounding box of the solid geometry (datum features excluded where Creo allows).</summary>
public sealed record BoundingBox
{
    public required double[] Min { get; init; }
    public required double[] Max { get; init; }
    public required double[] Size { get; init; }
}

/// <summary>Result of model_info.</summary>
public sealed record ModelInfo
{
    public required ModelSummary Model { get; init; }
    public UnitsInfo? Units { get; init; }
    public MaterialInfo? Material { get; init; }
    public MassInfo? MassProperties { get; init; }
    public BoundingBox? BoundingBox { get; init; }
    public int? FeatureCount { get; init; }
    public int? SuppressedFeatureCount { get; init; }
    public int? FailedFeatureCount { get; init; }
    public IReadOnlyList<string>? Warnings { get; init; }
}
