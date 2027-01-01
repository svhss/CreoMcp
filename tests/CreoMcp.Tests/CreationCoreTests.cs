using CreoMcp.Core.Assembly;
using CreoMcp.Core.Dto;
using CreoMcp.Core.Errors;
using CreoMcp.Core.Mapkeys;
using CreoMcp.Core.References;
using CreoMcp.Core.Udf;
using CreoMcp.Host.Tools;

namespace CreoMcp.Tests;

/// <summary>M7 pieces that need no Creo: reference strings, the UDF library, mapkey files, constraint checks.</summary>
public sealed class CreationCoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "creomcp-udf-" + Guid.NewGuid().ToString("N"));

    public CreationCoreTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    private static ErrorCode Code(Action a) => Assert.Throws<CreoException>(a).Error.Code;

    // ---- reference strings

    [Theory]
    [InlineData("datum:TOP", ReferenceKind.Datum, "TOP", null)]
    [InlineData("csys:CS0", ReferenceKind.Csys, "CS0", null)]
    [InlineData("geom:surface:271", ReferenceKind.Surface, null, 271)]
    [InlineData("geom:edge:12", ReferenceKind.Edge, null, 12)]
    [InlineData("GEOM:AXIS:5", ReferenceKind.Axis, null, 5)]
    public void Parses_reference_strings(string text, ReferenceKind kind, string? name, int? id)
    {
        var r = ReferenceString.Parse(text);
        Assert.Equal(kind, r.Kind);
        Assert.Equal(name, r.Name);
        Assert.Equal(id, r.Id);
        Assert.False(r.InComponent);
    }

    [Fact]
    public void Parses_component_paths()
    {
        var r = ReferenceString.Parse("comp:12/comp:7/datum:A_1");
        Assert.Equal([12, 7], r.ComponentPath);
        Assert.Equal("A_1", r.Name);
    }

    [Theory]
    [InlineData("")]
    [InlineData("TOP")]
    [InlineData("datum:")]
    [InlineData("geom:surface:x")]
    [InlineData("geom:face:3")]
    [InlineData("comp:x/datum:TOP")]
    [InlineData("comp:40")]
    [InlineData("plane:TOP")]
    [InlineData("feature:EXTRUDE_1/surface:top")]
    public void Rejects_bad_reference_strings(string text) =>
        Assert.Equal(ErrorCode.InvalidArgument, Code(() => ReferenceString.Parse(text)));

    // ---- UDF library

    private void WriteUdf(string name, string? json)
    {
        File.WriteAllText(Path.Combine(_dir, name + ".gph"), "#UGC");
        if (json is not null) File.WriteAllText(Path.Combine(_dir, name + ".json"), json);
    }

    private const string HoleJson = """
        { "description": "hole", "scale": "same_dims", "quadrant": "required",
          "references": [ { "prompt": "embedding surface?", "type": "plane" }, { "prompt": "right surface" } ],
          "variant_dimensions": [ { "name": "d11", "default": 5 } ] }
        """;

    private static PlaceUdfInput Input(Dictionary<string, string> refs, Dictionary<string, double>? vars = null, double[]? quadrant = null, string? scale = null) =>
        new() { Udf = "hole", References = refs, VariantDimensions = vars, Quadrant = quadrant ?? [1, 2, 3], Scale = scale };

    [Fact]
    public void Lists_udfs_and_warns_about_missing_description_files()
    {
        WriteUdf("hole", HoleJson);
        WriteUdf("bare", null);
        var (udfs, warnings) = new UdfLibrary(_dir).List();
        var hole = Assert.Single(udfs);
        Assert.Equal("hole", hole.Name);
        Assert.True(hole.QuadrantRequired);
        Assert.Equal(["embedding surface?", "right surface"], hole.References.Select(r => r.Prompt));
        Assert.Contains(warnings, w => w.Contains("bare"));
    }

    [Fact]
    public void Plans_a_valid_call_with_exact_prompts()
    {
        WriteUdf("hole", HoleJson);
        var plan = new UdfLibrary(_dir).Plan(Input(
            new() { ["Embedding Surface?"] = "geom:surface:1", ["right surface"] = "datum:RIGHT" }, new() { ["D11"] = 6.6 }));
        Assert.Equal("embedding surface?", plan.References[0].Prompt);
        Assert.Equal("plane", plan.References[0].Type);
        Assert.Equal(("d11", 6.6), plan.VariantDimensions[0]);
        Assert.Equal(UdfScaleMode.SameDims, plan.Scale);
        Assert.EndsWith("hole.gph", plan.GphPath);
    }

    [Fact]
    public void Refuses_calls_that_would_make_Creo_prompt()
    {
        WriteUdf("hole", HoleJson);
        var lib = new UdfLibrary(_dir);
        var ok = new Dictionary<string, string> { ["embedding surface?"] = "geom:surface:1", ["right surface"] = "datum:RIGHT" };
        // a missing prompt, an unknown prompt, an unknown variant, no quadrant, a bad scale
        Assert.Equal(ErrorCode.InvalidArgument, Code(() => lib.Plan(Input(new() { ["right surface"] = "datum:RIGHT" }))));
        Assert.Equal(ErrorCode.InvalidArgument, Code(() => lib.Plan(Input(new(ok) { ["left surface"] = "datum:X" }))));
        Assert.Equal(ErrorCode.InvalidArgument, Code(() => lib.Plan(Input(ok, new() { ["d3"] = 1 }))));
        Assert.Equal(ErrorCode.InvalidArgument, Code(() => lib.Plan(Input(ok) with { Quadrant = null })));
        Assert.Equal(ErrorCode.InvalidArgument, Code(() => lib.Plan(Input(ok, scale: "big"))));
        Assert.Equal((UdfScaleMode.Custom, 0.5), UdfLibrary.ParseScale("0.5", "scale"));
    }

    [Fact]
    public void Refuses_unknown_udfs_and_udfs_without_description()
    {
        WriteUdf("bare", null);
        var lib = new UdfLibrary(_dir);
        Assert.Equal(ErrorCode.ModelNotFound, Code(() => lib.Load("nothing")));
        Assert.Equal(ErrorCode.NotSupportedByBackend, Code(() => lib.Load("bare")));
        Assert.Equal(ErrorCode.InvalidArgument, Code(() => lib.Load("../bare")));
        WriteUdf("broken", "{ \"references\": [] }");
        Assert.Equal(ErrorCode.InvalidArgument, Code(() => lib.Load("broken")));
    }

    [Fact]
    public void The_repository_hole_description_file_is_valid()
    {
        var src = Path.Combine(Integration.CreoHost.RepoRoot, "creo", "udf", "hole_quadrant.json");
        File.Copy(src, Path.Combine(_dir, "hole_quadrant.json"));
        File.WriteAllText(Path.Combine(_dir, "hole_quadrant.gph"), "#UGC");
        var (info, _) = new UdfLibrary(_dir).Load("hole_quadrant");
        Assert.Equal(["embedding surface?", "right surface", "front surface"], info.References.Select(r => r.Prompt));
        Assert.True(info.QuadrantRequired);
    }

    // ---- mapkeys

    [Fact]
    public void Parses_mapkeys_with_labels_and_continuation_lines()
    {
        var text = "\uFEFFmapkey $F1 ;~ Activate `main_dlg_cur` `page_Layout_control_btn` 1;\n" +
                   "! comment\n" +
                   "mapkey rr @MAPKEY_LABELReset Numbers;\\\n" +
                   "mapkey(continued) ~ Activate `a` `b`;\\\n" +
                   "mapkey(continued) ~ Command `ProCmdRegenPart` ;\n" +
                   "mapkey nm @MAPKEY_NAMEsome name;@MAPKEY_LABELLabel;~ Command `X` ;\n";
        var all = MapkeyFile.Parse(text);
        Assert.Equal(["$F1", "rr", "nm"], all.Select(m => m.Name));
        Assert.Equal("~ Activate `main_dlg_cur` `page_Layout_control_btn` 1;", all[0].Macro);
        Assert.Null(all[0].Label);
        Assert.Equal("Reset Numbers", all[1].Label);
        Assert.Equal("~ Activate `a` `b`;~ Command `ProCmdRegenPart` ;", all[1].Macro);
        Assert.Equal("Label", all[2].Label);
        Assert.Equal("~ Command `X` ;", all[2].Macro);
    }

    [Fact]
    public void Finds_mapkeys_only_in_the_work_folder_file()
    {
        Assert.Equal(ErrorCode.NotSupportedByBackend, Code(() => MapkeyFile.Find(_dir, "x")));
        File.Copy(Path.Combine(Integration.CreoHost.RepoRoot, "creo", "mapkeys.pro"), Path.Combine(_dir, MapkeyFile.FileName));
        var mk = MapkeyFile.Find(_dir, "MCP_REGEN");
        Assert.Equal("mcp_regen", mk.Name);
        Assert.Contains("ProCmdRegenPart", mk.Macro);
        var ex = Assert.Throws<CreoException>(() => MapkeyFile.Find(_dir, "nope"));
        Assert.Contains("mcp_regen", ex.Error.Hint);
    }

    // ---- constraints

    [Fact]
    public void Checks_constraints()
    {
        ConstraintInput C(string type, string? a = "datum:ASM_TOP", string? c = "datum:TOP", double? off = null) =>
            new() { Type = type, AssemblyRef = a, ComponentRef = c, Offset = off };
        Assert.Equal(["align", "mate_offset"], ConstraintTypes.Check([C("align"), C("MATE_OFFSET", off: 5)]).Select(t => t.Name));
        Assert.Single(ConstraintTypes.Check([C("default", null, null)]));
        Assert.Equal(ErrorCode.InvalidArgument, Code(() => ConstraintTypes.Check([])));
        Assert.Equal(ErrorCode.InvalidArgument, Code(() => ConstraintTypes.Check([C("glue")])));
        Assert.Equal(ErrorCode.InvalidArgument, Code(() => ConstraintTypes.Check([C("align", c: null)])));
        Assert.Equal(ErrorCode.InvalidArgument, Code(() => ConstraintTypes.Check([C("align_offset")])));
        Assert.Equal(ErrorCode.InvalidArgument, Code(() => ConstraintTypes.Check([C("align", off: 2)])));
        Assert.Equal(ErrorCode.InvalidArgument, Code(() => ConstraintTypes.Check([C("default")])));
        Assert.Equal(ErrorCode.InvalidArgument, Code(() => ConstraintTypes.Check([C("default", null, null), C("align")])));
    }

    [Fact]
    public void Every_constraint_type_is_named_in_the_tool_description()
    {
        foreach (var t in ConstraintTypes.All)
        {
            Assert.Matches($@"(^|[\s,])({t.Name})([\s,]|$)", CreationTools.ConstraintTypesList);
        }
        // and each enum member exists in the interop assembly (no magic numbers)
        var pfc = Type.GetType("pfcls.EpfcComponentConstraintType, Interop.pfcls", throwOnError: true)!;
        foreach (var t in ConstraintTypes.All) Assert.True(Enum.IsDefined(pfc, Enum.Parse(pfc, t.PfcName)), t.PfcName);
    }
}
