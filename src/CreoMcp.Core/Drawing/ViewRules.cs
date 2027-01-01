using CreoMcp.Core.Errors;

namespace CreoMcp.Core.Drawing;

/// <summary>What a drawing view carries, as far as the API can tell.</summary>
/// <param name="Notes">Notes and symbols whose leader points into the view.</param>
/// <param name="Pictorial">The view does not look along a model axis (isometric or auxiliary view).</param>
/// <param name="OwnScale">The view has its own scale (e.g. a detail view).</param>
public sealed record ViewContent(string Name, int Dimensions, int Notes, bool Pictorial, bool OwnScale);

/// <summary>Names and rules for drawing views: display styles and which view counts as empty.</summary>
public static class ViewRules
{
    public static readonly IReadOnlyList<string> Styles = ["hidden_line", "no_hidden", "wireframe", "shaded", "shaded_with_edges", "follow_environment"];
    public static readonly IReadOnlyList<string> TangentStyles = ["none", "solid", "dimmed", "centerline", "phantom", "default"];

    private static readonly Dictionary<string, string> StyleAliases = new()
    {
        ["hidden"] = "hidden_line", ["hidden_lines"] = "hidden_line", ["no_hidden_line"] = "no_hidden", ["no_hidden_lines"] = "no_hidden",
        ["shading"] = "shaded", ["shading_with_edges"] = "shaded_with_edges",
    };

    /// <summary>The style name in its one form; null when nothing was given.</summary>
    public static string? ParseStyle(string? text) => Parse("style", text, Styles, StyleAliases);

    public static string? ParseTangent(string? text) => Parse("tangent_edges", text, TangentStyles, []);

    private static string? Parse(string argument, string? text, IReadOnlyList<string> allowed, Dictionary<string, string> aliases)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var name = text.Trim().ToLowerInvariant().Replace(' ', '_').Replace('-', '_');
        name = aliases.GetValueOrDefault(name, name);
        return allowed.Contains(name) ? name
            : throw new CreoException(ErrorCode.InvalidArgument, $"{argument} '{text}' is not known.", $"Use one of: {string.Join(", ", allowed)}.");
    }

    /// <summary>Why a view is not empty, or null when it is: nothing is dimensioned or noted in it and it is a plain view.</summary>
    public static string? KeepReason(ViewContent v)
    {
        var reasons = new List<string>();
        if (v.Dimensions > 0) reasons.Add($"{v.Dimensions} dimension(s)");
        if (v.Notes > 0) reasons.Add($"{v.Notes} note(s) or symbol(s) point to it");
        if (v.Pictorial) reasons.Add("isometric or auxiliary view");
        if (v.OwnScale) reasons.Add("own scale (e.g. a detail view)");
        return reasons.Count == 0 ? null : string.Join(", ", reasons);
    }
}
