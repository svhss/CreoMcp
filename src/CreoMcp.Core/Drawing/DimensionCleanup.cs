using System.Globalization;
using CreoMcp.Core.Dto;
using CreoMcp.Core.Errors;

namespace CreoMcp.Core.Drawing;

/// <summary>
/// Creo's own Cleanup Dimensions (Annotate > Cleanup Dimensions) for cleanup_drawing_dimensions: the
/// VB API has no call for it, so the backend selects the dimensions and runs the dialog as a macro.
/// </summary>
public static class DimensionCleanup
{
    /// <summary>Distance of the first row from the view outline, sheet mm.</summary>
    public const double DefaultOffset = 10;
    /// <summary>Distance between the rows, sheet mm (the user's own mapkey uses 10).</summary>
    public const double DefaultIncrement = 10;
    public const double MinDistance = 1;
    public const double MaxDistance = 100;
    /// <summary>Smaller differences are rounding, not a move (sheet mm).</summary>
    public const double MoveTolerance = 0.1;

    /// <summary>The distance to use, or INVALID_ARGUMENT when it is out of range.</summary>
    public static double Distance(double? value, double fallback, string name)
    {
        var v = value ?? fallback;
        if (!double.IsFinite(v) || v < MinDistance || v > MaxDistance)
        {
            throw new CreoException(ErrorCode.InvalidArgument,
                string.Create(CultureInfo.InvariantCulture, $"{name} must be between {MinDistance} and {MaxDistance} sheet mm, not {v}."),
                $"Omit {name} for the default {fallback.ToString(CultureInfo.InvariantCulture)}.");
        }
        return v;
    }

    /// <summary>
    /// The dialog as a macro, for the dimensions in the selection buffer. The names are those of Creo 12.4's dialog
    /// clean_dims2: not a documented interface, so check them again after a Creo update. Snap lines and broken witness
    /// lines are switched off, because moving the dimensions back would not undo them.
    /// </summary>
    public static string Macro(double offset, double increment)
    {
        static string N(double v) => v.ToString("0.###", CultureInfo.InvariantCulture);
        return "~ Activate `main_dlg_cur` `page_Annotate_control_btn` 1;" +
               "~ Command `ProCmdDwgCleanDims` ;" +
               $"~ Update `clean_dims2` `off-val` `{N(offset)}`;" +
               "~ FocusOut `clean_dims2` `off-val`;" +
               $"~ Update `clean_dims2` `inc-val` `{N(increment)}`;" +
               "~ FocusOut `clean_dims2` `inc-val`;" +
               "~ Activate `clean_dims2` `snaplines` 0;" +
               "~ Activate `clean_dims2` `auto_break` 0;" +
               "~ Activate `clean_dims2` `apply`;" +
               "~ Activate `clean_dims2` `close`;";
    }

    /// <summary>The dimensions whose position changed, with the old and the new one.</summary>
    public static List<ArrangedDimension> Moved(IEnumerable<DrawingDimensionInfo> before, IEnumerable<DrawingDimensionInfo> after)
    {
        var now = new Dictionary<string, double[]?>(StringComparer.OrdinalIgnoreCase);
        foreach (var a in after) now[a.Symbol] = a.Position;
        var moved = new List<ArrangedDimension>();
        foreach (var b in before)
        {
            if (b.Position is not { } from || !now.TryGetValue(b.Symbol, out var to) || to is null) continue;
            if (Math.Abs(from[0] - to[0]) <= MoveTolerance && Math.Abs(from[1] - to[1]) <= MoveTolerance) continue;
            moved.Add(new ArrangedDimension { Symbol = b.Symbol, From = from, To = to });
        }
        return moved;
    }
}
