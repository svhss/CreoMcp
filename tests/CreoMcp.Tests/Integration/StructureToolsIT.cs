using System.Text.Json;

namespace CreoMcp.Tests.Integration;

/// <summary>Read-only structure tools on the PTC sample piston.prt (13 features, mm, no real material).</summary>
[Collection("Creo")]
[Trait("Category", "Creo")]
public sealed class StructureToolsIT
{
    public StructureToolsIT() => CreoHost.PrepareSamples();

    private static double[] Vec(JsonElement e) => e.EnumerateArray().Select(x => x.GetDouble()).ToArray();

    private static void Near(double[] expected, double[] actual, double tol = 1e-6)
    {
        Assert.Equal(expected.Length, actual.Length);
        for (var i = 0; i < expected.Length; i++) Assert.InRange(actual[i], expected[i] - tol, expected[i] + tol);
    }

    [CreoFact]
    public async Task Piston_structure()
    {
        await using var client = await CreoHost.StartAsync();
        try
        {
            await client.CallOkAsync("open_model", new() { ["path"] = "piston.prt" });

            // list_features: model tree order, types, parents
            var features = await client.CallOkAsync("list_features");
            Assert.Equal("piston.prt", features.GetProperty("model").GetString());
            Assert.False(features.TryGetProperty("failed_feature_ids", out _));
            var feats = features.GetProperty("features").EnumerateArray().ToList();
            Assert.Equal(13, feats.Count);
            Assert.Equal(Enumerable.Range(1, 13), feats.Select(f => f.GetProperty("number").GetInt32()));
            var top = feats.Single(f => f.TryGetProperty("name", out var n) && n.GetString() == "TOP");
            Assert.Equal("DATUM_PLANE", top.GetProperty("type").GetString());
            var oval = feats.Single(f => f.TryGetProperty("name", out var n) && n.GetString() == "OVAL_CUT");
            Assert.Equal("CUT", oval.GetProperty("type").GetString());
            Assert.Equal("Extrude", oval.GetProperty("subtype").GetString());
            Assert.Equal("active", oval.GetProperty("status").GetString());
            var right = feats.Single(f => f.TryGetProperty("name", out var n) && n.GetString() == "RIGHT");
            Assert.Contains(right.GetProperty("id").GetInt32(), oval.GetProperty("parents").EnumerateArray().Select(p => p.GetInt32()));
            Assert.Contains(oval.GetProperty("id").GetInt32(), right.GetProperty("children").EnumerateArray().Select(c => c.GetInt32()));
            Assert.Contains(feats, f => f.GetProperty("type").GetString() == "HOLE");

            // list_references: default datums, outward face normals, surface limit
            var refs = await client.CallOkAsync("list_references", new() { ["max_surfaces"] = 12 });
            Assert.Equal("mm", refs.GetProperty("length_unit").GetString());
            var planes = refs.GetProperty("datum_planes").EnumerateArray().ToDictionary(p => p.GetProperty("name").GetString()!);
            Assert.Equal(["RIGHT", "TOP", "FRONT", "DTM1", "DTM2"], planes.Keys);
            Assert.Equal("datum:TOP", planes["TOP"].GetProperty("ref").GetString());
            Near([1, 0, 0], Vec(planes["RIGHT"].GetProperty("normal")));
            Near([0, 1, 0], Vec(planes["TOP"].GetProperty("normal")));
            Near([0, 0, 1], Vec(planes["FRONT"].GetProperty("normal")));
            Near([0, -2, 0], Vec(planes["DTM1"].GetProperty("origin")));
            Assert.Contains(refs.GetProperty("coordinate_systems").EnumerateArray(), c => c.GetProperty("ref").GetString() == "csys:DEFAULT_CSYS");
            var surfaces = refs.GetProperty("surfaces").EnumerateArray().ToList();
            Assert.Equal(12, surfaces.Count);
            Assert.Equal(14, refs.GetProperty("surface_count").GetInt32());
            var areas = surfaces.Select(s => s.GetProperty("area").GetDouble()).ToList();
            Assert.Equal(areas.OrderByDescending(a => a), areas);
            // The piston's top face (y = 0) points up (+Y), its bottom ring (y = -18.5) points down: normals are outward.
            var planar = surfaces.Where(s => s.GetProperty("kind").GetString() == "plane").ToList();
            var topFace = planar.Single(s => Math.Abs(Vec(s.GetProperty("center"))[1]) < 1e-6);
            Near([0, 1, 0], Vec(topFace.GetProperty("normal")));
            var bottomFace = planar.Single(s => Math.Abs(Vec(s.GetProperty("center"))[1] + 18.5) < 1e-6);
            Near([0, -1, 0], Vec(bottomFace.GetProperty("normal")));
            Assert.StartsWith("geom:surface:", topFace.GetProperty("ref").GetString());
            var cyl = surfaces.First(s => s.GetProperty("kind").GetString() == "cylinder");
            Assert.Equal(10.5, cyl.GetProperty("radius").GetDouble(), 6);

            // get_parameters
            var parms = (await client.CallOkAsync("get_parameters")).GetProperty("parameters").EnumerateArray().ToList();
            var desc = parms.Single(p => p.GetProperty("name").GetString() == "DESCRIPTION");
            Assert.Equal("string", desc.GetProperty("type").GetString());
            Assert.Contains(parms, p => p.GetProperty("name").GetString() == "PTC_UNITS_LENGTH" && p.GetProperty("value").GetString() == "mm");

            // list_dimensions: all, and one feature
            var dims = await client.CallOkAsync("list_dimensions");
            Assert.Equal(11, dims.GetProperty("dimensions").GetArrayLength());
            var ovalDims = (await client.CallOkAsync("list_dimensions", new() { ["feature_id"] = oval.GetProperty("id").GetInt32() }))
                .GetProperty("dimensions").EnumerateArray().ToDictionary(d => d.GetProperty("symbol").GetString()!, d => d.GetProperty("value").GetDouble());
            Assert.Equal(new Dictionary<string, double> { ["d8"] = 12.5, ["d9"] = 18 }, ovalDims);

            // model_info: units, mass without real density, bounding box
            var info = await client.CallOkAsync("model_info");
            Assert.Equal("mm", info.GetProperty("units").GetProperty("length").GetString());
            Assert.Equal(13, info.GetProperty("feature_count").GetInt32());
            var mass = info.GetProperty("mass_properties");
            Assert.False(mass.GetProperty("mass_is_real").GetBoolean());
            Assert.InRange(mass.GetProperty("volume").GetDouble(), 2400, 2500);
            Assert.Contains(info.GetProperty("warnings").EnumerateArray(), w => w.GetString()!.Contains("not report it as a real mass"));
            var size = Vec(info.GetProperty("bounding_box").GetProperty("size"));
            Near([21.0, 18.5, 21.017], size, 0.01); // solid only, datum planes not counted
        }
        finally
        {
            await client.CloseQuietlyAsync("piston.prt");
        }
    }

    [CreoFact]
    public async Task Structure_errors()
    {
        await using var client = await CreoHost.StartAsync();
        try
        {
            await client.CallOkAsync("open_model", new() { ["path"] = "piston.prt" });
            Assert.Equal("REFERENCE_NOT_FOUND", await client.CallErrorAsync("list_dimensions", new() { ["feature_id"] = 999999 }));
            Assert.Equal("REFERENCE_NOT_FOUND", await client.CallErrorAsync("get_parameters", new() { ["feature_id"] = 999999 }));
            Assert.Equal("MODEL_NOT_FOUND", await client.CallErrorAsync("list_features", new() { ["model"] = "not_open.prt" }));
        }
        finally
        {
            await client.CloseQuietlyAsync("piston.prt");
        }
    }
}
