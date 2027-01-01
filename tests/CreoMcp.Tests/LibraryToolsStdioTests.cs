using System.Text.Json;
using CreoMcp.Library;
using CreoMcp.Tests.DrawingLibrary;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace CreoMcp.Tests;

/// <summary>find_similar_drawings and get_drawing_example over stdio with the fake backend (its part is a plate of 100 x 50 x 10).</summary>
public sealed class LibraryToolsStdioTests : IAsyncLifetime
{
    private readonly string _work = Path.Combine(Path.GetTempPath(), "creomcp-library-" + Guid.NewGuid().ToString("N"));
    private McpClient _client = null!;

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(_work);
        foreach (var f in new[] { "plate.prt", "plate.drw", "box.asm" }) File.WriteAllText(Path.Combine(_work, f), "");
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
        return JsonDocument.Parse(Assert.IsType<TextContentBlock>(r.Content[0]).Text).RootElement.Clone();
    }

    private static string Code(JsonElement body) => body.GetProperty("error").GetProperty("code").GetString()!;

    [Fact]
    public async Task Tools_are_read_only_and_the_drawing_tool_names_them()
    {
        var tools = (await _client.ListToolsAsync()).ToDictionary(t => t.Name);
        Assert.True(tools["find_similar_drawings"].ProtocolTool.Annotations?.ReadOnlyHint);
        Assert.True(tools["get_drawing_example"].ProtocolTool.Annotations?.ReadOnlyHint);
        Assert.Contains("find_similar_drawings", tools["new_drawing_from_template"].Description);
    }

    [Fact]
    public async Task Without_a_library_only_these_tools_fail()
    {
        await Call("open_model", new() { ["path"] = "plate.prt" });
        Assert.Equal("LIBRARY_NOT_AVAILABLE", Code(await Call("find_similar_drawings")));
        Assert.Equal("LIBRARY_NOT_AVAILABLE", Code(await Call("get_drawing_example", new() { ["id"] = 1 })));
        Assert.True((await Call("model_info")).GetProperty("ok").GetBoolean());
        // The server only reads: it must not make an empty library.
        Assert.False(Directory.Exists(Path.Combine(_work, "library")));
    }

    [Fact]
    public async Task Finds_a_drawing_and_returns_it()
    {
        // Made while the server runs: no restart needed.
        using (var s = LibraryStore.OpenForWriting(Path.Combine(_work, "library", "drawings.db")))
            s.SaveDone(Samples.Source(), Samples.PlateDrawing("cover", Samples.Plate(110, 50, 10, "cover.prt") with { Holes = [] }));

        Assert.Equal("NO_ACTIVE_MODEL", Code(await Call("find_similar_drawings")));
        await Call("open_model", new() { ["path"] = "plate.prt" });
        var found = (await Call("find_similar_drawings")).GetProperty("result");
        var match = Assert.Single(found.GetProperty("matches").EnumerateArray());
        Assert.Equal("cover.drw", match.GetProperty("drawing").GetString());
        Assert.Equal("projected_below", match.GetProperty("views")[1].GetProperty("role").GetString());

        // Also from the drawing of the part.
        await Call("open_model", new() { ["path"] = "plate.drw" });
        Assert.Equal("plate.prt", (await Call("find_similar_drawings", new() { ["limit"] = 1 })).GetProperty("result").GetProperty("model").GetString());

        var example = (await Call("get_drawing_example", new() { ["id"] = match.GetProperty("id").GetInt64() })).GetProperty("result");
        Assert.Equal(3, example.GetProperty("dimensions").GetArrayLength());
        Assert.Equal(("60", "top"), (example.GetProperty("dimensions")[0].GetProperty("text").GetString(), example.GetProperty("dimensions")[0].GetProperty("view").GetString()));

        Assert.Equal("INVALID_ARGUMENT", Code(await Call("get_drawing_example", new() { ["id"] = 999 })));
        Assert.Equal("INVALID_ARGUMENT", Code(await Call("find_similar_drawings", new() { ["limit"] = 0 })));
        await Call("open_model", new() { ["path"] = "box.asm" });
        Assert.Equal("NOT_SUPPORTED_BY_BACKEND", Code(await Call("find_similar_drawings")));
    }
}
