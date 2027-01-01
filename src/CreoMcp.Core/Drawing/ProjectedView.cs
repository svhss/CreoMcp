using CreoMcp.Core.Errors;

namespace CreoMcp.Core.Drawing;

public enum ViewSide { Above, Below, Left, Right }

/// <summary>Where a new projected view goes: beside its parent, aligned with it.</summary>
public static class ProjectedView
{
    public static ViewSide ParseSide(string? text) => (text ?? "").Trim().ToLowerInvariant() switch
    {
        "above" or "up" or "top" => ViewSide.Above,
        "below" or "under" or "down" => ViewSide.Below,
        "left" => ViewSide.Left,
        "right" => ViewSide.Right,
        _ => throw new CreoException(ErrorCode.InvalidArgument, $"side '{text}' is not known.", "Use above, below, left or right: where the new view goes on the sheet, seen from its parent."),
    };

    /// <summary>The new view's box: it shares the parent's width or height, and the model's depth in the parent gives the other size.</summary>
    public static Box Place(ViewProjection parent, Vec3 modelMin, Vec3 modelMax, ViewSide side, double gap)
    {
        if (!(gap >= 0) || !double.IsFinite(gap)) throw new CreoException(ErrorCode.InvalidArgument, $"gap {gap} is not valid.", "Give the free space between the views in sheet mm, e.g. 15.");
        var n = parent.TowardViewer;
        var size = modelMax - modelMin;
        var depth = (Math.Abs(n.X * size.X) + Math.Abs(n.Y * size.Y) + Math.Abs(n.Z * size.Z)) * parent.Scale;
        var b = parent.Box;
        return side switch
        {
            ViewSide.Above => new Box(b.MinX, b.MaxY + gap, b.MaxX, b.MaxY + gap + depth),
            ViewSide.Below => new Box(b.MinX, b.MinY - gap - depth, b.MaxX, b.MinY - gap),
            ViewSide.Left => new Box(b.MinX - gap - depth, b.MinY, b.MinX - gap, b.MaxY),
            _ => new Box(b.MaxX + gap, b.MinY, b.MaxX + gap + depth, b.MaxY),
        };
    }
}
