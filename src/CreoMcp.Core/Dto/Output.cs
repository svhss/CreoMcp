using System.Text.Json.Serialization;

namespace CreoMcp.Core.Dto;

/// <summary>Result of regenerate (and, from M5, the regen part of every change tool).</summary>
public sealed record RegenResult
{
    public required string Model { get; init; }
    /// <summary>True when every feature regenerated. A failed regeneration is reported as a REGEN_FAILED error instead.</summary>
    public required bool Regenerated { get; init; }
    /// <summary>Number of features after regeneration.</summary>
    public required int FeatureCount { get; init; }
    public required long DurationMs { get; init; }
    /// <summary>Non-fatal notes, e.g. "relations required a second regeneration".</summary>
    public IReadOnlyList<string>? Warnings { get; init; }
}

/// <summary>A feature that failed regeneration (cause or victim).</summary>
public sealed record FailedFeature
{
    public required int Id { get; init; }
    public string? Name { get; init; }
    public required string Type { get; init; }
    /// <summary>"failed" for the feature Creo reports as failing, "unregenerated" for features after it.</summary>
    public required string Status { get; init; }
}

/// <summary>Result of export_step.</summary>
public sealed record ExportResult
{
    public required string Model { get; init; }
    /// <summary>"STEP", "PDF" or "DXF".</summary>
    public required string Format { get; init; }
    /// <summary>Written file, relative to the work folder.</summary>
    public required string Path { get; init; }
    public required long Bytes { get; init; }
    /// <summary>True when an existing file was replaced (only with overwrite: true).</summary>
    public required bool Overwritten { get; init; }
    /// <summary>Further files written (DXF of sheets 2, 3, ...), relative to the work folder. Null when none.</summary>
    public IReadOnlyList<string>? MoreFiles { get; init; }
    /// <summary>Number of sheets in the drawing (drawing exports only).</summary>
    public int? Sheets { get; init; }
    public IReadOnlyList<string>? Warnings { get; init; }
}

/// <summary>Result of export_image. The PNG itself is sent as an image content block, not in the JSON.</summary>
public sealed record ImageResult
{
    public required string Model { get; init; }
    /// <summary>The view shown: a saved view name, or "current" when the window's orientation was kept.</summary>
    public required string View { get; init; }
    public required int Width { get; init; }
    public required int Height { get; init; }
    /// <summary>Saved PNG, relative to the work folder; null when the image was only returned.</summary>
    public string? Path { get; init; }
    /// <summary>Saved views of the model that can be passed as view.</summary>
    public IReadOnlyList<string>? AvailableViews { get; init; }
    public IReadOnlyList<string>? Warnings { get; init; }

    [JsonIgnore]
    public byte[] Png { get; init; } = [];
}
