using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace CreoMcp.Tests;

/// <summary>Change tools and save_model over stdio with the fake backend.</summary>
public sealed class ChangeToolsStdioTests : IAsyncLifetime
{
    private readonly string _work = Path.Combine(Path.GetTempPath(), "creomcp-change-" + Guid.NewGuid().ToString("N"));
    private McpClient _client = null!;

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(_work);
        File.WriteAllText(Path.Combine(_work, "plate.prt"), "");
        Directory.CreateDirectory(Path.Combine(_work, "templates"));
        File.WriteAllText(Path.Combine(_work, "templates", "start.prt"), "");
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

    private async Task<string> Err(string tool, Dictionary<string, object?>? args = null) =>
        (await Call(tool, args)).GetProperty("error").GetProperty("code").GetString()!;

    [Fact]
    public async Task Schemas_and_annotations()
    {
        var tools = (await _client.ListToolsAsync()).ToDictionary(t => t.Name);
        string[] Required(string n) => tools[n].JsonSchema.TryGetProperty("required", out var r) ? r.EnumerateArray().Select(x => x.GetString()!).Order().ToArray() : [];
        Assert.Equal(["dimension", "value"], Required("set_dimension"));
        Assert.Equal(["name", "value"], Required("set_parameter"));
        Assert.Equal(["feature_id"], Required("suppress_feature"));
        Assert.Equal([], Required("save_model"));
        Assert.True(tools["delete_feature"].ProtocolTool.Annotations?.DestructiveHint);
        Assert.False(tools["set_dimension"].ProtocolTool.Annotations?.DestructiveHint);
    }

    [Fact]
    public async Task Set_dimension_changes_and_reports_undo()
    {
        await Ok("open_model", new() { ["path"] = "plate.prt" });
        var r = await Ok("set_dimension", new() { ["dimension"] = "D2", ["value"] = 12.5, ["feature_id"] = 40 });
        Assert.Equal(10, r.GetProperty("old_value").GetDouble());
        Assert.Equal(12.5, r.GetProperty("new_value").GetDouble());
        Assert.True(r.GetProperty("regen").GetProperty("regenerated").GetBoolean());
        Assert.Equal("set_dimension", r.GetProperty("undo").GetProperty("tool").GetString());
        Assert.Equal(10, r.GetProperty("undo").GetProperty("arguments").GetProperty("value").GetDouble());

        var dims = await Ok("list_dimensions", new() { ["feature_id"] = 40 });
        Assert.Contains(dims.GetProperty("dimensions").EnumerateArray(), d => d.GetProperty("symbol").GetString() == "d2" && d.GetProperty("value").GetDouble() == 12.5);

        Assert.Equal("REGEN_FAILED", await Err("set_dimension", new() { ["dimension"] = "d2", ["value"] = 0 }));
        Assert.Equal("REFERENCE_NOT_FOUND", await Err("set_dimension", new() { ["dimension"] = "d99", ["value"] = 1 }));
        Assert.Equal("REFERENCE_NOT_FOUND", await Err("set_dimension", new() { ["dimension"] = "d2", ["value"] = 1, ["feature_id"] = 1 }));
    }

    [Fact]
    public async Task Set_parameter_keeps_type_and_creates_only_on_request()
    {
        await Ok("open_model", new() { ["path"] = "plate.prt" });
        var r = await Ok("set_parameter", new() { ["name"] = "description", ["value"] = "Base plate" });
        Assert.Equal("Fake plate", r.GetProperty("old_value").GetString());
        Assert.Equal("Base plate", r.GetProperty("new_value").GetString());

        Assert.Equal("REFERENCE_NOT_FOUND", await Err("set_parameter", new() { ["name"] = "PART_NUMBER", ["value"] = "A-1" }));
        var created = await Ok("set_parameter", new() { ["name"] = "LENGTH", ["value"] = 120, ["create"] = true });
        Assert.False(created.TryGetProperty("undo", out _));
        Assert.Equal("INVALID_ARGUMENT", await Err("set_parameter", new() { ["name"] = "LENGTH", ["value"] = "long" }));
        Assert.Equal("INVALID_ARGUMENT", await Err("set_parameter", new() { ["name"] = "LENGTH", ["value"] = new[] { 1, 2 } }));

        var parms = await Ok("get_parameters");
        Assert.Contains(parms.GetProperty("parameters").EnumerateArray(), p => p.GetProperty("name").GetString() == "LENGTH" && p.GetProperty("type").GetString() == "real");
    }

    [Fact]
    public async Task Feature_operations_report_not_supported()
    {
        await Ok("open_model", new() { ["path"] = "plate.prt" });
        foreach (var tool in new[] { "suppress_feature", "resume_feature", "delete_feature" })
        {
            Assert.Equal("NOT_SUPPORTED_BY_BACKEND", await Err(tool, new() { ["feature_id"] = 40 }));
        }
        Assert.Equal("REFERENCE_NOT_FOUND", await Err("suppress_feature", new() { ["feature_id"] = 999 }));
    }

    [Fact]
    public async Task Save_in_place_and_under_a_new_name()
    {
        await Ok("open_model", new() { ["path"] = "plate.prt" });
        var inPlace = await Ok("save_model");
        Assert.Equal("plate.prt.2", inPlace.GetProperty("path").GetString());
        Assert.True(File.Exists(Path.Combine(_work, "plate.prt.2")));

        var renamed = await Ok("save_model", new() { ["name"] = "plate_v2" });
        Assert.Equal("plate_v2.prt", renamed.GetProperty("model").GetString());
        Assert.Equal("plate.prt", renamed.GetProperty("renamed_from").GetString());
        Assert.Equal("plate_v2.prt.1", renamed.GetProperty("path").GetString());

        await Ok("open_model", new() { ["path"] = "plate.prt" });
        Assert.Equal("INVALID_ARGUMENT", await Err("save_model", new() { ["name"] = "plate_v2" })); // open in session
        await Ok("close_model", new() { ["name"] = "plate_v2.prt" });
        Assert.Equal("FILE_EXISTS", await Err("save_model", new() { ["name"] = "plate_v2" }));
        var again = await Ok("save_model", new() { ["name"] = "plate_v2", ["overwrite"] = true });
        Assert.Equal("plate_v2.prt.2", again.GetProperty("path").GetString());
        Assert.Equal("INVALID_ARGUMENT", await Err("save_model", new() { ["name"] = "bad name!" }));

        await Ok("open_model", new() { ["path"] = "templates/start.prt" });
        Assert.Equal("INVALID_ARGUMENT", await Err("save_model"));
    }
}
