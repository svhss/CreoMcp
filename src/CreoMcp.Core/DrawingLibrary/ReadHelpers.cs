using System.Text.RegularExpressions;
using CreoMcp.Core.Drawing;
using CreoMcp.Core.Dto;

namespace CreoMcp.Core.DrawingLibrary;

// Pure helpers for reading a drawing: they turn what Creo returns into raw facts.

/// <summary>A dimension's text as Creo stores it, e.g. "{0:⌀}{1:@D}{2: (4x)}" (the sign is "n" between control characters 1 and 2).</summary>
public static partial class DimensionText
{
    [GeneratedRegex(@"\{\d+:([^{}]*)\}")] private static partial Regex Item();

    /// <summary>Whether a diameter sign stands before the value, and the other texts before and after it (null when there is none).</summary>
    public static (bool DiameterSign, string? Prefix, string? Suffix) Parse(IEnumerable<string> lines)
    {
        var text = string.Join("\n", lines.Select(l => Item().IsMatch(l) ? string.Concat(Item().Matches(l).Select(m => m.Groups[1].Value)) : l));
        var at = text.IndexOf("@D", StringComparison.OrdinalIgnoreCase);
        // "@O" replaces the value by typed text.
        if (at < 0) return (false, null, null);
        var before = HoleNotes.PlainText(text[..at]);
        var prefix = before.Replace("⌀", "").Replace("Ø", "").Trim();
        var suffix = HoleNotes.PlainText(text[(at + 2)..]);
        return (prefix.Length < before.Trim().Length, prefix.Length == 0 ? null : prefix, suffix.Length == 0 ? null : suffix);
    }
}

public static class NoteMarkup
{
    /// <summary>
    /// The stored text of a note is also the shown one: it has no callout ("&amp;scale") and no formatting ("@+2@#",
    /// "@[...@]"). Then Creo need not be asked for the shown text.
    /// </summary>
    public static bool IsPlain(string raw) => raw.AsSpan().IndexOfAny('&', '@') < 0;
}

/// <summary>The text of a table cell, one entry per line, e.g. "{0:DIN-}{1:&amp;format}" is "DIN-&amp;format".</summary>
public static partial class CellText
{
    // The text itself may have braces: an item ends before the next one or at the end of the line.
    [GeneratedRegex(@"\{\d+:(.*?)\}(?=\{\d+:|$)", RegexOptions.Singleline)] private static partial Regex Item();

    public static string Of(IEnumerable<string> lines) =>
        string.Join("\n", lines.Select(l => Item().Replace(l.TrimEnd('\r', '\n'), "$1")));
}

public static partial class HoleThread
{
    [GeneratedRegex(@"^\s*(\d+\s*[xX]\s+)?(M\d+(?:\.\d+)?(?:[xX]\d+(?:\.\d+)?)?)(?![\d.])")] private static partial Regex Metric();

    /// <summary>The thread a hole note starts with, e.g. "M5" from "M5 ↧12"; null when it names none.</summary>
    public static string? Of(string? note) => note is not null && Metric().Match(note) is { Success: true } m ? m.Groups[2].Value : null;
}

/// <summary>A face that is no cylinder, as its box in model coordinates.</summary>
public sealed record FaceBox(double[] Min, double[] Max)
{
    /// <summary>The box around all faces, or null when there are none.</summary>
    public static FaceBox? Around(IReadOnlyCollection<FaceBox> faces) => faces.Count == 0 ? null : new FaceBox(
        [.. Enumerable.Range(0, 3).Select(i => faces.Min(f => f.Min[i]))], [.. Enumerable.Range(0, 3).Select(i => faces.Max(f => f.Max[i]))]);

    /// <summary>
    /// This box without what sticks out of the mesh: Creo gives the box of an outer cylinder without its trimming, so flats
    /// on it are missed. On round faces the mesh is a little too small, so differences up to 1 % of the side are left.
    /// </summary>
    public FaceBox CutTo(RawForm form)
    {
        double[] min = [.. Min], max = [.. Max];
        for (var i = 0; i < 3; i++)
        {
            double low = form.Min[i], high = low + form.Size[i], tolerance = 0.01 * form.Size[i];
            if (min[i] < low - tolerance) min[i] = low;
            if (max[i] > high + tolerance) max[i] = Math.Round(high, 3);
        }
        return new FaceBox(min, max);
    }
}

/// <summary>Finds which end of a hole is closed, from the geometry only, so that it works for cuts too.</summary>
public static class HoleEnds
{
    private const double Tolerance = 0.01;

    /// <param name="others">All holes of the part: a hole that goes on with another diameter is not closed there.</param>
    /// <param name="faces">Faces that are not cylinders: flat bottoms and drill tips are among them.</param>
    public static RawHole ToRaw(HoleRef hole, IReadOnlyList<HoleRef> others, IReadOnlyList<FaceBox> faces, string? thread)
    {
        // A face box is only exact for a hole along a model axis.
        var axis = Array.FindIndex(hole.Direction, x => Math.Abs(x) > 0.9998);
        bool? blind = null;
        var opening = hole.Direction;
        if (axis >= 0)
        {
            bool atStart = Closed(hole.Start, hole.Steps[0], -1), atEnd = Closed(hole.End, hole.Steps[^1], 1);
            if (atStart != atEnd)
            {
                blind = true;
                if (atEnd) opening = hole.Direction.Select(x => x == 0 ? 0 : -x).ToArray();
            }
            else if (!atStart) blind = false;
        }
        return new RawHole { Diameter = hole.Diameter, Steps = hole.Steps, Start = hole.Start, End = hole.End, Opening = opening, Blind = blind, Thread = thread };

        // A face inside the hole's outline that starts at this end and goes away from the hole (or is flat there).
        bool Closed(double[] end, double diameter, int away)
        {
            var sign = away * Math.Sign(hole.Direction[axis]);
            foreach (var f in faces)
            {
                double near = sign > 0 ? f.Min[axis] : f.Max[axis], far = sign > 0 ? f.Max[axis] : f.Min[axis];
                if (Math.Abs(near - end[axis]) > Tolerance) continue;
                var inside = Enumerable.Range(0, 3).Where(i => i != axis).All(i =>
                    f.Min[i] >= end[i] - diameter / 2 - Tolerance && f.Max[i] <= end[i] + diameter / 2 + Tolerance && f.Min[i] < end[i] + Tolerance && f.Max[i] > end[i] - Tolerance);
                if (!inside) continue;
                var goesOn = others.Any(o => !ReferenceEquals(o, hole) && o.AxisGroup == hole.AxisGroup &&
                    (Math.Abs(o.Start[axis] - far) <= Tolerance || Math.Abs(o.End[axis] - far) <= Tolerance));
                if (!goesOn) return true;
            }
            return false;
        }
    }
}

/// <summary>The measuring line of a linear or ordinate dimension on the sheet, from the DXF export.</summary>
/// <param name="Angle">Degrees, 0 to under 180.</param>
/// <param name="Ordinate">Measured from a common zero: From is on the zero line, To is the point measured to.</param>
public sealed record LinearGeometry(double Angle, Point2 From, Point2 To, bool Ordinate = false)
{
    /// <summary>Null when the DXF dimension is not linear or has no extension line origins.</summary>
    public static LinearGeometry? Of(DxfDimension? d)
    {
        if (d is { Kind: 6, P10: { } zero, P13: { } to }) return new LinearGeometry(d.Angle, zero, to, Ordinate: true);
        if (d is not { Kind: 0 or 1, P13: { } a, P14: { } b }) return null;
        // An aligned dimension measures along the line between its two points.
        var angle = d.Kind == 0 ? d.Angle : Math.Atan2(b.Y - a.Y, b.X - a.X) * 180 / Math.PI;
        angle = Math.Round(((angle % 180) + 180) % 180, 3);
        return new LinearGeometry(angle >= 180 ? 0 : angle, a, b);
    }
}
