using CreoMcp.Core.DrawingLibrary;

namespace CreoMcp.Library;

/// <summary>One drawing file of the library. Raw and Derived are null unless Status is "done".</summary>
public sealed record StoredDrawing
{
    public required long Id { get; init; }
    public required DrawingSource Source { get; init; }
    public required int ExtractorVersion { get; init; }
    public required string Status { get; init; }
    public string? Error { get; init; }
    public required DateTime ReadUtc { get; init; }
    public RawDrawing? Raw { get; init; }
    public DerivedDrawing? Derived { get; init; }
}

/// <summary>A drawing of a part like the given one.</summary>
public sealed record DrawingMatch(long Id, string Path, string FileName, double Distance, IReadOnlyList<string> Reasons, PartFingerprint Part, bool NewestStandard = false);
