using System.Globalization;
using System.Text.Json;
using CreoMcp.Core.Dto;
using CreoMcp.Core.Errors;

namespace CreoMcp.Core.Udf;

/// <summary>How a UDF is scaled when placed.</summary>
public enum UdfScaleMode
{
    /// <summary>The UDF's dimension numbers are kept, read in the model's units.</summary>
    SameDims,
    /// <summary>The UDF's physical size is kept (converted between units).</summary>
    SameSize,
    /// <summary>The UDF's size times <see cref="PlaceUdfPlan.ScaleFactor"/>.</summary>
    Custom,
}

/// <summary>A checked place_udf request: what the backend passes to Creo.</summary>
public sealed record PlaceUdfPlan(
    UdfInfo Udf,
    string GphPath,
    IReadOnlyList<(string Prompt, string Reference, string? Type)> References,
    IReadOnlyList<(string Name, double Value)> VariantDimensions,
    UdfScaleMode Scale,
    double? ScaleFactor,
    IReadOnlyList<double>? Quadrant);

/// <summary>
/// The UDF library: "udf" in the work folder, each UDF as &lt;name&gt;.gph plus a description file &lt;name&gt;.json.
/// </summary>
/// <remarks>
/// The VB API cannot read a .gph file's prompts before placing it, and a missing or misspelled prompt makes Creo ask the
/// user interactively. So the server places only UDFs with a description file
/// that lists the prompts, and checks the call against it before Creo sees it.
/// Description file:
/// { "description": "...", "length_unit": "inch", "scale": "same_dims", "quadrant": "required",
///   "references": [ { "prompt": "embedding surface?", "type": "surface", "description": "..." } ],
///   "variant_dimensions": [ { "name": "d11", "description": "...", "default": 5 } ], "notes": [ "..." ] }
/// </remarks>
public sealed class UdfLibrary(string folder)
{
    public const string FolderName = "udf";

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    private static readonly string[] ReferenceTypes = ["surface", "datum_plane", "plane", "axis", "edge", "csys", "point"];

    public string Folder { get; } = folder;

    /// <summary>All UDFs with a .gph file. UDFs without a valid description file come back as warnings.</summary>
    public (List<UdfInfo> Udfs, List<string> Warnings) List()
    {
        var udfs = new List<UdfInfo>();
        var warnings = new List<string>();
        if (!Directory.Exists(Folder)) return (udfs, ["The UDF folder does not exist yet: no UDFs can be placed."]);
        foreach (var name in GphNames())
        {
            try
            {
                udfs.Add(Load(name).Info);
            }
            catch (CreoException ex)
            {
                warnings.Add(ex.Error.Message);
            }
        }
        return (udfs, warnings);
    }

    /// <summary>Loads one UDF by name (without extension, case-insensitive).</summary>
    public (UdfInfo Info, string GphPath) Load(string? name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.Contains('.') && !name.EndsWith(".gph", StringComparison.OrdinalIgnoreCase))
        {
            throw new CreoException(ErrorCode.InvalidArgument, $"'{name}' is not a UDF name.", AvailableHint());
        }
        var baseName = name.EndsWith(".gph", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name;
        if (baseName.Length > CreoFilesMaxUdfName)
        {
            throw new CreoException(ErrorCode.InvalidArgument, $"UDF name '{baseName}' is longer than {CreoFilesMaxUdfName} characters; Creo refuses it.", "Rename the .gph file.");
        }
        var gph = GphNames().FirstOrDefault(n => n.Equals(baseName, StringComparison.OrdinalIgnoreCase))
            ?? throw new CreoException(ErrorCode.ModelNotFound, $"No UDF {baseName} in the work folder's {FolderName} folder.", AvailableHint());
        var jsonPath = Path.Combine(Folder, gph + ".json");
        if (!File.Exists(jsonPath))
        {
            throw new CreoException(ErrorCode.NotSupportedByBackend,
                $"UDF {gph} has no description file {FolderName}/{gph}.json, so it cannot be placed safely.",
                "Tell the user: the server needs the UDF's reference prompts (exact text) in that file; a wrong prompt makes Creo ask in a dialog. See creo/udf/hole_quadrant.json for an example.");
        }
        UdfFile file;
        try
        {
            file = JsonSerializer.Deserialize<UdfFile>(File.ReadAllText(jsonPath), Json)
                ?? throw new JsonException("empty file");
        }
        catch (JsonException ex)
        {
            throw new CreoException(ErrorCode.InvalidArgument, $"{FolderName}/{gph}.json is not valid: {ex.Message}", "Tell the user to fix the file.");
        }
        if (file.References is null || file.References.Count == 0 || file.References.Any(r => string.IsNullOrWhiteSpace(r.Prompt)))
        {
            throw new CreoException(ErrorCode.InvalidArgument, $"{FolderName}/{gph}.json lists no reference prompts.", "Tell the user to add the UDF's prompts to the file.");
        }
        var badType = file.References.FirstOrDefault(r => r.Type is not null && !ReferenceTypes.Contains(r.Type));
        if (badType is not null)
        {
            throw new CreoException(ErrorCode.InvalidArgument, $"{FolderName}/{gph}.json: reference type '{badType.Type}' is unknown.", $"Use one of: {string.Join(", ", ReferenceTypes)}.");
        }
        if (file.Scale is not null) ParseScale(file.Scale, $"{FolderName}/{gph}.json scale");
        var info = new UdfInfo
        {
            Name = gph,
            Description = file.Description,
            References = file.References.Select(r => new UdfReferenceSpec { Prompt = r.Prompt!, Description = r.Description, Type = r.Type }).ToList(),
            VariantDimensions = file.VariantDimensions?.Where(v => !string.IsNullOrWhiteSpace(v.Name))
                .Select(v => new UdfVariantSpec { Name = v.Name!, Description = v.Description, Default = v.Default }).ToList(),
            Scale = file.Scale ?? "same_dims",
            QuadrantRequired = string.Equals(file.Quadrant, "required", StringComparison.OrdinalIgnoreCase),
            LengthUnit = file.LengthUnit,
            Notes = file.Notes,
        };
        return (info, Path.Combine(Folder, gph + ".gph"));
    }

    /// <summary>Checks a place_udf call against the description file. Throws INVALID_ARGUMENT with the fix.</summary>
    public PlaceUdfPlan Plan(PlaceUdfInput input)
    {
        var (info, gph) = Load(input.Udf);
        var given = input.References ?? new Dictionary<string, string>();
        var refs = new List<(string, string, string?)>();
        var missing = new List<string>();
        foreach (var spec in info.References)
        {
            var match = given.Where(kv => Same(kv.Key, spec.Prompt)).ToList();
            if (match.Count == 0) missing.Add(spec.Prompt);
            else refs.Add((spec.Prompt, match[0].Value, spec.Type));
        }
        var unknown = given.Keys.Where(k => info.References.All(s => !Same(k, s.Prompt))).ToList();
        if (missing.Count > 0 || unknown.Count > 0)
        {
            var msg = missing.Count > 0 ? $"Missing reference(s) for prompt(s): {Quote(missing)}." : "";
            if (unknown.Count > 0) msg += (msg.Length > 0 ? " " : "") + $"Unknown prompt(s): {Quote(unknown)}.";
            throw new CreoException(ErrorCode.InvalidArgument, $"UDF {info.Name}: {msg}",
                $"Give exactly these prompts as keys of references: {Quote(info.References.Select(r => r.Prompt))} (see list_udfs).");
        }

        var variants = new List<(string, double)>();
        foreach (var (name, value) in input.VariantDimensions ?? new Dictionary<string, double>())
        {
            var spec = info.VariantDimensions?.FirstOrDefault(v => v.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (spec is null)
            {
                // Creo silently ignores an unknown variant name (seen live), so the AI would believe a value was applied.
                throw new CreoException(ErrorCode.InvalidArgument, $"UDF {info.Name} has no variant dimension '{name}'.",
                    info.VariantDimensions is { Count: > 0 }
                        ? $"Use one of: {Quote(info.VariantDimensions.Select(v => v.Name))}, or change the placed dimensions afterwards with set_dimension."
                        : "This UDF has no variant dimensions: place it, then change the returned dimensions with set_dimension.");
            }
            if (!double.IsFinite(value)) throw new CreoException(ErrorCode.InvalidArgument, $"Variant dimension {name} must be a number.", "Give a number in model units.");
            variants.Add((spec.Name, value));
        }

        var (mode, factor) = ParseScale(input.Scale ?? info.Scale ?? "same_dims", "scale");

        if (input.Quadrant is not null && (input.Quadrant.Count != 3 || input.Quadrant.Any(x => !double.IsFinite(x))))
        {
            throw new CreoException(ErrorCode.InvalidArgument, "quadrant must be three numbers [x, y, z].", "Give a point in model coordinates on the side where the UDF should go.");
        }
        if (info.QuadrantRequired && input.Quadrant is null)
        {
            throw new CreoException(ErrorCode.InvalidArgument, $"UDF {info.Name} needs a quadrant point.",
                "Give quadrant [x, y, z]: a point (model coordinates) on the placement surface, on the side of the references where the UDF should go. " +
                "Without it Creo would ask the user.");
        }
        return new PlaceUdfPlan(info, gph, refs, variants, mode, factor, input.Quadrant);
    }

    public static (UdfScaleMode Mode, double? Factor) ParseScale(string text, string argumentName)
    {
        switch (text.Trim().ToLowerInvariant())
        {
            case "same_dims": return (UdfScaleMode.SameDims, null);
            case "same_size": return (UdfScaleMode.SameSize, null);
        }
        if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var f) && f > 0 && double.IsFinite(f))
        {
            return (UdfScaleMode.Custom, f);
        }
        throw new CreoException(ErrorCode.InvalidArgument, $"{argumentName} '{text}' is not valid.",
            "Use same_dims (keep the UDF's numbers in model units), same_size (keep its physical size) or a positive factor such as \"0.5\".");
    }

    /// <summary>Creo limits the UDF name argument to 32 characters (XStringTooLong, seen live).</summary>
    private const int CreoFilesMaxUdfName = 32;

    private IEnumerable<string> GphNames() =>
        Directory.Exists(Folder)
            ? Directory.EnumerateFiles(Folder, "*.gph").Select(Path.GetFileNameWithoutExtension).OfType<string>().Order(StringComparer.OrdinalIgnoreCase)
            : [];

    private string AvailableHint()
    {
        var names = GphNames().ToList();
        return names.Count == 0 ? "No UDFs are installed in the work folder's udf folder." : $"Available UDFs: {string.Join(", ", names)} (see list_udfs).";
    }

    private static bool Same(string a, string b) => string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);

    private static string Quote(IEnumerable<string> items) => string.Join(", ", items.Select(i => $"\"{i}\""));

    private sealed record UdfFile
    {
        public string? Description { get; init; }
        public string? LengthUnit { get; init; }
        public string? Scale { get; init; }
        public string? Quadrant { get; init; }
        public List<RefEntry>? References { get; init; }
        public List<VarEntry>? VariantDimensions { get; init; }
        public List<string>? Notes { get; init; }
    }

    private sealed record RefEntry
    {
        public string? Prompt { get; init; }
        public string? Type { get; init; }
        public string? Description { get; init; }
    }

    private sealed record VarEntry
    {
        public string? Name { get; init; }
        public string? Description { get; init; }
        public double? Default { get; init; }
    }
}
