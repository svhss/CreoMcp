using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace CreoMcp.Tests;

/// <summary>regenerate, export_step and export_image over stdio with the fake backend.</summary>
public sealed class OutputToolsStdioTests : IAsyncLifetime
{
    private readonly string _work = Path.Combine(Path.GetTempPath(), "creomcp-output-" + Guid.NewGuid().ToString("N"));
    private McpClient _client = null!;

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(_work);
        File.WriteAllText(Path.Combine(_work, "plate.prt"), "");
        File.WriteAllText(Path.Combine(_work, "broken.prt"), "");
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

    private async Task<(CallToolResult Raw, JsonElement Body)> Call(string tool, Dictionary<string, object?>? args = null)
    {
        var r = await _client.CallToolAsync(tool, args ?? []);
        var body = JsonDocument.Parse(Assert.IsType<TextContentBlock>(r.Content[0]).Text).RootElement.Clone();
        Assert.Equal(!body.GetProperty("ok").GetBoolean(), r.IsError == true);
        return (r, body);
    }

    private static string Code(JsonElement body) => body.GetProperty("error").GetProperty("code").GetString()!;

    [Fact]
    public async Task Schemas()
    {
        var tools = (await _client.ListToolsAsync()).ToDictionary(t => t.Name);
        string[] Props(string n) => tools[n].JsonSchema.GetProperty("properties").EnumerateObject().Select(p => p.Name).Order().ToArray();
        Assert.Equal(["model"], Props("regenerate"));
        Assert.Equal(["model", "overwrite", "path"], Props("export_step"));
        Assert.Equal(["height", "model", "overwrite", "path", "view", "width"], Props("export_image"));
        Assert.False(tools["export_step"].ProtocolTool.Annotations?.ReadOnlyHint ?? true);
    }

    [Fact]
    public async Task Regenerate_ok_and_failure()
    {
        Assert.Equal("NO_ACTIVE_MODEL", Code((await Call("regenerate")).Body));
        await Call("open_model", new() { ["path"] = "plate.prt" });
        var (_, ok) = await Call("regenerate");
        Assert.True(ok.GetProperty("result").GetProperty("regenerated").GetBoolean());

        await Call("open_model", new() { ["path"] = "broken.prt" });
        var (_, failed) = await Call("regenerate");
        Assert.Equal("REGEN_FAILED", Code(failed));
        Assert.Equal(40, failed.GetProperty("error").GetProperty("feature_id").GetInt32());
        Assert.Contains("EXTRUDE_1", failed.GetProperty("error").GetProperty("message").GetString());
    }

    [Fact]
    public async Task Export_step_writes_in_the_work_folder_and_refuses_overwrite()
    {
        await Call("open_model", new() { ["path"] = "plate.prt" });
        var (_, first) = await Call("export_step", new() { ["path"] = "out/plate" });
        var result = first.GetProperty("result");
        Assert.Equal("out/plate.stp", result.GetProperty("path").GetString());
        Assert.False(result.GetProperty("overwritten").GetBoolean());
        Assert.True(File.Exists(Path.Combine(_work, "out", "plate.stp")));

        Assert.Equal("FILE_EXISTS", Code((await Call("export_step", new() { ["path"] = "out/plate.stp" })).Body));
        var (_, again) = await Call("export_step", new() { ["path"] = "out/plate.stp", ["overwrite"] = true });
        Assert.True(again.GetProperty("result").GetProperty("overwritten").GetBoolean());

        Assert.Equal("INVALID_ARGUMENT", Code((await Call("export_step", new() { ["path"] = "../plate.stp" })).Body));
        Assert.Equal("INVALID_ARGUMENT", Code((await Call("export_step", new() { ["path"] = "plate.prt", ["overwrite"] = true })).Body));

        var (_, dflt) = await Call("export_step");
        Assert.Equal("plate.stp", dflt.GetProperty("result").GetProperty("path").GetString());

        await Call("open_model", new() { ["path"] = "plate.drw" });
        Assert.Equal("INVALID_ARGUMENT", Code((await Call("export_step")).Body));
    }

    [Fact]
    public async Task Export_image_returns_a_png_block()
    {
        await Call("open_model", new() { ["path"] = "plate.prt" });
        var (raw, body) = await Call("export_image", new() { ["view"] = "front", ["path"] = "out/plate.png" });
        Assert.Equal("FRONT", body.GetProperty("result").GetProperty("view").GetString());
        var image = Assert.IsType<ImageContentBlock>(raw.Content[1]);
        Assert.Equal("image/png", image.MimeType);
        Assert.True(File.Exists(Path.Combine(_work, "out", "plate.png")));

        Assert.Equal("INVALID_ARGUMENT", Code((await Call("export_image", new() { ["width"] = 50 })).Body));
        var (badRaw, bad) = await Call("export_image", new() { ["view"] = "ISO_99" });
        Assert.Equal("INVALID_ARGUMENT", Code(bad));
        Assert.Single(badRaw.Content);
        Assert.Equal("FILE_EXISTS", Code((await Call("export_image", new() { ["path"] = "out/plate.png" })).Body));
    }
}
