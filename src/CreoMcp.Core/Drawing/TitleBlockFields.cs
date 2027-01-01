using System.Text.RegularExpressions;

namespace CreoMcp.Core.Drawing;

/// <summary>
/// Finds the parameter callouts (&amp;NAME) in the texts of a sheet format's notes: the title block fields. Symbol
/// callouts such as &amp;sym(LOGO) are not fields. Creo fills some names itself (scale, todays_date, ...).
/// </summary>
public static partial class TitleBlockFields
{
    /// <summary>Callouts Creo fills itself (Creo drawing note callouts), compared ignoring case.</summary>
    public static readonly IReadOnlySet<string> SystemNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "scale", "todays_date", "dwg_name", "model_name", "type", "format", "current_sheet", "total_sheets",
        "dtl_scale", "dwg_desc", "pdmrev", "pdmdb",
    };

    [GeneratedRegex(@"&([A-Za-z][A-Za-z0-9_]*)(?![A-Za-z0-9_(])")]
    private static partial Regex Callout();

    /// <summary>Distinct field names in order of appearance (first spelling kept, compared ignoring case).</summary>
    public static IReadOnlyList<string> Parse(IEnumerable<string?> noteTexts)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<string>();
        foreach (var text in noteTexts)
        {
            if (string.IsNullOrEmpty(text)) continue;
            foreach (Match m in Callout().Matches(text))
            {
                if (seen.Add(m.Groups[1].Value)) result.Add(m.Groups[1].Value);
            }
        }
        return result;
    }

    /// <summary>Note text from the AI: lines split on newlines, trailing spaces removed, at most 30 lines.</summary>
    public static IReadOnlyList<string> NoteLines(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            throw new Errors.CreoException(Errors.ErrorCode.InvalidArgument, "text is empty.", "Give the note text; use \\n between lines.");
        }
        var lines = text.Replace("\r\n", "\n").Split('\n').Select(l => l.TrimEnd()).ToList();
        while (lines.Count > 0 && lines[^1].Length == 0) lines.RemoveAt(lines.Count - 1);
        if (lines.Count > 30)
        {
            throw new Errors.CreoException(Errors.ErrorCode.InvalidArgument, $"The note has {lines.Count} lines; at most 30 are allowed.",
                "Split it into several notes.");
        }
        return lines;
    }

    /// <summary>A sheet position from the AI: two finite numbers inside the sheet.</summary>
    public static double[] SheetPosition(double[]? position, double width, double height, string name = "position")
    {
        if (position is null || position.Length != 2 || !position.All(double.IsFinite))
        {
            throw new Errors.CreoException(Errors.ErrorCode.InvalidArgument, $"{name} must be [x, y] in sheet units.",
                "Give two numbers, e.g. [20, 60]: millimeters from the sheet's lower-left corner.");
        }
        if (position[0] < 0 || position[1] < 0 || position[0] > width || position[1] > height)
        {
            throw new Errors.CreoException(Errors.ErrorCode.InvalidArgument,
                $"{name} [{position[0]}, {position[1]}] is outside the sheet ({width} x {height}).",
                "Use a point inside the sheet; [0, 0] is the lower-left corner.");
        }
        return position;
    }
}
