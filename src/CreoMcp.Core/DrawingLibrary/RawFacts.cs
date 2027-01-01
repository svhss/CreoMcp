using System.Text.Json.Serialization;
using CreoMcp.Core.Drawing;

namespace CreoMcp.Core.DrawingLibrary;

// Facts read from a finished drawing and its part, as Creo gives them. No
// conclusions here: those are in DerivedFacts.cs and can be calculated again without Creo. Model lengths are mm, sheet
// positions are sheet mm from the lower-left corner. The records are stored as JSON: a renamed property loses old data.

/// <summary>The drawing file the facts come from (the original, not the staged copy).</summary>
public sealed record DrawingSource
{
    /// <summary>Full path without the version number, so that a new version replaces the old one.</summary>
    public required string Path { get; init; }
    public int Version { get; init; }
    public long SizeBytes { get; init; }
    public DateTime ModifiedUtc { get; init; }
    /// <summary>SHA-256 of the file.</summary>
    public required string Hash { get; init; }
    public IReadOnlyList<string> Tags { get; init; } = [];
    public string? Quality { get; init; }
}

public sealed record RawDrawing
{
    public required string FileName { get; init; }
    /// <summary>The part the drawing shows, e.g. "bracket.prt". It may have another name than the drawing.</summary>
    public required string ModelFile { get; init; }
    public IReadOnlyList<RawSheet> Sheets { get; init; } = [];
    public IReadOnlyList<RawView> Views { get; init; } = [];
    public IReadOnlyList<RawDimension> Dimensions { get; init; } = [];
    public IReadOnlyList<RawNote> Notes { get; init; } = [];
    public IReadOnlyList<RawSymbol> Symbols { get; init; } = [];
    /// <summary>Names of the filled title block fields.</summary>
    public IReadOnlyList<string> TitleBlockFields { get; init; } = [];
    /// <summary>Values, only for material, surface and general tolerance fields.</summary>
    public IReadOnlyDictionary<string, string> TitleBlockValues { get; init; } = new Dictionary<string, string>();
    public required RawPart Part { get; init; }
    public IReadOnlyList<string> Warnings { get; init; } = [];
}

public sealed record RawSheet
{
    public required int Number { get; init; }
    public double Width { get; init; }
    public double Height { get; init; }
    public string? Format { get; init; }
    public double? Scale { get; init; }
}

public sealed record RawView
{
    public required string Name { get; init; }
    public int Sheet { get; init; } = 1;
    /// <summary>The view's outline on the sheet: min x, min y, max x, max y.</summary>
    public required double[] Box { get; init; }
    /// <summary>Model to sheet, two rows of four (see <see cref="ViewProjection"/>).</summary>
    public required double[] RowX { get; init; }
    public required double[] RowY { get; init; }
    public double? Scale { get; init; }
    /// <summary>The user gave the view its own scale.</summary>
    public bool OwnScale { get; init; }
    public string? Style { get; init; }
    public string? TangentEdges { get; init; }

    public ViewProjection ToProjection() => new(Name, new Box(Box[0], Box[1], Box[2], Box[3]), RowX, RowY);
}

public sealed record RawDimension
{
    /// <summary>"d12" for a dimension of the model; "ad12" or "add12" for one created in the drawing, "oadd12" and "odd12" when it is an ordinate one.</summary>
    public required string Symbol { get; init; }
    public required double Value { get; init; }
    /// <summary>linear, radial, diameter or angular.</summary>
    public required string Type { get; init; }
    /// <summary>The text has a diameter sign (also possible on a linear dimension).</summary>
    public bool DiameterSign { get; init; }
    /// <summary>Other text before the value, e.g. "M" (thread), "SW" (width across flats) or "□" (square).</summary>
    public string? Prefix { get; init; }
    /// <summary>Text after the value, e.g. "x45°" or "(4x)".</summary>
    public string? Suffix { get; init; }
    public string? View { get; init; }
    /// <summary>Middle of the text on the sheet.</summary>
    public double[]? Position { get; init; }
    /// <summary>Linear: direction it measures in, degrees (0 horizontal, 90 vertical), from the DXF export.</summary>
    public double? Angle { get; init; }
    /// <summary>Linear: where the two extension lines start on the sheet, from the DXF export.</summary>
    public double[]? From { get; init; }
    public double[]? To { get; init; }
    /// <summary>Ordinate dimension: From is on the common zero line, To is the point measured to. The zero itself has the value 0.</summary>
    public bool Ordinate { get; init; }
    public double? UpperDeviation { get; init; }
    public double? LowerDeviation { get; init; }
    /// <summary>ISO fit, e.g. "H7".</summary>
    public string? Fit { get; init; }
    /// <summary>Model dimensions: the feature that owns it.</summary>
    public int? FeatureId { get; init; }
    public string? FeatureType { get; init; }
    /// <summary>
    /// Set only when the drawing shows more than one part and the dimension is of another one than RawDrawing.ModelFile, e.g.
    /// of the folded part when that is the flat pattern. Its symbol and feature are of this model then.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Model { get; init; }
}

public sealed record RawNote
{
    public required int Id { get; init; }
    public int Sheet { get; init; } = 1;
    /// <summary>The text with its callouts, e.g. "&amp;Note_0:FID_118".</summary>
    public required string RawText { get; init; }
    /// <summary>The text as shown on the sheet.</summary>
    public string? Text { get; init; }
    public string? View { get; init; }
    public double[]? Position { get; init; }
    public bool HasLeader { get; init; }
    /// <summary>In a table of the drawing. Cells of the format's title block are not notes: see RawDrawing.TitleBlockFields.</summary>
    public bool InTable { get; init; }
}

public sealed record RawSymbol
{
    public required int Id { get; init; }
    public int Sheet { get; init; } = 1;
    /// <summary>Name of the symbol definition.</summary>
    public required string Definition { get; init; }
    public string? View { get; init; }
    public double[]? Position { get; init; }
}

public sealed record RawPart
{
    public required string FileName { get; init; }
    public string? Material { get; init; }
    public double[]? BoxMin { get; init; }
    public double[]? BoxMax { get; init; }
    public double? Volume { get; init; }
    /// <summary>Active, visible features per Creo type, e.g. PROTRUSION: 3.</summary>
    public IReadOnlyDictionary<string, int> FeatureTypes { get; init; } = new Dictionary<string, int>();
    public IReadOnlyList<RawHole> Holes { get; init; } = [];
    /// <summary>Convex cylinders: shafts, pins, outer rounds.</summary>
    public IReadOnlyList<RawCylinder> OuterCylinders { get; init; } = [];
    /// <summary>From an exported mesh; null when the export did not work.</summary>
    public RawForm? Form { get; init; }
}

public sealed record RawHole
{
    /// <summary>Smallest diameter (the drill).</summary>
    public required double Diameter { get; init; }
    /// <summary>All diameters of a stepped hole.</summary>
    public IReadOnlyList<double> Steps { get; init; } = [];
    public required double[] Start { get; init; }
    public required double[] End { get; init; }
    /// <summary>From the bottom of the hole to its open side.</summary>
    public required double[] Opening { get; init; }
    public bool? Blind { get; init; }
    /// <summary>E.g. "M6". Null when the hole has no thread or that is not known.</summary>
    public string? Thread { get; init; }

    public double Length => (P(End) - P(Start)).Length;
    internal static Vec3 P(double[] p) => new(p[0], p[1], p[2]);
}

public sealed record RawCylinder
{
    public required double Diameter { get; init; }
    public required double[] Axis { get; init; }
    public double Length { get; init; }
    /// <summary>Angle covered by the faces, 360 for a full cylinder.</summary>
    public double SweepDeg { get; init; } = 360;
}
