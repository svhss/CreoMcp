using CreoMcp.Core.Errors;

namespace CreoMcp.Core.Drawing;

/// <summary>How far the views move, and whether they fit the free area in each direction (no move in one where they do not).</summary>
public sealed record CenteringPlan(Box Area, Box Block, Point2 Shift, bool FitsX, bool FitsY);

/// <summary>
/// center_drawing_views: the views with their dimensions and notes are one block; it goes to the middle
/// of the area that the frame, the title block and the sheet's own notes and symbols leave free.
/// </summary>
public static class ViewCentering
{
    /// <summary>Smaller moves are not made, sheet mm.</summary>
    public const double Tolerance = 0.1;

    /// <summary>A line this long, as a part of the sheet's side, is the frame.</summary>
    private const double FrameLength = 0.6;

    /// <summary>Free edge of a sheet without a frame line, sheet mm.</summary>
    private const double DefaultMargin = 10;

    /// <summary>Two things that touch by less than this do not overlap (lines on the frame, table borders).</summary>
    private const double Touch = 0.3;

    /// <summary>Something whose middle is this near to a view, a dimension or a note of a view belongs to it, sheet mm.</summary>
    public const double Reach = 5;

    /// <summary>What moves: the views, the drawn dimensions and the notes of the views.</summary>
    public static List<Box> Parts(IEnumerable<Box> views, IReadOnlyList<SheetItem> items, IEnumerable<Box> notes) =>
        [.. views, .. items.Where(i => i.Kind == "DIMENSION").Select(i => i.Box), .. notes];

    public static bool Belongs(IEnumerable<Box> parts, Box item) => parts.Any(p => p.Contains(item.Center, Reach));

    public static Box Around(IEnumerable<Box> boxes)
    {
        var all = boxes.ToList();
        if (all.Count == 0) throw new ArgumentException("No boxes.", nameof(boxes));
        return new Box(all.Min(b => b.MinX), all.Min(b => b.MinY), all.Max(b => b.MaxX), all.Max(b => b.MaxY));
    }

    /// <summary>The largest area for the block: inside the frame, beside or above everything that does not belong to the views.</summary>
    public static Box FreeArea(IReadOnlyList<SheetItem> items, double sheetWidth, double sheetHeight, IReadOnlyList<Box> parts)
    {
        var block = Around(parts);
        var area = Frame(items, sheetWidth, sheetHeight);
        var obstacles = items
            .Where(i => i.Kind == "ACAD_TABLE" || (i.Kind != "DIMENSION" && !Belongs(parts, i.Box)))
            .Where(i => i.Kind != "LINE" || (i.Box.Width < sheetWidth * FrameLength && i.Box.Height < sheetHeight * FrameLength))
            .Select(i => i.Box)
            .OrderByDescending(b => Math.Max(b.Width, 1) * Math.Max(b.Height, 1));
        foreach (var o in obstacles)
        {
            if (!(o.MinX < area.MaxX - Touch && o.MaxX > area.MinX + Touch && o.MinY < area.MaxY - Touch && o.MaxY > area.MinY + Touch)) continue;
            // Cut the area on one side of the obstacle: where the block still fits, else where the most is left.
            Box[] cuts = [area with { MinY = o.MaxY }, area with { MaxY = o.MinY }, area with { MinX = o.MaxX }, area with { MaxX = o.MinX }];
            area = cuts.Where(c => c.Width > 0 && c.Height > 0)
                .OrderByDescending(c => c.Width >= block.Width && c.Height >= block.Height)
                .ThenByDescending(c => c.Width * c.Height)
                .FirstOrDefault(area);
        }
        return area;
    }

    public static CenteringPlan Plan(IReadOnlyList<SheetItem> items, double sheetWidth, double sheetHeight, IReadOnlyList<Box> parts)
    {
        var block = Around(parts);
        var area = FreeArea(items, sheetWidth, sheetHeight, parts);
        bool fitsX = block.Width <= area.Width, fitsY = block.Height <= area.Height;
        double Move(double by, bool fits) => fits && Math.Abs(by) >= Tolerance ? Math.Round(by, 2) : 0;
        return new CenteringPlan(area, block,
            new Point2(Move(area.Center.X - block.Center.X, fitsX), Move(area.Center.Y - block.Center.Y, fitsY)), fitsX, fitsY);
    }

    /// <summary>The offset argument [dx, dy], or null when it was omitted.</summary>
    public static Point2? Offset(double[]? offset, double sheetWidth, double sheetHeight)
    {
        if (offset is null || offset.Length == 0) return null;
        if (offset.Length != 2 || !offset.All(double.IsFinite) || Math.Abs(offset[0]) > sheetWidth || Math.Abs(offset[1]) > sheetHeight)
        {
            throw new CreoException(ErrorCode.InvalidArgument, "offset is not valid.",
                $"Give [dx, dy] in sheet mm, at most the sheet's size ({sheetWidth:0} x {sheetHeight:0}), e.g. [-10, 25]; or omit it to center the views.");
        }
        return new Point2(offset[0], offset[1]);
    }

    /// <summary>The innermost frame lines; a side without one gets the default margin.</summary>
    private static Box Frame(IReadOnlyList<SheetItem> items, double w, double h)
    {
        var lines = items.Where(i => i.Kind is "LINE" or "LWPOLYLINE").Select(i => i.Box).ToList();
        var vertical = lines.Where(b => b.Height >= h * FrameLength).SelectMany(b => new[] { b.MinX, b.MaxX }).ToList();
        var horizontal = lines.Where(b => b.Width >= w * FrameLength).SelectMany(b => new[] { b.MinY, b.MaxY }).ToList();
        // Only near the edge: a long line in the middle belongs to a view.
        const double near = 0.15;
        return new Box(
            vertical.Where(x => x < w * near).DefaultIfEmpty(DefaultMargin).Max(),
            horizontal.Where(y => y < h * near).DefaultIfEmpty(DefaultMargin).Max(),
            vertical.Where(x => x > w * (1 - near)).DefaultIfEmpty(w - DefaultMargin).Min(),
            horizontal.Where(y => y > h * (1 - near)).DefaultIfEmpty(h - DefaultMargin).Min());
    }
}
