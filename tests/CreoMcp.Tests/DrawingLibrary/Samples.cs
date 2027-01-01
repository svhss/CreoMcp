using CreoMcp.Core.DrawingLibrary;

namespace CreoMcp.Tests.DrawingLibrary;

/// <summary>Made-up parts and drawings.</summary>
internal static class Samples
{
    /// <summary>A plate: 60 x 40 x 8, thickness along Y, two through holes 6.6 along Y at x = -12 and 20.</summary>
    public static RawPart Plate(double length = 60, double width = 40, double thickness = 8, string file = "plate.prt") => new()
    {
        FileName = file, Material = "ST37-2",
        BoxMin = [-length / 2, -thickness / 2, -width / 2], BoxMax = [length / 2, thickness / 2, width / 2],
        Volume = length * width * thickness * 0.97,
        FeatureTypes = new Dictionary<string, int> { ["DATUM_PLANE"] = 3, ["COORD_SYS"] = 1, ["PROTRUSION"] = 1, ["HOLE"] = 2 },
        Holes = [Hole(6.6, [-12, -thickness / 2, 0], [-12, thickness / 2, 0]), Hole(6.6, [20, -thickness / 2, 0], [20, thickness / 2, 0])],
    };

    /// <summary>A shaft: 12 diameter, 150 long along Y, M5 blind hole on the axis.</summary>
    public static RawPart Shaft() => new()
    {
        FileName = "shaft.prt", BoxMin = [-6, -75, -6], BoxMax = [6, 75, 6], Volume = 16700,
        FeatureTypes = new Dictionary<string, int> { ["PROTRUSION"] = 1, ["HOLE"] = 1, ["CHAMFER"] = 1 },
        Holes = [Hole(4.2, [0, 62, 0], [0, 75, 0], blind: true, thread: "M5")],
        OuterCylinders = [new RawCylinder { Diameter = 12, Axis = [0, -1, 0], Length = 148 }],
    };

    public static RawPart Box(double x, double y, double z, double volume, params RawCylinder[] outer) =>
        new() { FileName = "box.prt", BoxMin = [0, 0, 0], BoxMax = [x, y, z], Volume = volume, OuterCylinders = outer };

    public static RawHole Hole(double diameter, double[] start, double[] end, bool? blind = false, string? thread = null) => new()
    {
        Diameter = diameter, Steps = [diameter], Start = start, End = end, Blind = blind, Thread = thread,
        Opening = [end[0] - start[0], end[1] - start[1], end[2] - start[2]],
    };

    // Views of the plate in scale 1:1, first angle: the top view (x right, -z up) is the main view, the front view below it.
    public static RawView Top => new() { Name = "top", Box = [70, 180, 130, 220], RowX = [1, 0, 0, 100], RowY = [0, 0, -1, 200], Scale = 1, Style = "hidden_line" };
    public static RawView Front => new() { Name = "front", Box = [70, 146, 130, 154], RowX = [1, 0, 0, 100], RowY = [0, 1, 0, 150], Scale = 1, Style = "no_hidden" };

    public static RawDimension Linear(string symbol, double value, string view, double angle, double[] from, double[] to, double[] position) =>
        new() { Symbol = symbol, Value = value, Type = "linear", View = view, Angle = angle, From = from, To = to, Position = position };

    public static RawDrawing PlateDrawing(string name = "plate", RawPart? part = null) => new()
    {
        FileName = name + ".drw", ModelFile = (part ?? Plate()).FileName, Part = part ?? Plate(),
        Sheets = [new RawSheet { Number = 1, Width = 210, Height = 297, Format = "A4_FORMAT.frm", Scale = 1 }],
        Views = [Top, Front],
        Dimensions =
        [
            Linear("d1", 60, "top", 0, [70, 180], [130, 180], [100, 170]),
            Linear("ad5", 32, "top", 0, [88, 200], [120, 200], [104, 230]) with { UpperDeviation = 0.1, LowerDeviation = -0.1 },
            Linear("d2", 8, "front", 90, [130, 146], [130, 154], [140, 150]),
        ],
        Notes = [new RawNote { Id = 7, RawText = "&Note_0:FID_118\n(2x)", Text = "Ø6.6 - THRU\n(2x)", View = "top", HasLeader = true, Position = [140, 225] }],
        Symbols = [new RawSymbol { Id = 3, Definition = "SURFACE_FINISH" }],
        TitleBlockFields = ["MATERIAL_GRADE", "DRAWING_NO"],
        TitleBlockValues = new Dictionary<string, string> { ["MATERIAL_GRADE"] = "ST37-2" },
    };

    public static DrawingSource Source(string path = @"C:\in\plate.drw", string hash = "aa") => new()
    {
        Path = path, Version = 3, SizeBytes = 1234, ModifiedUtc = new DateTime(2026, 9, 15, 8, 0, 0, DateTimeKind.Utc), Hash = hash, Tags = ["test"], Quality = "good",
    };
}
