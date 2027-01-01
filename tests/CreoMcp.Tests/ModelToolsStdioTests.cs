using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace CreoMcp.Tests;

/// <summary>Model tools over stdio with the fake backend: schemas, envelopes and argument checks.</summary>
public sealed class ModelToolsStdioTests : IAsyncLifetime
{
    private readonly string _work = Path.Combine(Path.GetTempPath(), "creomcp-models-" + Guid.NewGuid().ToString("N"));
    private McpClient _client = null!;

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(Path.Combine(_work, "parts"));
        File.WriteAllText(Path.Combine(_work, "piston.prt.2"), "");
        File.WriteAllText(Path.Combine(_work, "parts", "bolt.prt"), "");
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
    public async Task Tool_inputs_use_snake_case_names()
    {
        var tools = await _client.ListToolsAsync();
        var close = tools.Single(t => t.Name == "close_model");
        var props = close.JsonSchema.GetProperty("properties");
        Assert.True(props.TryGetProperty("name", out _));
        Assert.True(props.TryGetProperty("discard_changes", out _));
        var required = close.JsonSchema.GetProperty("required").EnumerateArray().Select(e => e.GetString()).ToList();
        Assert.Equal(["name"], required);

        foreach (var name in new[] { "open_model", "activate_model", "list_open_models", "new_part_from_template" })
        {
            Assert.Contains(tools, t => t.Name == name);
        }
    }

    [Fact]
    public async Task Open_list_activate_close()
    {
        var (ok, open) = await Call("open_model", new() { ["path"] = "piston.prt" });
        Assert.True(ok, open.ToString());
        Assert.Equal("piston.prt", open.GetProperty("result").GetProperty("model").GetProperty("file_name").GetString());
        Assert.True(open.GetProperty("result").GetProperty("model").GetProperty("active").GetBoolean());
        Assert.Equal("part", open.GetProperty("result").GetProperty("model").GetProperty("type").GetString());

        (ok, _) = await Call("open_model", new() { ["path"] = "parts/bolt.prt" });
        Assert.True(ok);

        var (_, list) = await Call("list_open_models");
        Assert.Equal(2, list.GetProperty("result").GetProperty("models").GetArrayLength());
        Assert.Equal("bolt.prt", list.GetProperty("result").GetProperty("active_model").GetString());

        (ok, var act) = await Call("activate_model", new() { ["name"] = "piston" });
        Assert.True(ok, act.ToString());

        (ok, var closed) = await Call("close_model", new() { ["name"] = "piston.prt" });
        Assert.True(ok, closed.ToString());
        Assert.False(closed.GetProperty("result").GetProperty("discarded_changes").GetBoolean());
    }

    [Theory]
    [InlineData("../outside.prt", "INVALID_ARGUMENT")]
    [InlineData("missing.prt", "MODEL_NOT_FOUND")]
    [InlineData("notes.txt", "INVALID_ARGUMENT")]
    public async Task Open_model_errors(string path, string code)
    {
        var (ok, body) = await Call("open_model", new() { ["path"] = path });
        Assert.False(ok);
        Assert.Equal(code, body.GetProperty("error").GetProperty("code").GetString());
        Assert.True(body.GetProperty("error").TryGetProperty("hint", out _));
    }

    [Fact]
    public async Task New_part_then_close_needs_discard()
    {
        var (ok, created) = await Call("new_part_from_template", new() { ["name"] = "plate_01" });
        Assert.True(ok, created.ToString());

        var (dup, dupBody) = await Call("new_part_from_template", new() { ["name"] = "plate_01.prt" });
        Assert.False(dup);
        Assert.Equal("FILE_EXISTS", dupBody.GetProperty("error").GetProperty("code").GetString());

        var (refused, _) = await Call("close_model", new() { ["name"] = "plate_01.prt" });
        Assert.False(refused);

        (ok, var closed) = await Call("close_model", new() { ["name"] = "plate_01.prt", ["discard_changes"] = true });
        Assert.True(ok, closed.ToString());
        Assert.True(closed.GetProperty("result").GetProperty("discarded_changes").GetBoolean());
    }

    [Fact]
    public async Task New_part_rejects_bad_name()
    {
        var (ok, body) = await Call("new_part_from_template", new() { ["name"] = "my part" });
        Assert.False(ok);
        Assert.Equal("INVALID_ARGUMENT", body.GetProperty("error").GetProperty("code").GetString());
    }
}
