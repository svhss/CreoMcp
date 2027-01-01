using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace CreoMcp.Tests.Integration;

/// <summary>regenerate, export_step and export_image on the PTC sample piston.prt (a copy in the test work folder).</summary>
[Collection("Creo")]
[Trait("Category", "Creo")]
public sealed class OutputToolsIT
{
    public OutputToolsIT() => CreoHost.PrepareSamples();

    [CreoFact]
    public async Task Piston_regenerate_step_and_image()
    {
        var outDir = Path.Combine(CreoHost.WorkDir, "_out");
        if (Directory.Exists(outDir)) Directory.Delete(outDir, recursive: true);

        await using var client = await CreoHost.StartAsync();
        try
        {
            await client.CallOkAsync("open_model", new() { ["path"] = "piston.prt" });

            var regen = await client.CallOkAsync("regenerate");
            Assert.True(regen.GetProperty("regenerated").GetBoolean());
            Assert.Equal(13, regen.GetProperty("feature_count").GetInt32());

            // STEP: written where asked, refused a second time without overwrite.
            var step = await client.CallOkAsync("export_step", new() { ["path"] = "_out/piston" });
            Assert.Equal("_out/piston.stp", step.GetProperty("path").GetString());
            var stepFile = Path.Combine(outDir, "piston.stp");
            Assert.StartsWith("ISO-10303-21;", File.ReadLines(stepFile).First());
            Assert.True(new FileInfo(stepFile).Length > 10_000);
            Assert.Equal("FILE_EXISTS", await client.CallErrorAsync("export_step", new() { ["path"] = "_out/piston.stp" }));
            var again = await client.CallOkAsync("export_step", new() { ["path"] = "_out/piston.stp", ["overwrite"] = true });
            Assert.True(again.GetProperty("overwritten").GetBoolean());
            // No files left behind; an empty folder Creo still holds open is removed later.
            Assert.False(Directory.EnumerateFiles(Path.Combine(CreoHost.WorkDir, ".creomcp_tmp"), "*", SearchOption.AllDirectories).Any());

            // Image: a PNG of the requested size, returned and saved.
            var raw = await client.CallToolAsync("export_image", new Dictionary<string, object?> { ["width"] = 400, ["height"] = 300, ["path"] = "_out/piston.png" });
            Assert.NotEqual(true, raw.IsError);
            var image = Assert.IsType<ImageContentBlock>(raw.Content[1]);
            Assert.Equal("image/png", image.MimeType);
            var png = File.ReadAllBytes(Path.Combine(outDir, "piston.png"));
            Assert.Equal(400, PngWidth(png));
            Assert.Equal(300, PngHeight(png));

            // Saved views: piston.prt has the standard ones (DEFAULT, FRONT, ...).
            var body = JsonDocument.Parse(((TextContentBlock)raw.Content[0]).Text).RootElement.GetProperty("result");
            Assert.Equal("current", body.GetProperty("view").GetString());
            var views = body.GetProperty("available_views").EnumerateArray().Select(v => v.GetString()).ToList();
            Assert.Contains("DEFAULT", views);
            Assert.Contains("FRONT", views);
            var front = await client.CallOkAsync("export_image", new() { ["view"] = "front", ["width"] = 200, ["height"] = 200 });
            Assert.Equal("FRONT", front.GetProperty("view").GetString());
            Assert.Equal("INVALID_ARGUMENT", await client.CallErrorAsync("export_image", new() { ["view"] = "NO_SUCH_VIEW" }));
        }
        finally
        {
            await client.CloseQuietlyAsync("piston.prt");
        }
    }

    private static int PngWidth(byte[] png) => (png[16] << 24) | (png[17] << 16) | (png[18] << 8) | png[19];
    private static int PngHeight(byte[] png) => (png[20] << 24) | (png[21] << 16) | (png[22] << 8) | png[23];
}
