namespace CreoMcp.Tests.Integration;

[Collection("Creo")]
[Trait("Category", "Creo")]
public sealed class SessionToolsIT
{
    [CreoFact]
    public async Task Creo_status_connects_to_running_session()
    {
        await using var client = await CreoHost.StartAsync();
        var status = await client.CallOkAsync("creo_status");

        Assert.True(status.GetProperty("connected").GetBoolean(), status.ToString());
        Assert.Equal("vbapi", status.GetProperty("backend").GetString());
        Assert.StartsWith("12.", status.GetProperty("creo_version").GetString());
        Assert.Equal(
            Path.TrimEndingDirectorySeparator(CreoHost.WorkDir),
            Path.TrimEndingDirectorySeparator(status.GetProperty("creo_working_directory").GetString()!),
            ignoreCase: true);
    }

    [CreoFact]
    public async Task Creo_reconnect_returns_connected_status()
    {
        await using var client = await CreoHost.StartAsync();
        await client.CallOkAsync("creo_status");
        var status = await client.CallOkAsync("creo_reconnect");
        Assert.True(status.GetProperty("connected").GetBoolean(), status.ToString());
    }
}
