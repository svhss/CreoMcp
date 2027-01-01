using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace CreoMcp.Tests;

/// <summary>M7 tools over stdio with the fake backend: schemas, argument checks and result shapes.</summary>
public sealed class CreationToolsStdioTests : IAsyncLifetime
{
    private readonly string _work = Path.Combine(Path.GetTempPath(), "creomcp-create-" + Guid.NewGuid().ToString("N"));
    private McpClient _client = null!;

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(Path.Combine(_work, "udf"));
        Directory.CreateDirectory(Path.Combine(_work, "parts"));
        File.WriteAllText(Path.Combine(_work, "plate.prt"), "");
        File.WriteAllText(Path.Combine(_work, "parts", "pin.prt.2"), "");
        File.WriteAllText(Path.Combine(_work, "udf", "hole_quadrant.gph"), "#UGC");
        File.Copy(Path.Combine(Integration.CreoHost.RepoRoot, "creo", "udf", "hole_quadrant.json"), Path.Combine(_work, "udf", "hole_quadrant.json"));
        File.Copy(Path.Combine(Integration.CreoHost.RepoRoot, "creo", "mapkeys.pro"), Path.Combine(_work, "mapkeys.pro"));
        _client = await McpClient.CreateAsync(new StdioClientTransport(new StdioClientTransportOptions
        {
            Name = "creo-mcp",
            Command = "dotnet",
            Arguments = [Path.ChangeExtension(HostLocator.HostExe(), ".dll"), "--backend=fake", $"--workdir={_work}", $"--logdir={Path.Combine(_work, "_logs")}"],
        }));
    }

    public async Task DisposeAsync()
    {
        await _client.DisposeAsync();
        try { Directory.Delete(_work, recursive: true); } catch (IOException) { }
    }

    private async Task<JsonElement> Call(string tool, Dictionary<string, object?>? args = null)
    {
        var r = await _client.CallToolAsync(tool, args ?? []);
        var body = JsonDocument.Parse(Assert.IsType<TextContentBlock>(r.Content[0]).Text).RootElement.Clone();
        Assert.Equal(!body.GetProperty("ok").GetBoolean(), r.IsError == true);
        return body;
    }

    private async Task<JsonElement> Ok(string tool, Dictionary<string, object?>? args = null)
    {
        var body = await Call(tool, args);
        Assert.True(body.GetProperty("ok").GetBoolean(), body.ToString());
        return body.GetProperty("result");
    }

    private async Task<JsonElement> Err(string tool, Dictionary<string, object?>? args = null)
    {
        var body = await Call(tool, args);
        Assert.False(body.GetProperty("ok").GetBoolean(), body.ToString());
        return body.GetProperty("error");
    }

    private static readonly Dictionary<string, string> HoleRefs = new()
    {
        ["embedding surface?"] = "geom:surface:271", ["right surface"] = "datum:RIGHT", ["front surface"] = "datum:FRONT",
    };

    [Fact]
    public async Task Tools_are_listed_with_schemas()
    {
        var tools = await _client.ListToolsAsync();
        foreach (var name in new[] { "list_udfs", "place_udf", "new_assembly_from_template", "assemble_component", "interference_check", "run_mapkey" })
        {
            var t = Assert.Single(tools, x => x.Name == name);
            Assert.False(string.IsNullOrWhiteSpace(t.Description));
        }
        var schema = tools.Single(t => t.Name == "assemble_component").JsonSchema.ToString();
        Assert.Contains("assembly_ref", schema);
        Assert.Contains("component_ref", schema);
    }

    [Fact]
    public async Task List_and_place_udf()
    {
        var list = await Ok("list_udfs");
        var udf = Assert.Single(list.GetProperty("udfs").EnumerateArray());
        Assert.Equal("hole_quadrant", udf.GetProperty("name").GetString());
        Assert.Equal(3, udf.GetProperty("references").GetArrayLength());

        await Ok("open_model", new() { ["path"] = "plate.prt" });
        var placed = await Ok("place_udf", new() { ["udf"] = "hole_quadrant", ["references"] = HoleRefs, ["quadrant"] = new[] { 10.0, 4, 10 } });
        Assert.Equal("hole_quadrant", placed.GetProperty("udf").GetString());
        Assert.Equal(placed.GetProperty("group_id").GetInt32(), placed.GetProperty("features")[0].GetProperty("id").GetInt32());
        Assert.Equal("delete_feature", placed.GetProperty("undo").GetProperty("tool").GetString());
        Assert.True(placed.GetProperty("regen").GetProperty("regenerated").GetBoolean());

        // missing prompt, missing quadrant, unknown variant dimension, bad reference, unknown UDF
        var e = await Err("place_udf", new() { ["udf"] = "hole_quadrant", ["references"] = new Dictionary<string, string> { ["right surface"] = "datum:RIGHT" }, ["quadrant"] = new[] { 1.0, 1, 1 } });
        Assert.Equal("INVALID_ARGUMENT", e.GetProperty("code").GetString());
        Assert.Contains("embedding surface?", e.GetProperty("message").GetString());
        Assert.Equal("INVALID_ARGUMENT", (await Err("place_udf", new() { ["udf"] = "hole_quadrant", ["references"] = HoleRefs })).GetProperty("code").GetString());
        Assert.Equal("INVALID_ARGUMENT", (await Err("place_udf", new() { ["udf"] = "hole_quadrant", ["references"] = HoleRefs, ["quadrant"] = new[] { 1.0, 1, 1 }, ["variant_dimensions"] = new Dictionary<string, double> { ["d11"] = 3 } })).GetProperty("code").GetString());
        Assert.Equal("INVALID_ARGUMENT", (await Err("place_udf", new() { ["udf"] = "hole_quadrant", ["references"] = new Dictionary<string, string>(HoleRefs) { ["right surface"] = "RIGHT" }, ["quadrant"] = new[] { 1.0, 1, 1 } })).GetProperty("code").GetString());
        Assert.Equal("MODEL_NOT_FOUND", (await Err("place_udf", new() { ["udf"] = "slot", ["references"] = HoleRefs })).GetProperty("code").GetString());
    }

    [Fact]
    public async Task New_drawing_from_template()
    {
        var tool = (await _client.ListToolsAsync()).Single(t => t.Name == "new_drawing_from_template");
        Assert.Contains("front_view", tool.JsonSchema.ToString());

        Assert.Equal("NO_ACTIVE_MODEL", (await Err("new_drawing_from_template")).GetProperty("code").GetString());
        await Ok("open_model", new() { ["path"] = "plate.prt" });
        Assert.Equal("INVALID_ARGUMENT", (await Err("new_drawing_from_template", new() { ["views"] = "iso" })).GetProperty("code").GetString());
        Assert.Equal("INVALID_ARGUMENT", (await Err("new_drawing_from_template", new() { ["scale"] = -1.0 })).GetProperty("code").GetString());

        var d = await Ok("new_drawing_from_template", new() { ["template"] = "a4_drawing" });
        Assert.Equal("plate.drw", d.GetProperty("model").GetProperty("file_name").GetString());
        Assert.Equal("drawing", d.GetProperty("model").GetProperty("type").GetString());
        Assert.Equal("plate.prt", d.GetProperty("drawing_model").GetString());
        Assert.Equal("1:1", d.GetProperty("scale_text").GetString());
        Assert.Equal(new[] { "front", "side", "below" }, d.GetProperty("views").EnumerateArray().Select(v => v.GetProperty("role").GetString()));
        Assert.Equal("close_model", d.GetProperty("undo").GetProperty("tool").GetString());
        Assert.Contains(d.GetProperty("warnings").EnumerateArray(), w => w.GetString()!.Contains("not saved"));

        // the name is taken now; the drawing itself cannot be drawn
        Assert.Equal("FILE_EXISTS", (await Err("new_drawing_from_template", new() { ["model"] = "plate.prt" })).GetProperty("code").GetString());
        Assert.Equal("INVALID_ARGUMENT", (await Err("new_drawing_from_template", new() { ["model"] = "plate.drw", ["name"] = "x" })).GetProperty("code").GetString());
        var front = await Ok("new_drawing_from_template", new() { ["model"] = "plate.prt", ["name"] = "plate_front", ["views"] = "front", ["scale"] = 0.5 });
        Assert.Single(front.GetProperty("views").EnumerateArray());
        Assert.Equal("1:2", front.GetProperty("scale_text").GetString());
    }

    [Fact]
    public async Task Drawing_annotations()
    {
        var names = (await _client.ListToolsAsync()).Select(t => t.Name).ToHashSet();
        Assert.Superset(new HashSet<string> { "list_drawing_annotations", "add_drawing_note", "remove_drawing_note", "show_model_dimensions", "move_drawing_dimension" }, names);

        await Ok("open_model", new() { ["path"] = "plate.prt" });
        Assert.Equal("INVALID_ARGUMENT", (await Err("list_drawing_annotations")).GetProperty("code").GetString());
        await Ok("new_drawing_from_template", new() { ["name"] = "plate_ann" });

        var list = await Ok("list_drawing_annotations", new() { ["model"] = "plate_ann.drw" });
        Assert.Contains(list.GetProperty("title_block").EnumerateArray(), f => f.GetProperty("source").GetString() == "missing");

        Assert.Equal("INVALID_ARGUMENT", (await Err("add_drawing_note", new() { ["model"] = "plate_ann.drw", ["text"] = "x", ["position"] = new[] { 500.0, 10 } })).GetProperty("code").GetString());
        var note = await Ok("add_drawing_note", new() { ["model"] = "plate_ann.drw", ["text"] = "Line 1\nLine 2", ["position"] = new[] { 20.0, 90 } });
        var id = note.GetProperty("note").GetProperty("id").GetInt32();
        Assert.Equal("remove_drawing_note", note.GetProperty("undo").GetProperty("tool").GetString());
        await Ok("remove_drawing_note", new() { ["model"] = "plate_ann.drw", ["note_id"] = id });
        Assert.Equal("INVALID_ARGUMENT", (await Err("remove_drawing_note", new() { ["model"] = "plate_ann.drw", ["note_id"] = id })).GetProperty("code").GetString());

        Assert.Equal("INVALID_ARGUMENT", (await Err("move_drawing_dimension", new() { ["model"] = "plate_ann.drw", ["dimension"] = "d19", ["position"] = new[] { 40.0, 160 } })).GetProperty("code").GetString());
        var shown = await Ok("show_model_dimensions", new() { ["model"] = "plate_ann.drw" });
        Assert.Contains(shown.GetProperty("shown").EnumerateArray(), d => d.GetProperty("value").GetDouble() == 60);
        Assert.NotEmpty(shown.GetProperty("skipped").EnumerateArray());
        var moved = await Ok("move_drawing_dimension", new() { ["model"] = "plate_ann.drw", ["dimension"] = "d19", ["position"] = new[] { 40.0, 160 } });
        Assert.Equal(40, moved.GetProperty("dimension").GetProperty("position")[0].GetDouble());
        Assert.Equal("move_drawing_dimension", moved.GetProperty("undo").GetProperty("tool").GetString());

        var hid = await Ok("hide_drawing_dimensions", new() { ["model"] = "plate_ann.drw", ["dimensions"] = new[] { "d22" } });
        Assert.Equal("d22", hid.GetProperty("hidden")[0].GetProperty("symbol").GetString());
        Assert.Equal("INVALID_ARGUMENT", (await Err("hide_drawing_dimensions", new() { ["model"] = "plate_ann.drw", ["dimensions"] = new[] { "d22" } })).GetProperty("code").GetString());
        var hidUndo = hid.GetProperty("undo");
        await Ok(hidUndo.GetProperty("tool").GetString()!, JsonSerializer.Deserialize<Dictionary<string, object?>>(hidUndo.GetProperty("arguments").GetRawText()));
        Assert.Contains((await Ok("list_drawing_annotations", new() { ["model"] = "plate_ann.drw" })).GetProperty("dimensions").EnumerateArray(), x => x.GetProperty("symbol").GetString() == "d22");

        var holeNotes = await Ok("show_hole_notes", new() { ["model"] = "plate_ann.drw" });
        Assert.Equal("M6x12.0", holeNotes.GetProperty("shown")[0].GetProperty("text").GetString());
        Assert.Empty((await Ok("show_hole_notes", new() { ["model"] = "plate_ann.drw" })).GetProperty("shown").EnumerateArray());
        var noteId = holeNotes.GetProperty("shown")[0].GetProperty("note_id").GetInt32();
        var movedNote = await Ok("move_drawing_note", new() { ["model"] = "plate_ann.drw", ["note_id"] = noteId, ["position"] = new[] { 20.0, 200 } });
        Assert.Equal(20, movedNote.GetProperty("note").GetProperty("position")[0].GetDouble());
        Assert.Equal(60, movedNote.GetProperty("undo").GetProperty("arguments").GetProperty("position")[0].GetDouble());
        Assert.Equal("INVALID_ARGUMENT", (await Err("move_drawing_note", new() { ["model"] = "plate_ann.drw", ["note_id"] = 1, ["position"] = new[] { 20.0, 200 } })).GetProperty("code").GetString());

        Assert.Equal("INVALID_ARGUMENT", (await Err("add_hole_position_dimensions", new() { ["model"] = "plate_ann.drw", ["from_x"] = "top" })).GetProperty("code").GetString());
        var positions = await Ok("add_hole_position_dimensions", new() { ["model"] = "plate_ann.drw", ["from_x"] = "right" });
        Assert.Equal("right edge", positions.GetProperty("added")[0].GetProperty("from").GetString());
        await Ok(positions.GetProperty("undo").GetProperty("tool").GetString()!, JsonSerializer.Deserialize<Dictionary<string, object?>>(positions.GetProperty("undo").GetProperty("arguments").GetRawText()));

        Assert.Equal("INVALID_ARGUMENT", (await Err("dimension_from_base", new() { ["model"] = "plate_ann.drw", ["from_y"] = "left" })).GetProperty("code").GetString());
        Assert.Equal("INVALID_ARGUMENT", (await Err("dimension_from_base", new() { ["model"] = "plate_ann.drw", ["keep"] = new[] { "d999" } })).GetProperty("code").GetString());
        var based = await Ok("dimension_from_base", new() { ["model"] = "plate_ann.drw" });
        Assert.Equal("left", based.GetProperty("base")[0].GetProperty("x").GetString());
        var gone = based.GetProperty("replaced")[0].GetProperty("symbol").GetString();
        // The undo is a list: the new ones off, the old ones back.
        foreach (var call in based.GetProperty("undo").EnumerateArray())
            await Ok(call.GetProperty("tool").GetString()!, JsonSerializer.Deserialize<Dictionary<string, object?>>(call.GetProperty("arguments").GetRawText()));
        var after = (await Ok("list_drawing_annotations", new() { ["model"] = "plate_ann.drw" })).GetProperty("dimensions").EnumerateArray().Select(x => x.GetProperty("symbol").GetString()).ToList();
        Assert.Contains(gone, after);
        Assert.DoesNotContain("ad2", after);

        Assert.Equal("INVALID_ARGUMENT", (await Err("dimension_chamfers", new() { ["model"] = "plate_ann.drw", ["view"] = "nowhere" })).GetProperty("code").GetString());
        var chamfers = await Ok("dimension_chamfers", new() { ["model"] = "plate_ann.drw" });
        Assert.Equal("1x45° (2x)", chamfers.GetProperty("added")[0].GetProperty("text").GetString());
        Assert.Empty((await Ok("dimension_chamfers", new() { ["model"] = "plate_ann.drw" })).GetProperty("added").EnumerateArray());
        foreach (var call in chamfers.GetProperty("undo").EnumerateArray())
            await Ok(call.GetProperty("tool").GetString()!, JsonSerializer.Deserialize<Dictionary<string, object?>>(call.GetProperty("arguments").GetRawText()));

        Assert.Equal("INVALID_ARGUMENT", (await Err("add_projected_view", new() { ["model"] = "plate_ann.drw", ["side"] = "behind" })).GetProperty("code").GetString());
        var added = await Ok("add_projected_view", new() { ["model"] = "plate_ann.drw", ["side"] = "above" });
        Assert.Equal("bottom_2", added.GetProperty("view").GetProperty("name").GetString());
        await Ok(added.GetProperty("undo").GetProperty("tool").GetString()!, JsonSerializer.Deserialize<Dictionary<string, object?>>(added.GetProperty("undo").GetProperty("arguments").GetRawText()));
        var notesUndo = holeNotes.GetProperty("undo");
        Assert.Equal(1, (await Ok(notesUndo.GetProperty("tool").GetString()!, JsonSerializer.Deserialize<Dictionary<string, object?>>(notesUndo.GetProperty("arguments").GetRawText()))).GetProperty("note_ids").GetArrayLength());
        Assert.Equal("INVALID_ARGUMENT", (await Err("remove_drawing_note", new() { ["model"] = "plate_ann.drw" })).GetProperty("code").GetString());

        Assert.Equal(3, (await Ok("show_model_axes", new() { ["model"] = "plate_ann.drw" })).GetProperty("views").GetArrayLength());
        var lines = await Ok("add_center_lines", new() { ["model"] = "plate_ann.drw" });
        Assert.NotEmpty(lines.GetProperty("created").EnumerateArray());
        var linesUndo = lines.GetProperty("undo");
        Assert.Equal("remove_center_lines", linesUndo.GetProperty("tool").GetString());
        Assert.NotEmpty((await Ok("remove_center_lines", JsonSerializer.Deserialize<Dictionary<string, object?>>(linesUndo.GetProperty("arguments").GetRawText()))).GetProperty("removed").EnumerateArray());

        var viewList = (await Ok("list_drawing_views", new() { ["model"] = "plate_ann.drw" })).GetProperty("views").EnumerateArray().ToList();
        Assert.Equal(["left_2"], viewList.Where(v => v.GetProperty("empty").GetBoolean()).Select(v => v.GetProperty("name").GetString()));
        var styled = await Ok("set_view_display", new() { ["model"] = "plate_ann.drw", ["style"] = "hidden line", ["views"] = new[] { "main_view" } });
        Assert.Equal("hidden_line", styled.GetProperty("views")[0].GetProperty("style").GetString());
        Assert.Equal("no_hidden", styled.GetProperty("undo").GetProperty("arguments").GetProperty("style").GetString());
        Assert.Equal("INVALID_ARGUMENT", (await Err("set_view_display", new() { ["model"] = "plate_ann.drw" })).GetProperty("code").GetString());
        Assert.Equal("INVALID_ARGUMENT", (await Err("delete_drawing_views", new() { ["model"] = "plate_ann.drw" })).GetProperty("code").GetString());
        Assert.Equal("left_2", Assert.Single((await Ok("delete_drawing_views", new() { ["model"] = "plate_ann.drw", ["empty_only"] = true })).GetProperty("deleted").EnumerateArray()).GetProperty("name").GetString());

        var arranged = await Ok("arrange_drawing_dimensions", new() { ["model"] = "plate_ann.drw" });
        Assert.NotEmpty(arranged.GetProperty("moved").EnumerateArray());
        var undoMoves = arranged.GetProperty("undo");
        Assert.Equal("move_drawing_dimensions", undoMoves.GetProperty("tool").GetString());
        await Ok("move_drawing_dimensions", JsonSerializer.Deserialize<Dictionary<string, object?>>(undoMoves.GetProperty("arguments").GetRawText()));
        Assert.Equal("INVALID_ARGUMENT", (await Err("move_drawing_dimensions", new() { ["model"] = "plate_ann.drw", ["moves"] = new[] { new Dictionary<string, object?> { ["dimension"] = "nope", ["position"] = new[] { 10.0, 10 } } } })).GetProperty("code").GetString());

        var cleaned = await Ok("cleanup_drawing_dimensions", new() { ["model"] = "plate_ann.drw", ["arrange_first"] = false, ["increment"] = 7 });
        var firstMove = cleaned.GetProperty("moved")[0];
        Assert.Equal(7, firstMove.GetProperty("to")[1].GetDouble() - firstMove.GetProperty("from")[1].GetDouble(), 6);
        var cleanUndo = cleaned.GetProperty("undo");
        Assert.Equal("move_drawing_dimensions", cleanUndo.GetProperty("tool").GetString());
        await Ok("move_drawing_dimensions", JsonSerializer.Deserialize<Dictionary<string, object?>>(cleanUndo.GetProperty("arguments").GetRawText()));
        Assert.Equal("INVALID_ARGUMENT", (await Err("cleanup_drawing_dimensions", new() { ["model"] = "plate_ann.drw", ["offset"] = 0 })).GetProperty("code").GetString());

        var centered = await Ok("center_drawing_views", new() { ["model"] = "plate_ann.drw" });
        Assert.NotEmpty(centered.GetProperty("views").EnumerateArray());
        Assert.Equal(4, centered.GetProperty("free_area").GetArrayLength());
        var centerUndo = centered.GetProperty("undo");
        Assert.Equal("center_drawing_views", centerUndo.GetProperty("tool").GetString());
        var movedBack = await Ok("center_drawing_views", JsonSerializer.Deserialize<Dictionary<string, object?>>(centerUndo.GetProperty("arguments").GetRawText()));
        Assert.Equal(-centered.GetProperty("shift")[0].GetDouble(), movedBack.GetProperty("shift")[0].GetDouble(), 6);
        Assert.Equal("INVALID_ARGUMENT", (await Err("center_drawing_views", new() { ["model"] = "plate_ann.drw", ["offset"] = new[] { 5.0 } })).GetProperty("code").GetString());

        var pdf = await Ok("export_drawing", new() { ["model"] = "plate_ann.drw", ["path"] = "out/plate_ann" });
        Assert.Equal("PDF", pdf.GetProperty("format").GetString());
        Assert.Equal("out/plate_ann.pdf", pdf.GetProperty("path").GetString());
        Assert.Equal("FILE_EXISTS", (await Err("export_drawing", new() { ["model"] = "plate_ann.drw", ["path"] = "out/plate_ann.pdf" })).GetProperty("code").GetString());
        var dxf = await Ok("export_drawing", new() { ["model"] = "plate_ann.drw", ["format"] = "dxf" });
        Assert.Equal("plate_ann.dxf", dxf.GetProperty("path").GetString());
        Assert.Equal("INVALID_ARGUMENT", (await Err("export_drawing", new() { ["model"] = "plate_ann.drw", ["format"] = "dwg" })).GetProperty("code").GetString());
        Assert.Equal("INVALID_ARGUMENT", (await Err("export_drawing", new() { ["model"] = "plate.prt" })).GetProperty("code").GetString());
    }

    [Fact]
    public async Task Assemble_and_check_interference()
    {
        var asm = await Ok("new_assembly_from_template", new() { ["name"] = "station" });
        Assert.Equal("station.asm", asm.GetProperty("model").GetProperty("file_name").GetString());
        Assert.Equal("assembly", asm.GetProperty("model").GetProperty("type").GetString());

        var def = new[] { new Dictionary<string, object?> { ["type"] = "default" } };
        var a = await Ok("assemble_component", new() { ["component"] = "plate.prt", ["constraints"] = def });
        Assert.True(a.GetProperty("fully_constrained").GetBoolean());
        var b = await Ok("assemble_component", new() { ["component"] = "parts/pin.prt", ["constraints"] = def });
        Assert.NotEqual(a.GetProperty("component_id").GetInt32(), b.GetProperty("component_id").GetInt32());
        var aligned = await Ok("assemble_component", new()
        {
            ["component"] = "plate.prt",
            ["constraints"] = new[]
            {
                new Dictionary<string, object?> { ["type"] = "align", ["assembly_ref"] = "datum:ASM_RIGHT", ["component_ref"] = "datum:RIGHT" },
                new Dictionary<string, object?> { ["type"] = "align_offset", ["assembly_ref"] = $"comp:{a.GetProperty("component_id").GetInt32()}/datum:TOP", ["component_ref"] = "datum:TOP", ["offset"] = 8.0 },
            },
        });
        Assert.False(aligned.GetProperty("fully_constrained").GetBoolean());

        var hits = await Ok("interference_check");
        Assert.True(hits.GetProperty("interferes").GetBoolean());
        Assert.Single(hits.GetProperty("pairs").EnumerateArray());

        Assert.Equal("INVALID_ARGUMENT", (await Err("assemble_component", new() { ["component"] = "plate.prt", ["constraints"] = new[] { new Dictionary<string, object?> { ["type"] = "glue" } } })).GetProperty("code").GetString());
        Assert.Equal("MODEL_NOT_FOUND", (await Err("assemble_component", new() { ["component"] = "nothing.prt", ["constraints"] = def })).GetProperty("code").GetString());
        Assert.Equal("INVALID_ARGUMENT", (await Err("assemble_component", new() { ["component"] = "../outside.prt", ["constraints"] = def })).GetProperty("code").GetString());

        await Ok("open_model", new() { ["path"] = "plate.prt" });
        Assert.Equal("INVALID_ARGUMENT", (await Err("interference_check")).GetProperty("code").GetString());
        Assert.Equal("INVALID_ARGUMENT", (await Err("assemble_component", new() { ["component"] = "plate.prt", ["constraints"] = def })).GetProperty("code").GetString());
    }

    [Fact]
    public async Task Run_mapkey_only_from_the_work_folder_file()
    {
        var r = await Ok("run_mapkey", new() { ["name"] = "mcp_regen" });
        Assert.Equal("Regenerate the active model", r.GetProperty("label").GetString());
        var e = await Err("run_mapkey", new() { ["name"] = "~ Command `ProCmdModelErase` ;" });
        Assert.Equal("INVALID_ARGUMENT", e.GetProperty("code").GetString());
        Assert.Contains("mcp_regen", e.GetProperty("hint").GetString());
    }

    [Fact]
    public async Task Generic_api_layer()
    {
        var d = await Ok("vbapi_describe", new() { ["type"] = "Model" });
        Assert.Equal("IpfcModel", d.GetProperty("type").GetString());
        Assert.Contains(d.GetProperty("members").EnumerateArray(), m => m.GetProperty("access").GetString() == "blocked");
        Assert.NotEmpty((await Ok("vbapi_describe", new() { ["search"] = "Sheet" })).GetProperty("matches").EnumerateArray());
        Assert.Equal("INVALID_ARGUMENT", (await Err("vbapi_describe", new() { ["type"] = "Nope" })).GetProperty("code").GetString());
        Assert.Equal("x.prt", (await Ok("vbapi_get", new() { ["model"] = "x.prt", ["path"] = "model.FileName" })).GetProperty("value").GetString());
        Assert.Equal("NOT_ALLOWED", (await Err("vbapi_get", new() { ["path"] = "model.Save()" })).GetProperty("code").GetString());
        Assert.Equal("NOT_ALLOWED", (await Err("vbapi_call", new() { ["path"] = "model.Save()" })).GetProperty("code").GetString());
        Assert.Equal("INVALID_ARGUMENT", (await Err("vbapi_get", new() { ["path"] = "window.Model" })).GetProperty("code").GetString());
    }
}
