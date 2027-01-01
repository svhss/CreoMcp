using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace CreoMcp.Tests.Integration;

/// <summary>All live Creo tests share one collection so they never drive the Creo session in parallel.</summary>
[CollectionDefinition("Creo", DisableParallelization = true)]
public sealed class CreoCollection;

/// <summary>Starts the real host with the VB API backend. Work folder: CREOMCP_IT_WORKDIR or C:\CreoMcpWork\_it.</summary>
public static class CreoHost
{
    public const string SampleModels = @"C:\Program Files\PTC\Creo 12.4.0.0\Common Files\vbapi\vbapi_examples\models";

    public static string WorkDir =>
        Environment.GetEnvironmentVariable("CREOMCP_IT_WORKDIR") ?? @"C:\CreoMcpWork\_it";

    /// <summary>Copies the PTC sample parts (piston.prt, base.prt, sub/bolt.prt), the UDFs and mapkeys.pro into the work folder.</summary>
    public static void PrepareSamples()
    {
        Directory.CreateDirectory(Path.Combine(WorkDir, "sub"));
        File.Copy(Path.Combine(SampleModels, "PISTON.prt"), Path.Combine(WorkDir, "piston.prt"), overwrite: true);
        File.Copy(Path.Combine(SampleModels, "base.prt"), Path.Combine(WorkDir, "base.prt"), overwrite: true);
        File.Copy(Path.Combine(SampleModels, "bolt.prt"), Path.Combine(WorkDir, "sub", "bolt.prt"), overwrite: true);
        Directory.CreateDirectory(Path.Combine(WorkDir, "udf"));
        foreach (var f in Directory.EnumerateFiles(Path.Combine(RepoRoot, "creo", "udf")))
        {
            File.Copy(f, Path.Combine(WorkDir, "udf", Path.GetFileName(f)), overwrite: true);
        }
        File.Copy(Path.Combine(SampleModels, "hole_quadrant.gph"), Path.Combine(WorkDir, "udf", "hole_quadrant.gph"), overwrite: true);
        File.Copy(Path.Combine(RepoRoot, "creo", "mapkeys.pro"), Path.Combine(WorkDir, "mapkeys.pro"), overwrite: true);
    }

    /// <summary>The repository root (the folder with CreoMcp.slnx), found upwards from the test binaries.</summary>
    public static string RepoRoot
    {
        get
        {
            for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
            {
                if (File.Exists(Path.Combine(d.FullName, "CreoMcp.slnx"))) return d.FullName;
            }
            throw new DirectoryNotFoundException("Repository root (CreoMcp.slnx) not found above " + AppContext.BaseDirectory);
        }
    }

    public static async Task<McpClient> StartAsync(params string[] extraArguments)
    {
        Directory.CreateDirectory(WorkDir);
        var transport = new StdioClientTransport(new StdioClientTransportOptions
        {
            Name = "creo-mcp-it",
            Command = "dotnet",
            Arguments = [Path.ChangeExtension(HostLocator.HostExe(), ".dll"), "--backend=vbapi", $"--workdir={WorkDir}", .. extraArguments],
            ShutdownTimeout = TimeSpan.FromSeconds(15),
        });
        return await McpClient.CreateAsync(transport);
    }

    public static async Task<(bool Ok, JsonElement Body)> CallAsync(this McpClient client, string tool, Dictionary<string, object?>? args = null)
    {
        var result = await client.CallToolAsync(tool, args ?? []);
        var text = Assert.IsType<TextContentBlock>(result.Content[0]).Text;
        var body = JsonDocument.Parse(text).RootElement.Clone();
        return (body.GetProperty("ok").GetBoolean(), body);
    }

    public static async Task<JsonElement> CallOkAsync(this McpClient client, string tool, Dictionary<string, object?>? args = null)
    {
        var (ok, body) = await client.CallAsync(tool, args);
        Assert.True(ok, $"{tool} failed: {body}");
        return body.GetProperty("result").Clone();
    }

    public static async Task<string> CallErrorAsync(this McpClient client, string tool, Dictionary<string, object?>? args = null)
    {
        var (ok, body) = await client.CallAsync(tool, args);
        Assert.False(ok, $"{tool} should fail: {body}");
        return body.GetProperty("error").GetProperty("code").GetString()!;
    }

    /// <summary>Closes the given models if open, discarding changes. For test cleanup.</summary>
    public static async Task CloseQuietlyAsync(this McpClient client, params string[] fileNames)
    {
        foreach (var f in fileNames)
        {
            try { await client.CallAsync("close_model", new() { ["name"] = f, ["discard_changes"] = true }); }
            catch (Exception) { /* cleanup only */ }
        }
    }
}
