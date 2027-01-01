using System.Text.Json;

namespace CreoMcp.Tests.Integration;

/// <summary>Change tools and save_model on a copy of piston.prt in the test work folder. Removes the files it saves.</summary>
[Collection("Creo")]
[Trait("Category", "Creo")]
public sealed class ChangeToolsIT
{
    public ChangeToolsIT() => CreoHost.PrepareSamples();

    private static double Dim(JsonElement dims, string symbol) =>
        dims.GetProperty("dimensions").EnumerateArray().Single(d => d.GetProperty("symbol").GetString() == symbol).GetProperty("value").GetDouble();

    [CreoFact]
    public async Task Piston_change_regen_undo_and_save()
    {
        await using var client = await CreoHost.StartAsync();
        try
        {
            await client.CallOkAsync("open_model", new() { ["path"] = "piston.prt" });
            var info0 = await client.CallOkAsync("model_info");
            Assert.True(info0.TryGetProperty("mass_properties", out var mass0), info0.ToString());
            var volume0 = mass0.GetProperty("volume").GetDouble();

            // A valid change: OVAL_CUT (id 50) slot length d9 18 -> 16 regenerates and changes the volume.
            var set = await client.CallOkAsync("set_dimension", new() { ["dimension"] = "d9", ["value"] = 16, ["feature_id"] = 50 });
            Assert.Equal(18, set.GetProperty("old_value").GetDouble());
            Assert.True(set.GetProperty("regen").GetProperty("regenerated").GetBoolean());
            Assert.Contains("OVAL_CUT", set.GetProperty("change").GetString());
            var volume1 = (await client.CallOkAsync("model_info")).GetProperty("mass_properties").GetProperty("volume").GetDouble();
            Assert.NotEqual(volume0, volume1, 3);

            // A breaking change (slot shorter than its width) fails, is undone, and leaves no failed features.
            var (ok, body) = await client.CallAsync("set_dimension", new() { ["dimension"] = "d9", ["value"] = 5 });
            Assert.False(ok);
            var error = body.GetProperty("error");
            Assert.Equal("REGEN_FAILED", error.GetProperty("code").GetString());
            Assert.Equal(50, error.GetProperty("feature_id").GetInt32());
            Assert.Contains("undone", error.GetProperty("message").GetString());
            Assert.Equal(16, Dim(await client.CallOkAsync("list_dimensions", new() { ["feature_id"] = 50 }), "d9"));
            Assert.False((await client.CallOkAsync("list_features")).TryGetProperty("failed_feature_ids", out _));

            // The undo call from the first change restores the original value.
            var undo = set.GetProperty("undo").GetProperty("arguments");
            await client.CallOkAsync("set_dimension", new() { ["dimension"] = undo.GetProperty("dimension").GetString(), ["value"] = undo.GetProperty("value").GetDouble() });
            var volume2 = (await client.CallOkAsync("model_info")).GetProperty("mass_properties").GetProperty("volume").GetDouble();
            Assert.Equal(volume0, volume2, 3);

            Assert.Equal("INVALID_ARGUMENT", await client.CallErrorAsync("set_dimension", new() { ["dimension"] = "d3", ["value"] = -2 })); // diameter
            Assert.Equal("REFERENCE_NOT_FOUND", await client.CallErrorAsync("set_dimension", new() { ["dimension"] = "d9", ["value"] = 17, ["feature_id"] = 95 }));

            // Parameters: keep the type, create only on request.
            var p = await client.CallOkAsync("set_parameter", new() { ["name"] = "description", ["value"] = "MCP test piston" });
            Assert.Equal("MCP test piston", p.GetProperty("new_value").GetString());
            Assert.Equal("REFERENCE_NOT_FOUND", await client.CallErrorAsync("set_parameter", new() { ["name"] = "MCP_LEN", ["value"] = 12.5 }));
            await client.CallOkAsync("set_parameter", new() { ["name"] = "MCP_LEN", ["value"] = 12.5, ["create"] = true });
            var parms = (await client.CallOkAsync("get_parameters")).GetProperty("parameters").EnumerateArray().ToList();
            Assert.Contains(parms, x => x.GetProperty("name").GetString() == "MCP_LEN" && x.GetProperty("value").GetDouble() == 12.5);
            Assert.Contains(parms, x => x.GetProperty("name").GetString() == "DESCRIPTION" && x.GetProperty("value").GetString() == "MCP test piston");
            Assert.Equal("INVALID_ARGUMENT", await client.CallErrorAsync("set_parameter", new() { ["name"] = "MCP_LEN", ["value"] = "long" }));

            // Feature operations need Creo's resolve mode; this Creo runs in no-resolve mode.
            var (suppressOk, suppress) = await client.CallAsync("suppress_feature", new() { ["feature_id"] = 136 });
            if (suppressOk) await client.CallOkAsync("resume_feature", new() { ["feature_id"] = 136 });
            else Assert.Equal("NOT_SUPPORTED_BY_BACKEND", suppress.GetProperty("error").GetProperty("code").GetString());

            // Save in place (new version), then under a new name.
            var saved = await client.CallOkAsync("save_model");
            Assert.Equal("piston.prt.2", saved.GetProperty("path").GetString());
            Assert.True(File.Exists(Path.Combine(CreoHost.WorkDir, "piston.prt.2")));
            var renamed = await client.CallOkAsync("save_model", new() { ["name"] = "piston_m5" });
            Assert.Equal("piston_m5.prt", renamed.GetProperty("model").GetString());
            // The version number carries over from the model (piston.prt.2 -> piston_m5.prt.2); the old file stays.
            Assert.Matches(@"^piston_m5\.prt\.\d+$", renamed.GetProperty("path").GetString());
            Assert.True(File.Exists(Path.Combine(CreoHost.WorkDir, renamed.GetProperty("path").GetString()!)));
            Assert.True(File.Exists(Path.Combine(CreoHost.WorkDir, "piston.prt.2")));
            Assert.Equal("piston.prt", renamed.GetProperty("renamed_from").GetString());
            Assert.Equal("FILE_EXISTS", await client.CallErrorAsync("save_model", new() { ["name"] = "piston" }));

            // Closing the renamed model really removes it from the session.
            await client.CallOkAsync("close_model", new() { ["name"] = "piston_m5.prt" });
            var open = (await client.CallOkAsync("list_open_models")).GetProperty("models").EnumerateArray().Select(x => x.GetProperty("file_name").GetString()).ToList();
            Assert.DoesNotContain("piston_m5.prt", open);
            Assert.DoesNotContain("piston.prt", open);
        }
        finally
        {
            await client.CloseQuietlyAsync("piston_m5.prt", "piston.prt");
            // Only the files this test wrote (piston.prt.N, piston_m5.prt[.N]); never piston.prt itself.
            foreach (var f in Directory.EnumerateFiles(CreoHost.WorkDir, "piston*"))
            {
                if (System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileName(f), @"^(piston\.prt\.\d+|piston_m5\.prt(\.\d+)?)$")) File.Delete(f);
            }
        }
    }
}
