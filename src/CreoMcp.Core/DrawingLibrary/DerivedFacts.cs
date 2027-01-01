namespace CreoMcp.Core.DrawingLibrary;

// Conclusions from the raw facts. DrawingRules.Derive makes them; "creomcp-index derive" can make them again.

/// <summary>Result of the reading of one drawing file, as stored.</summary>
public static class DrawingStatus
{
    public const string Done = "done";
    public const string Failed = "failed";
    /// <summary>Creo closed or crashed while it had this drawing.</summary>
    public const string Crashed = "crashed";
    public const string SkippedAssembly = "skipped_assembly";
    /// <summary>The part is not beside the drawing: Creo would show a dialog that blocks the run.</summary>
    public const string SkippedMissingModel = "skipped_missing_model";
    /// <summary>The part's file is over the size limit: reading its faces takes longer than the time limit.</summary>
    public const string SkippedLargeModel = "skipped_large_model";
    /// <summary>The user took it out: no example, and not read again. Its facts stay, so that it can come back.</summary>
    public const string Removed = "removed";
}

/// <summary>Values of "quality" in the config that mean something to the search. Any other text is only shown.</summary>
public static class DrawingQuality
{
    /// <summary>Drawn to the user's newest standard: these come before all others.</summary>
    public const string NewestStandard = "newest_standard";
}

public static class ShapeClass
{
    public const string Plate = "plate";
    public const string Block = "block";
    public const string Turned = "turned";
    public const string Bracket = "bracket";
    public const string SheetMetal = "sheet_metal";
    public const string Other = "other";
}

/// <summary>What a part looks like in a few numbers, to compare it with other parts.</summary>
public sealed record PartFingerprint
{
    public required string Shape { get; init; }
    /// <summary>Bounding box in mm, sorted.</summary>
    public double? Longest { get; init; }
    public double? Middle { get; init; }
    public double? Shortest { get; init; }
    /// <summary>Volume divided by the bounding box volume.</summary>
    public double? FillRatio { get; init; }
    /// <summary>Features that shape the solid, per Creo type (no datums, curves or cosmetics).</summary>
    public IReadOnlyDictionary<string, int> Features { get; init; } = new SortedDictionary<string, int>();
    public int HoleCount { get; init; }
    /// <summary>Drill diameter: number of holes.</summary>
    public IReadOnlyList<HoleSize> HoleSizes { get; init; } = [];
    public int ThreadedHoles { get; init; }
    public int BlindHoles { get; init; }
    /// <summary>Number of different directions the holes open to.</summary>
    public int HoleDirections { get; init; }
    public string? Material { get; init; }
    /// <summary>Null when the form was not read.</summary>
    public PartForm? Form { get; init; }
}

/// <param name="Axes">Along x, y and z of the model.</param>
/// <param name="Cells">Where the material is (<see cref="RawForm.Cells"/>).</param>
public sealed record PartForm(IReadOnlyList<FormAxis> Axes, byte[] Cells);

/// <summary>What the part looks like along one axis of its bounding box.</summary>
/// <param name="Length">Size of the box along this axis, mm.</param>
/// <param name="Round">Diameter of the largest outer cylinder along this axis, compared with the box across it; 0 without one.</param>
/// <param name="Holes">Share of the holes that run along this axis.</param>
public sealed record FormAxis(double Length, double Round, double Holes);

public sealed record HoleSize(double Diameter, int Count, string? Thread = null);

public static class ViewRole
{
    public const string Main = "main";
    public const string ProjectedLeft = "projected_left";
    public const string ProjectedRight = "projected_right";
    public const string ProjectedAbove = "projected_above";
    public const string ProjectedBelow = "projected_below";
    public const string Isometric = "isometric";
    public const string Detail = "detail";
    public const string Other = "other";
}

/// <param name="Role">Derived from the transforms and positions; Creo does not tell a view's parent.</param>
/// <param name="Parent">Projected views: the view it is lined up with.</param>
/// <param name="LooksAt">largest_face, middle_face or smallest_face of the bounding box; turned parts: along_axis or
/// across_axis. Null for isometric and auxiliary views.</param>
public sealed record DerivedView(string Name, int Sheet, string Role, string? Parent, string? LooksAt);

public static class DimensionPurpose
{
    public const string OverallSize = "overall_size";
    public const string HoleDiameter = "hole_diameter";
    public const string HoleDepth = "hole_depth";
    public const string HolePosition = "hole_position";
    public const string OuterDiameter = "outer_diameter";
    public const string Radius = "radius";
    public const string Chamfer = "chamfer";
    public const string Angle = "angle";
    /// <summary>The 0 that ordinate dimensions are measured from.</summary>
    public const string OrdinateZero = "ordinate_zero";
    /// <summary>No rule is sure.</summary>
    public const string Other = "other";
}

/// <param name="Source">model (shown from the part) or drawing (created in the drawing).</param>
/// <param name="Side">above, below, left, right or inside of the view's outline.</param>
/// <param name="Distance">Sheet mm from the outline to the text; 0 inside.</param>
public sealed record DerivedDimension(string Symbol, string? View, string Purpose, string Source, string? Side, double? Distance);

public static class NoteKind
{
    public const string HoleNote = "hole_note";
    public const string GeometricTolerance = "geometric_tolerance";
    public const string DatumTag = "datum_tag";
    public const string ViewLabel = "view_label";
    public const string TableCell = "table_cell";
    /// <summary>"A1" beside a point or hole that a hole chart lists.</summary>
    public const string HoleChartLabel = "hole_chart_label";
    public const string General = "general_note";
}

/// <param name="View">The view the leader points into; when Creo does not tell it, the view beside the note.</param>
/// <param name="FeatureId">Hole notes: the feature the note belongs to.</param>
public sealed record DerivedNote(int Id, int Sheet, string? View, string Kind, int? FeatureId);

public sealed record DerivedDrawing
{
    /// <summary><see cref="DrawingRules.Version"/> of the rules that made this.</summary>
    public required int RulesVersion { get; init; }
    public required PartFingerprint Part { get; init; }
    public IReadOnlyList<DerivedView> Views { get; init; } = [];
    public IReadOnlyList<DerivedDimension> Dimensions { get; init; } = [];
    public IReadOnlyList<DerivedNote> Notes { get; init; } = [];
}
