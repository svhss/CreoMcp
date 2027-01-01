using CreoMcp.Core.Dto;
using CreoMcp.Core.DrawingLibrary;

namespace CreoMcp.Core;

/// <summary>
/// What the drawing library's batch program may do in Creo: open a staged copy,
/// read it, close it. It has no save on purpose. Use it only when nobody works in this Creo session.
/// </summary>
public interface IDrawingReader
{
    /// <summary>Folder in the work folder for staged copies; the reader opens drawings only from there.</summary>
    public const string StagingFolder = "_index";

    Task<CreoStatus> GetStatusAsync(CancellationToken ct);

    /// <summary>
    /// Opens a drawing from the staging folder (path relative to the work folder) and shows it. Refuses when any model is in
    /// session. The part must be beside the drawing: without it Creo shows a dialog that blocks the call.
    /// </summary>
    Task OpenDrawingAsync(string path, CancellationToken ct);

    /// <summary>All library facts of the drawing opened with <see cref="OpenDrawingAsync"/>, sheet by sheet.</summary>
    Task<RawDrawing> ReadDrawingAsync(DrawingReadOptions options, CancellationToken ct);

    /// <summary>Removes the opened drawing and everything it loaded from the session; nothing is saved.</summary>
    Task CloseDrawingAsync(CancellationToken ct);
}

/// <param name="TitleBlockValueFields">Title block fields whose values are stored (material, surface, general tolerance). Of
/// the other fields only the name is stored.</param>
public sealed record DrawingReadOptions(IReadOnlyCollection<string> TitleBlockValueFields);
