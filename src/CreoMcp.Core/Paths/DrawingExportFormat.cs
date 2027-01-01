using CreoMcp.Core.Errors;

namespace CreoMcp.Core.Paths;

/// <summary>Formats of export_drawing.</summary>
public static class DrawingExportFormat
{
    /// <summary>"PDF" or "DXF" from the AI's text (case ignored; default pdf). Throws INVALID_ARGUMENT.</summary>
    public static string Parse(string? format)
    {
        var f = string.IsNullOrWhiteSpace(format) ? "pdf" : format.Trim().TrimStart('.').ToLowerInvariant();
        return f switch
        {
            "pdf" => "PDF",
            "dxf" => "DXF",
            "dwg" => throw new CreoException(ErrorCode.InvalidArgument, "DWG is not offered: the VB API has no 2D DWG export.",
                "Use format dxf; most CAD programs that read DWG also read DXF."),
            _ => throw new CreoException(ErrorCode.InvalidArgument, $"format '{format}' is not supported.", "Use pdf or dxf."),
        };
    }

    public static IReadOnlyList<string> Extensions(string format) => format == "PDF" ? [".pdf"] : [".dxf"];
}
