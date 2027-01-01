namespace CreoMcp.Tests.Integration;

[Collection("Creo")]
[Trait("Category", "Creo")]
public sealed class ModelToolsIT
{
    public ModelToolsIT() => CreoHost.PrepareSamples();

    [CreoFact]
    public async Task Open_list_activate_close()
    {
        await using var client = await CreoHost.StartAsync();
        try
        {
            var piston = (await client.CallOkAsync("open_model", new() { ["path"] = "piston.prt" })).GetProperty("model");
            Assert.Equal("piston.prt", piston.GetProperty("file_name").GetString());
            Assert.Equal("part", piston.GetProperty("type").GetString());
            Assert.Equal("piston.prt", piston.GetProperty("path").GetString());
            Assert.True(piston.GetProperty("in_work_folder").GetBoolean());
            Assert.True(piston.GetProperty("active").GetBoolean());
            Assert.Contains("mmKs", piston.GetProperty("units").GetString());

            var bolt = (await client.CallOkAsync("open_model", new() { ["path"] = "sub/bolt.prt" })).GetProperty("model");
            Assert.Equal("sub/bolt.prt", bolt.GetProperty("path").GetString());

            var list = await client.CallOkAsync("list_open_models");
            Assert.Equal("bolt.prt", list.GetProperty("active_model").GetString());
            var names = list.GetProperty("models").EnumerateArray().Select(m => m.GetProperty("file_name").GetString()).ToList();
            Assert.Contains("piston.prt", names);
            Assert.Contains("bolt.prt", names);

            var act = (await client.CallOkAsync("activate_model", new() { ["name"] = "piston.prt" })).GetProperty("model");
            Assert.True(act.GetProperty("active").GetBoolean());

            var closed = await client.CallOkAsync("close_model", new() { ["name"] = "bolt.prt" });
            Assert.False(closed.GetProperty("discarded_changes").GetBoolean());
            list = await client.CallOkAsync("list_open_models");
            Assert.DoesNotContain(list.GetProperty("models").EnumerateArray(), m => m.GetProperty("file_name").GetString() == "bolt.prt");
        }
        finally
        {
            await client.CloseQuietlyAsync("piston.prt", "bolt.prt");
        }
    }

    [CreoFact]
    public async Task Open_model_errors()
    {
        await using var client = await CreoHost.StartAsync();
        Assert.Equal("MODEL_NOT_FOUND", await client.CallErrorAsync("open_model", new() { ["path"] = "missing.prt" }));
        Assert.Equal("INVALID_ARGUMENT", await client.CallErrorAsync("open_model", new() { ["path"] = @"..\outside.prt" }));
        Assert.Equal("MODEL_NOT_FOUND", await client.CallErrorAsync("activate_model", new() { ["name"] = "not_open.prt" }));
    }

    [CreoFact]
    public async Task Same_name_from_other_folder_is_refused()
    {
        File.Copy(Path.Combine(CreoHost.WorkDir, "sub", "bolt.prt"), Path.Combine(CreoHost.WorkDir, "bolt.prt"), overwrite: true);
        await using var client = await CreoHost.StartAsync();
        try
        {
            await client.CallOkAsync("open_model", new() { ["path"] = "sub/bolt.prt" });
            Assert.Equal("INVALID_ARGUMENT", await client.CallErrorAsync("open_model", new() { ["path"] = "bolt.prt" }));
        }
        finally
        {
            await client.CloseQuietlyAsync("bolt.prt");
            File.Delete(Path.Combine(CreoHost.WorkDir, "bolt.prt"));
        }
    }

    [CreoFact]
    public async Task New_part_from_default_template()
    {
        var name = "it_part_" + Guid.NewGuid().ToString("N")[..6];
        await using var client = await CreoHost.StartAsync();
        try
        {
            var created = await client.CallOkAsync("new_part_from_template", new() { ["name"] = name });
            var model = created.GetProperty("model");
            Assert.Equal(name + ".prt", model.GetProperty("file_name").GetString());
            Assert.Equal("part", model.GetProperty("type").GetString());
            Assert.True(model.GetProperty("active").GetBoolean());
            Assert.True(model.GetProperty("in_work_folder").GetBoolean());
            Assert.Contains("mmKs", model.GetProperty("units").GetString());
            Assert.NotEmpty(Directory.GetFiles(CreoHost.WorkDir, name + ".prt*"));

            // The default template is PTC's solid_part_mmks_abs.
            var feats = (await client.CallOkAsync("list_features")).GetProperty("features").EnumerateArray()
                .Select(f => f.GetProperty("type").GetString() + ":" + f.GetProperty("name").GetString()).ToList();
            Assert.Equal(["DATUM_PLANE:FRONT", "DATUM_PLANE:RIGHT", "DATUM_PLANE:TOP"], feats.Where(f => f.StartsWith("DATUM_PLANE:")).Order(StringComparer.Ordinal));
            Assert.Single(feats, f => f.StartsWith("COORD_SYS:"));

            Assert.Equal("FILE_EXISTS", await client.CallErrorAsync("new_part_from_template", new() { ["name"] = name }));

            var (ok, body) = await client.CallAsync("new_part_from_template", new() { ["name"] = name + "_b", ["template"] = "no_such_template" });
            Assert.False(ok);
            Assert.Contains("solid_part_mmks_abs", body.GetProperty("error").GetProperty("hint").GetString());
        }
        finally
        {
            await client.CloseQuietlyAsync(name + ".prt");
            foreach (var f in Directory.GetFiles(CreoHost.WorkDir, name + ".prt*")) File.Delete(f);
        }
    }
}
