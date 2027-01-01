using System.Globalization;
using System.Text.RegularExpressions;
using CreoMcp.Core.DrawingLibrary;
using CreoMcp.Core.Errors;

namespace CreoMcp.Library;

// What the AI gets from the library (find_similar_drawings and get_drawing_example). No folder names: they hold customer names.

public sealed record SimilarDrawings
{
    public required string Model { get; init; }
    public required PartSummary Part { get; init; }
    public required LibraryCounts Library { get; init; }
    public IReadOnlyList<ExampleSummary> Matches { get; init; } = [];
    /// <summary>What more than half of the matches have in common, e.g. "4 of 5 use 2 views". Only those of the newest standard when there are two or more.</summary>
    public IReadOnlyList<string>? CommonPattern { get; init; }
    /// <summary>What more than half of all drawings of the newest standard do for this shape class, similar part or not.</summary>
    public IReadOnlyList<string>? NewestStandardPattern { get; init; }
    public string? Message { get; init; }
    public IReadOnlyList<string>? Warnings { get; init; }
}

public sealed record LibraryCounts(int Drawings, int SameShape);

public sealed record PartSummary(string Shape, double[]? Size, IReadOnlyList<string> Holes, string? Material);

public sealed record ExampleSummary
{
    public required long Id { get; init; }
    public required string Drawing { get; init; }
    public string? Quality { get; init; }
    /// <summary>1 = the same in everything compared.</summary>
    public required double Similarity { get; init; }
    public required IReadOnlyList<string> Why { get; init; }
    public required PartSummary Part { get; init; }
    public required IReadOnlyList<SheetSummary> Sheets { get; init; }
    public required IReadOnlyList<ViewSummary> Views { get; init; }
    public required HoleSummary? Holes { get; init; }
    /// <summary>Notes that belong to a view, without hole notes and labels.</summary>
    public IReadOnlyList<string>? ViewNotes { get; init; }
    /// <summary>Notes and symbols that belong to no view. They mostly come with the drawing template.</summary>
    public IReadOnlyList<string>? SheetNotes { get; init; }
    public IReadOnlyList<string>? SheetSymbols { get; init; }
}

public sealed record SheetSummary(int Number, string Size, string? Format, string? Scale);

/// <param name="Scale">Only when the view has its own.</param>
/// <param name="Dimensions">Purpose: number of dimensions in this view.</param>
/// <param name="Symbols">Symbol definition (the company's own name): how often it points into this view.</param>
public sealed record ViewSummary(string Role, string? LooksAt, string? Style, string? Scale, IReadOnlyDictionary<string, int>? Dimensions, int? HoleNotes,
    IReadOnlyDictionary<string, int>? Symbols);

/// <param name="Annotation">hole_notes, dimensions, hole_notes_and_dimensions, hole_chart or none.</param>
public sealed record HoleSummary(string Annotation, IReadOnlyList<string>? NoteExamples);

public sealed record DrawingExample
{
    public required long Id { get; init; }
    public required string Drawing { get; init; }
    public string? Quality { get; init; }
    public required string Model { get; init; }
    public required PartFingerprint Part { get; init; }
    public required IReadOnlyList<SheetSummary> Sheets { get; init; }
    public required IReadOnlyList<ExampleView> Views { get; init; }
    public required IReadOnlyList<ExampleDimension> Dimensions { get; init; }
    public required IReadOnlyList<ExampleNote> Notes { get; init; }
    /// <summary>Texts of the drawing's own tables, e.g. a hole chart, cell by cell.</summary>
    public IReadOnlyList<string>? TableCells { get; init; }
    public required IReadOnlyList<ExampleSymbol> Symbols { get; init; }
    public required IReadOnlyList<string> TitleBlockFields { get; init; }
    public required IReadOnlyDictionary<string, string> TitleBlockValues { get; init; }
    public IReadOnlyList<string>? Warnings { get; init; }
}

/// <param name="Box">Outline on the sheet, not larger than the part: min x, min y, max x, max y.</param>
public sealed record ExampleView(string Name, int Sheet, string Role, string? Parent, string? LooksAt, double[] Box, string? Scale, string? Style, string? TangentEdges);

public sealed record ExampleDimension(string Text, string Type, string Purpose, string? View, string Source, string? Side, double? Distance, double[]? Position);

public sealed record ExampleNote(string Kind, string Text, int Sheet, string? View, bool Leader, double[]? Position);

public sealed record ExampleSymbol(string Definition, int Sheet, string? View, double[]? Position);

/// <summary>Makes short answers for the AI from the stored drawings.</summary>
public static partial class DrawingExamples
{
    public const int MaxLimit = 10;
    private const int NoteExamples = 3;

    /// <summary>Drawings of parts like this one, with what they have in common.</summary>
    public static SimilarDrawings Find(LibraryStore store, RawPart part, int limit)
    {
        if (limit is < 1 or > MaxLimit) throw new CreoException(ErrorCode.InvalidArgument, $"limit {limit} is not valid.", $"Give a number from 1 to {MaxLimit}, e.g. 5.");
        var print = PartShape.Fingerprint(part);
        if (print.Longest is null)
            throw new CreoException(ErrorCode.InvalidArgument, $"{part.FileName} has no solid geometry to compare.", "Use this tool when the part is modeled.");

        var shapes = store.CountByShape();
        var counts = new LibraryCounts(shapes.Values.Sum(), shapes.GetValueOrDefault(print.Shape));
        var found = store.FindSimilar(print, limit, excludeModel: part.FileName).Select(m => (Match: m, Drawing: store.Get(m.Id)!)).ToList();
        var newest = found.Where(f => f.Match.NewestStandard).ToList();
        var standard = CommonPattern(store.NewestStandard(print.Shape, excludeModel: part.FileName));
        var old = store.CountOldRules();
        return new SimilarDrawings
        {
            Model = part.FileName, Part = Part(print), Library = counts,
            Matches = found.Select(f => Summary(f.Match, f.Drawing)).ToList(),
            CommonPattern = NullIfEmpty(CommonPattern((newest.Count >= 2 ? newest : found).Select(f => f.Drawing).ToList())),
            NewestStandardPattern = NullIfEmpty(standard),
            Message = found.Count > 0 ? null
                : $"No drawing in the library is close enough to this {Words(print.Shape)} part ({counts.SameShape} of {counts.Drawings} drawings show one). {(standard.Count > 0 ? "Follow newest_standard_pattern" : "Work without examples")}; do not search again with another limit.",
            Warnings = old == 0 ? null : [$"{old} drawing(s) were calculated with other rules than this server has. The user can run 'creomcp-index derive'."],
        };
    }

    /// <summary>All facts of one drawing that help to make another one.</summary>
    public static DrawingExample Get(LibraryStore store, long id)
    {
        if (store.Get(id) is not { Raw: { } raw, Derived: { } derived } d)
            throw new CreoException(ErrorCode.InvalidArgument, $"The library has no drawing with id {id}.", "Use an id from the matches of find_similar_drawings.");
        var notes = raw.Notes.Zip(derived.Notes).ToList();
        return new DrawingExample
        {
            Id = id, Drawing = raw.FileName, Quality = d.Source.Quality, Model = raw.ModelFile,
            // The numbers of the form are only good for comparing.
            Part = derived.Part with { Form = null }, Sheets = Sheets(raw),
            Views = raw.Views.Zip(derived.Views, (v, w) => new ExampleView(v.Name, v.Sheet, w.Role, w.Parent, w.LooksAt, [.. DrawingRules.CutToPart(v, raw.Part).Box.Select(x => Math.Round(x, 1))], v.Scale is { } s ? ScaleText(s) : null, v.Style, v.TangentEdges)).ToList(),
            Dimensions = raw.Dimensions.Zip(derived.Dimensions, (x, w) => new ExampleDimension(DimensionText(x), x.Ordinate ? "ordinate" : x.Type, w.Purpose, x.View, w.Source, w.Side, w.Distance, x.Position)).ToList(),
            Notes = notes.Where(n => n.Second.Kind != NoteKind.TableCell)
                .Select(n => new ExampleNote(n.Second.Kind, n.First.Text ?? n.First.RawText, n.First.Sheet, n.Second.View, n.First.HasLeader, n.First.Position)).ToList(),
            TableCells = NullIfEmpty(notes.Where(n => n.Second.Kind == NoteKind.TableCell).Select(n => n.First.Text ?? n.First.RawText).ToList()),
            Symbols = raw.Symbols.Select(s => new ExampleSymbol(s.Definition, s.Sheet, s.View, s.Position)).ToList(),
            TitleBlockFields = raw.TitleBlockFields, TitleBlockValues = raw.TitleBlockValues, Warnings = NullIfEmpty(raw.Warnings),
        };
    }

    // ---------------------------------------------------------------- one match

    private static ExampleSummary Summary(DrawingMatch m, StoredDrawing d)
    {
        RawDrawing raw = d.Raw!;
        DerivedDrawing derived = d.Derived!;
        return new ExampleSummary
        {
            Id = m.Id, Drawing = m.FileName, Quality = d.Source.Quality, Similarity = Math.Round(1 - m.Distance, 2), Why = m.Reasons, Part = Part(m.Part),
            Sheets = Sheets(raw),
            Views = raw.Views.Zip(derived.Views, (v, w) =>
            {
                var purposes = derived.Dimensions.Where(x => x.View == v.Name).GroupBy(x => x.Purpose).OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal)
                    .ToDictionary(g => g.Key, g => g.Count());
                var notes = derived.Notes.Count(n => n.Kind == NoteKind.HoleNote && n.View == v.Name);
                var symbols = raw.Symbols.Where(x => x.View == v.Name).GroupBy(x => x.Definition).OrderBy(g => g.Key, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Count());
                return new ViewSummary(w.Role, w.LooksAt, v.Style, v is { OwnScale: true, Scale: { } s } ? ScaleText(s) : null, purposes.Count > 0 ? purposes : null, notes > 0 ? notes : null,
                    symbols.Count > 0 ? symbols : null);
            }).ToList(),
            Holes = Holes(d),
            ViewNotes = NullIfEmpty(GeneralNotes(d, inView: true)), SheetNotes = NullIfEmpty(GeneralNotes(d, inView: false)),
            SheetSymbols = NullIfEmpty(raw.Symbols.Where(s => s.View is null).Select(s => s.Definition).Distinct().Order(StringComparer.Ordinal).ToList()),
        };
    }

    private static PartSummary Part(PartFingerprint p) => new(p.Shape,
        p is { Longest: { } l, Middle: { } m, Shortest: { } s } ? [l, m, s] : null,
        p.HoleSizes.Select(h => $"{h.Count}x {h.Thread ?? "⌀" + Num(h.Diameter)}").ToList(), p.Material);

    private static List<SheetSummary> Sheets(RawDrawing raw) =>
        raw.Sheets.Select(s => new SheetSummary(s.Number, PaperSize(s.Width, s.Height), s.Format, s.Scale is { } x ? ScaleText(x) : null)).ToList();

    private static HoleSummary? Holes(StoredDrawing d)
    {
        if (d.Derived!.Part.HoleCount == 0) return null;
        var notes = d.Raw!.Notes.Zip(d.Derived.Notes).Where(n => n.Second.Kind == NoteKind.HoleNote).Select(n => n.First.Text ?? n.First.RawText).ToList();
        var dimensions = d.Derived.Dimensions.Any(x => x.Purpose is DimensionPurpose.HoleDiameter or DimensionPurpose.HoleDepth);
        // The labels beside the points tell a hole chart; its cells alone could be any table. A chart lists the sizes, so it goes first.
        var chart = d.Derived.Notes.Any(n => n.Kind == NoteKind.HoleChartLabel);
        var annotation = chart ? "hole_chart" : (notes.Count > 0, dimensions) switch
        {
            (true, true) => "hole_notes_and_dimensions", (true, false) => "hole_notes", (false, true) => "dimensions", _ => "none",
        };
        return new HoleSummary(annotation, NullIfEmpty(notes.Distinct().Take(NoteExamples).ToList()));
    }

    private static List<string> GeneralNotes(StoredDrawing d, bool inView) =>
        d.Raw!.Notes.Zip(d.Derived!.Notes).Where(n => n.Second.Kind == NoteKind.General && n.Second.View is not null == inView)
            .Select(n => OneSpace().Replace(n.First.Text ?? n.First.RawText, " ").Trim()).Distinct().ToList();

    /// <summary>Tabs and runs of spaces: the same note was typed with other ones on each sheet size.</summary>
    [GeneratedRegex(@"[ \t]+")]
    private static partial Regex OneSpace();

    // ---------------------------------------------------------------- what the matches have in common

    /// <summary>Only what more than half of them do, and at least two: a single drawing is no pattern.</summary>
    internal static List<string> CommonPattern(IReadOnlyList<StoredDrawing> drawings)
    {
        var result = new List<string>();
        if (drawings.Count < 2) return result;

        Most(drawings.Select(d => (string?)$"use {d.Raw!.Views.Count} view{(d.Raw.Views.Count == 1 ? "" : "s")}"));
        Most(drawings.Select(d => d.Raw!.Sheets is [var s, ..] ? $"are on {PaperSize(s.Width, s.Height)}" : null));
        Most(drawings.Select(d => d.Raw!.Sheets is [{ Scale: { } s }, ..] ? $"use the sheet scale {ScaleText(s)}" : null));
        Most(drawings.Select(d => d.Derived!.Views.FirstOrDefault(v => v.Role == ViewRole.Main) is { LooksAt: { } l } ? $"have a main view that looks {Looks(l)}" : null));
        Each(drawings.Select(d => d.Derived!.Views.Where(v => v.Role != ViewRole.Main)
            .Select(v => $"have {ViewWords(v.Role)}{(v.LooksAt is { } l ? $" that looks {Looks(l)}" : "")}")));
        Most(drawings.Select(HiddenLines));

        var holes = drawings.Where(d => d.Derived!.Part.HoleCount > 0).ToList();
        Most(holes.Select(d => Holes(d)!.Annotation switch
        {
            "hole_notes" => "give the holes with hole notes", "dimensions" => "give the holes with dimensions", "hole_chart" => "give the holes in a hole chart",
            "hole_notes_and_dimensions" => "give the holes with hole notes and dimensions", _ => null,
        }), holes.Count == drawings.Count ? "" : " with holes");
        var positions = drawings.Where(d => d.Derived!.Dimensions.Any(x => x.Purpose == DimensionPurpose.HolePosition)).ToList();
        var withPositions = positions.Count == drawings.Count ? "" : " with hole positions";
        Most(positions.Select(PositionView), withPositions);
        Most(positions.Select(OrdinatePositions), withPositions);

        // Not what belongs to no view: the template brings that to every drawing.
        Each(drawings.Select(d => d.Raw!.Symbols.Where(s => s.View is not null).Select(s => $"have the symbol {s.Definition} in a view")));
        Each(drawings.Select(d => GeneralNotes(d, inView: true).Select(n => $"have the note \"{n.ReplaceLineEndings(" / ")}\" in a view")));
        return result;

        void Most(IEnumerable<string?> facts, string of = "") => Each(facts.Select(f => f is null ? [] : new[] { f }.AsEnumerable()), of);

        // Every fact counts once per drawing.
        void Each(IEnumerable<IEnumerable<string>> facts, string of = "")
        {
            var all = facts.Select(f => f.Distinct().ToList()).ToList();
            result.AddRange(all.SelectMany(f => f).GroupBy(f => f).Where(g => g.Count() >= 2 && 2 * g.Count() > all.Count)
                .OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal).Select(g => $"{g.Count()} of {all.Count}{of} {g.Key}"));
        }
    }

    private static string? HiddenLines(StoredDrawing d)
    {
        var views = d.Raw!.Views.Zip(d.Derived!.Views).ToList();
        if (views.Count == 0 || views.Any(v => v.First.Style is null)) return null;
        var hidden = views.Where(v => v.First.Style == "hidden_line").Select(v => v.Second.Role).ToList();
        return hidden.Count == 0 ? "show no hidden lines" : hidden.All(r => r == ViewRole.Main) ? "show hidden lines in the main view only"
            : hidden.Count == views.Count ? "show hidden lines in all views" : null;
    }

    /// <summary>The role of the view that has most of the hole positions.</summary>
    private static string? PositionView(StoredDrawing d)
    {
        var view = d.Derived!.Dimensions.Where(x => x.Purpose == DimensionPurpose.HolePosition && x.View is not null)
            .GroupBy(x => x.View).OrderByDescending(g => g.Count()).FirstOrDefault()?.Key;
        return d.Derived.Views.FirstOrDefault(v => v.Name == view) is { } v ? $"have most hole positions in {(v.Role == ViewRole.Main ? "the main view" : ViewWords(v.Role))}" : null;
    }

    private static string? OrdinatePositions(StoredDrawing d)
    {
        var all = d.Raw!.Dimensions.Zip(d.Derived!.Dimensions).Where(x => x.Second.Purpose == DimensionPurpose.HolePosition).ToList();
        return 2 * all.Count(x => x.First.Ordinate) > all.Count ? "give most hole positions as ordinate dimensions from a common zero" : null;
    }

    private static string ViewWords(string role) => role switch
    {
        ViewRole.ProjectedLeft => "a view to the left", ViewRole.ProjectedRight => "a view to the right",
        ViewRole.ProjectedAbove => "a view above", ViewRole.ProjectedBelow => "a view below",
        ViewRole.Isometric => "an isometric view", ViewRole.Detail => "a detail view", _ => "another view",
    };

    private static string Looks(string looksAt) => looksAt switch
    {
        "along_axis" => "along the axis", "across_axis" => "across the axis", _ => "at the " + Words(looksAt),
    };

    // ---------------------------------------------------------------- texts

    /// <summary>The dimension as on the sheet, e.g. "⌀12 H7", "R3 (4x)" or "25 +0.1/-0.2".</summary>
    internal static string DimensionText(RawDimension x)
    {
        // "M" is stored with the diameter sign that Creo keeps for it; the sheet shows only the M.
        var before = x.Prefix ?? "";
        if (x.DiameterSign && x.Prefix != "M") before = "⌀" + before;
        if (x.Type == "radial" && !before.StartsWith('R')) before = "R" + before;
        var text = before + Num(x.Value) + (x.Type == "angular" ? "°" : "");
        if (x.Fit is not null) text += " " + x.Fit;
        if (x.UpperDeviation is { } up && x.LowerDeviation is { } low) text += up == -low ? $" ±{Num(up)}" : $" {Signed(up)}/{Signed(low)}";
        return x.Suffix is { } after ? text + " " + after.ReplaceLineEndings(" ").Trim() : text;
    }

    internal static string ScaleText(double scale) => scale >= 1 ? $"{Num(scale)}:1" : $"1:{Num(1 / scale)}";

    internal static string PaperSize(double width, double height)
    {
        double shorter = Math.Min(width, height), longer = Math.Max(width, height);
        (string Name, double Short, double Long)[] sizes = [("A4", 210, 297), ("A3", 297, 420), ("A2", 420, 594), ("A1", 594, 841), ("A0", 841, 1189)];
        var name = sizes.FirstOrDefault(s => Math.Abs(s.Short - shorter) <= 1 && Math.Abs(s.Long - longer) <= 1).Name;
        return name is null ? $"{Num(width)} x {Num(height)} mm" : $"{name} {(width > height ? "landscape" : "portrait")}";
    }

    private static string Num(double x) => Math.Round(x, 3).ToString("0.###", CultureInfo.InvariantCulture);
    private static string Signed(double x) => x > 0 ? "+" + Num(x) : Num(x);
    private static string Words(string s) => s.Replace('_', ' ');
    private static IReadOnlyList<T>? NullIfEmpty<T>(IReadOnlyList<T> list) => list.Count == 0 ? null : list;
}
