using System.Diagnostics;
using System.Text;
using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace CreoMcp.Tests;

/// <summary>Runs the real host over stdio with the fake backend (no Creo needed).</summary>
public sealed class StdioTests : IDisposable
{
    private readonly string _work = Path.Combine(Path.GetTempPath(), "creomcp-stdio-" + Guid.NewGuid().ToString("N"));
    private readonly string _logs;

    public StdioTests() => _logs = Path.Combine(_work, "_logs");

    public void Dispose()
    {
        try { Directory.Delete(_work, recursive: true); } catch (IOException) { }
    }

    private async Task<McpClient> StartAsync()
    {
        var transport = new StdioClientTransport(new StdioClientTransportOptions
        {
            Name = "creo-mcp",
            // The SDK runs the command through cmd.exe /c on Windows, which breaks on a command path with spaces
            // (for example a repository folder with a space in its name). Arguments are quoted, so pass the dll as one.
            Command = "dotnet",
            Arguments = [Path.ChangeExtension(HostLocator.HostExe(), ".dll"), "--backend=fake", $"--workdir={_work}", $"--logdir={_logs}"],
        });
        return await McpClient.CreateAsync(transport);
    }

    [Fact]
    public async Task Lists_session_tools_with_descriptions()
    {
        await using var client = await StartAsync();
        var tools = await client.ListToolsAsync();
        var status = Assert.Single(tools, t => t.Name == "creo_status");
        Assert.Contains("work_folder", status.Description);
        Assert.Contains(tools, t => t.Name == "creo_reconnect");
    }

    [Fact]
    public async Task Creo_status_returns_ok_envelope()
    {
        await using var client = await StartAsync();
        var result = await client.CallToolAsync("creo_status", new Dictionary<string, object?>());
        Assert.NotEqual(true, result.IsError);
        var body = JsonDocument.Parse(Assert.IsType<TextContentBlock>(result.Content[0]).Text).RootElement;
        Assert.True(body.GetProperty("ok").GetBoolean());
        Assert.True(body.GetProperty("result").GetProperty("connected").GetBoolean());
        Assert.Equal("fake", body.GetProperty("result").GetProperty("backend").GetString());
    }

    [Fact]
    public async Task User_profile_reaches_the_ai()
    {
        var file = Path.Combine(_work, "user-profile.md");
        await using (var client = await StartAsync())
        {
            // The first start writes the empty file: nothing to pass on yet.
            Assert.True(File.Exists(file));
            Assert.DoesNotContain("User profile (", client.ServerInstructions);
            Assert.Single((await client.CallToolAsync("creo_status", new Dictionary<string, object?>())).Content);

            var added = await client.CallToolAsync("add_user_preference", new Dictionary<string, object?> { ["preference"] = "Show holes with their hole note", ["section"] = "Drawings" });
            Assert.NotEqual(true, added.IsError);
            Assert.Contains("- Show holes with their hole note", File.ReadAllText(file));
            // At once, and also what the user types into the file.
            File.AppendAllText(file, "- Typed by hand\r\n");
            var status = await client.CallToolAsync("creo_status", new Dictionary<string, object?>());
            Assert.Equal(2, status.Content.Count);
            var text = Assert.IsType<TextContentBlock>(status.Content[1]).Text;
            Assert.Contains("Show holes with their hole note", text);
            Assert.Contains("Typed by hand", text);
        }

        await using (var client = await StartAsync())
        {
            Assert.Contains("Show holes with their hole note", client.ServerInstructions);
            Assert.NotEqual(true, (await client.CallToolAsync("remove_user_preference", new Dictionary<string, object?> { ["preference"] = "hole note" })).IsError);
            Assert.Equal(true, (await client.CallToolAsync("remove_user_preference", new Dictionary<string, object?> { ["preference"] = "hole note" })).IsError);
            var profile = Assert.IsType<TextContentBlock>((await client.CallToolAsync("get_user_profile", new Dictionary<string, object?>())).Content[0]).Text;
            Assert.DoesNotContain("hole note", profile);
            Assert.Contains("Typed by hand", profile);
        }
    }

    /// <summary>Stdout belongs to MCP: every line the host writes there must be a JSON-RPC message.</summary>
    [Fact]
    public async Task Stdout_contains_only_json_rpc()
    {
        var psi = new ProcessStartInfo(HostLocator.HostExe())
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            StandardOutputEncoding = Encoding.UTF8,
        };
        foreach (var a in new[] { "--backend=fake", $"--workdir={_work}", $"--logdir={_logs}" }) psi.ArgumentList.Add(a);

        using var p = Process.Start(psi)!;
        var stderr = p.StandardError.ReadToEndAsync();
        await p.StandardInput.WriteLineAsync("""{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"test","version":"1"}}}""");
        await p.StandardInput.WriteLineAsync("""{"jsonrpc":"2.0","method":"notifications/initialized"}""");
        await p.StandardInput.WriteLineAsync("""{"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"name":"creo_status","arguments":{}}}""");
        await p.StandardInput.FlushAsync();

        var lines = new List<string>();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        while (lines.Count < 2)
        {
            var line = await p.StandardOutput.ReadLineAsync(cts.Token);
            if (line is null) break;
            lines.Add(line);
        }
        p.StandardInput.Close();
        if (!p.WaitForExit(10_000)) p.Kill();

        Assert.Equal(2, lines.Count);
        foreach (var line in lines)
        {
            using var doc = JsonDocument.Parse(line);
            Assert.Equal("2.0", doc.RootElement.GetProperty("jsonrpc").GetString());
        }
        Assert.Contains("starting", await stderr); // logs went to stderr, not stdout
    }
}
