using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace CreoMcp.Tests;

/// <summary>Structure tools over stdio with the fake backend: schemas, model resolution and argument checks.</summary>
public sealed class StructureToolsStdioTests : IAsyncLifetime
{
    private readonly string _work = Path.Combine(Path.GetTempPath(), "creomcp-structure-" + Guid.NewGuid().ToString("N"));
    private McpClient _client = null!;

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(_work);
        File.WriteAllText(Path.Combine(_work, "plate.prt"), "");
        File.WriteAllText(Path.Combine(_work, "plate.drw"), "");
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

    private async Task<(bool Ok, JsonElement Body)> Call(string tool, Dictionary<string, object?>? args = null)
    {
        var r = await _client.CallToolAsync(tool, args ?? []);
        var body = JsonDocument.Parse(Assert.IsType<TextContentBlock>(r.Content[0]).Text).RootElement.Clone();
        var ok = body.GetProperty("ok").GetBoolean();
        Assert.Equal(!ok, r.IsError == true);
        return (ok, body);
    }

    [Fact]
    public async Task Tools_are_read_only_with_optional_snake_case_inputs()
    {
        var tools = (await _client.ListToolsAsync()).ToDictionary(t => t.Name);
        var expected = new Dictionary<string, string[]>
        {
            ["list_features"] = ["model", "include_hidden"],
            ["list_references"] = ["model", "max_surfaces"],
            ["get_parameters"] = ["model", "feature_id"],
            ["list_dimensions"] = ["model", "feature_id"],
            ["model_info"] = ["model"],
        };
        foreach (var (name, inputs) in expected)
        {
            var tool = tools[name];
            Assert.True(tool.ProtocolTool.Annotations?.ReadOnlyHint, name);
            var props = tool.JsonSchema.GetProperty("properties").EnumerateObject().Select(p => p.Name).ToList();
            Assert.Equal(inputs.OrderBy(x => x), props.OrderBy(x => x));
            Assert.False(tool.JsonSchema.TryGetProperty("required", out var req) && req.GetArrayLength() > 0, name);
        }
    }

    [Fact]
    public async Task No_active_model_is_reported()
    {
        var (ok, body) = await Call("list_features");
        Assert.False(ok);
        Assert.Equal("NO_ACTIVE_MODEL", body.GetProperty("error").GetProperty("code").GetString());
        Assert.False(string.IsNullOrEmpty(body.GetProperty("error").GetProperty("hint").GetString()));
    }

    [Fact]
    public async Task Structure_of_the_active_model()
    {
        Assert.True((await Call("open_model", new() { ["path"] = "plate.prt" })).Ok);

        var (ok, feats) = await Call("list_features");
        Assert.True(ok, feats.ToString());
        Assert.Contains(feats.GetProperty("result").GetProperty("features").EnumerateArray(), f => f.GetProperty("name").GetString() == "EXTRUDE_1");
        // Children come from the parents: the default CSYS (7) and EXTRUDE_1 (40) both depend on feature 5.
        var five = feats.GetProperty("result").GetProperty("features").EnumerateArray().First(f => f.GetProperty("id").GetInt32() == 5);
        Assert.Equal([7, 40], five.GetProperty("children").EnumerateArray().Select(c => c.GetInt32()).ToArray());

        (ok, var refs) = await Call("list_references", new() { ["max_surfaces"] = 2 });
        Assert.True(ok);
        Assert.Equal(2, refs.GetProperty("result").GetProperty("surfaces").GetArrayLength());
        Assert.Equal(6, refs.GetProperty("result").GetProperty("surface_count").GetInt32());

        (ok, var dims) = await Call("list_dimensions", new() { ["feature_id"] = 40 });
        Assert.True(ok);
        Assert.Equal(3, dims.GetProperty("result").GetProperty("dimensions").GetArrayLength());

        (ok, var info) = await Call("model_info", new() { ["model"] = "plate.prt" });
        Assert.True(ok);
        Assert.False(info.GetProperty("result").GetProperty("mass_properties").GetProperty("mass_is_real").GetBoolean());
    }

    [Fact]
    public async Task Argument_errors()
    {
        Assert.True((await Call("open_model", new() { ["path"] = "plate.prt" })).Ok);
        var (_, missing) = await Call("list_dimensions", new() { ["feature_id"] = 12345 });
        Assert.Equal("REFERENCE_NOT_FOUND", missing.GetProperty("error").GetProperty("code").GetString());

        var (_, notOpen) = await Call("get_parameters", new() { ["model"] = "other.prt" });
        Assert.Equal("MODEL_NOT_FOUND", notOpen.GetProperty("error").GetProperty("code").GetString());

        Assert.True((await Call("open_model", new() { ["path"] = "plate.drw" })).Ok);
        var (_, drawing) = await Call("list_features");
        Assert.Equal("INVALID_ARGUMENT", drawing.GetProperty("error").GetProperty("code").GetString());
        var (ok, drwInfo) = await Call("model_info");
        Assert.True(ok);
        Assert.Equal("drawing", drwInfo.GetProperty("result").GetProperty("model").GetProperty("type").GetString());
    }
}
