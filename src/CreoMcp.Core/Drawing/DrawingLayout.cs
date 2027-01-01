using System.Globalization;

namespace CreoMcp.Core.Drawing;

/// <summary>Which views new_drawing_from_template places.</summary>
public enum DrawingViews
{
    /// <summary>No views: only the template (frame, title block, its own views if it has any).</summary>
    None,
    /// <summary>One general view (front).</summary>
    Front,
    /// <summary>Front, the projection beside it and the projection under it (three-view layout).</summary>
    Standard,
}

/// <summary>Where the views go on the sheet: sheet units, origin at the sheet's lower-left corner.</summary>
public sealed record DrawingLayoutPlan(double Scale, double[] Front, double[]? Side, double[]? Below, bool Fits);

/// <summary>
/// Plans a three-view layout: picks the largest standard scale (ISO 5455) at which the views fit the free part of the
/// sheet, and the view centers. The front view shows width x height of the model; the side view depth x height; the
/// view below width x depth (model units at scale 1). The bottom band of the sheet is kept free for the title block.
/// </summary>
public static class DrawingLayout
{
    public const double LeftMargin = 20, OtherMargin = 10, Gap = 15, TitleBlockFraction = 0.22;

    /// <summary>ISO 5455 scales, largest first.</summary>
    public static readonly double[] StandardScales =
        [50, 20, 10, 5, 2, 1, 0.5, 0.2, 0.1, 0.05, 0.02, 0.01, 0.005, 0.002, 0.001];

    public static DrawingViews ParseViews(string? text) => (text ?? "standard").Trim().ToLowerInvariant() switch
    {
        "standard" or "" => DrawingViews.Standard,
        "front" => DrawingViews.Front,
        "none" => DrawingViews.None,
        _ => throw new Errors.CreoException(Errors.ErrorCode.InvalidArgument,
            $"views '{text}' is not known.", "Use standard (front + 2 projections), front, or none."),
    };

    public static DrawingLayoutPlan Plan(double sheetWidth, double sheetHeight, double width, double height, double depth,
                                         DrawingViews views, double? scale = null)
    {
        if (views == DrawingViews.None) throw new ArgumentException("No layout for views = none.", nameof(views));
        var areaX = LeftMargin;
        var areaW = sheetWidth - LeftMargin - OtherMargin;
        var areaY = sheetHeight * TitleBlockFraction;
        var areaH = sheetHeight - areaY - OtherMargin;
        var three = views == DrawingViews.Standard;

        (double W, double H) Block(double s) => three
            ? (s * (width + depth) + Gap, s * (height + depth) + Gap)
            : (s * width, s * height);
        bool FitsAt(double s) { var b = Block(s); return b.W <= areaW && b.H <= areaH; }

        double chosen;
        if (scale is double given)
        {
            if (!(given > 0) || !double.IsFinite(given))
            {
                throw new Errors.CreoException(Errors.ErrorCode.InvalidArgument, $"scale {given} is not valid.",
                    "Give a positive factor, e.g. 0.5 for 1:2 or 2 for 2:1, or omit it for an automatic scale.");
            }
            chosen = given;
        }
        else
        {
            chosen = StandardScales.FirstOrDefault(FitsAt, StandardScales[^1]);
        }

        var block = Block(chosen);
        var x0 = areaX + Math.Max(0, (areaW - block.W) / 2);
        var yTop = areaY + areaH - Math.Max(0, (areaH - block.H) / 2);
        double[] front = [x0 + chosen * width / 2, yTop - chosen * height / 2];
        double[]? side = three ? [x0 + chosen * width + Gap + chosen * depth / 2, front[1]] : null;
        double[]? below = three ? [front[0], yTop - chosen * height - Gap - chosen * depth / 2] : null;
        return new DrawingLayoutPlan(chosen, front, side, below, FitsAt(chosen));
    }

    /// <summary>"1:2", "1:1", "2:1"; a factor that is no simple ratio is printed as a number.</summary>
    public static string ScaleText(double scale)
    {
        static string N(double x) => Math.Round(x, 3).ToString(CultureInfo.InvariantCulture);
        if (scale >= 1) return $"{N(scale)}:1";
        return $"1:{N(1 / scale)}";
    }
}

/// <summary>Reads the message of Creo's XToolkitDrawingCreateErrors (the drawing is still created).</summary>
public static class DrawingTemplateErrors
{
    /// <summary>
    /// One warning per line after the first, e.g. "pfcDWGCREATE_ERR_SAVED_VIEW_DOESNT_EXIST sheet number: 1 view name:
    /// VIEW_TEMPLATE_1 object name: FRONT" becomes "Template problem: SAVED_VIEW_DOESNT_EXIST sheet number: 1 ...".
    /// </summary>
    public static List<string> Parse(string? message)
    {
        var lines = (message ?? "").Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var result = lines.Skip(1)
            .Select(l => "Template problem: " + l.Replace("pfcDWGCREATE_ERR_", "").Replace("pfcDWGCRTERR_", ""))
            .ToList();
        if (result.Count == 0) result.Add("Template problem: " + (lines.FirstOrDefault() ?? "Creo reported an unnamed error."));
        return result;
    }
}
