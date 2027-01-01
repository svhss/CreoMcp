using System.IO.Enumeration;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace CreoMcp.Indexer;

/// <summary>A problem the user can solve (config, folders): shown without a stack trace.</summary>
public sealed class UserException(string message) : Exception(message);

/// <summary>library-config.json. It holds real folder names, so it is not in the repository (library-config.example.json is).</summary>
public sealed record IndexConfig
{
    public required string Database { get; init; }
    public required IReadOnlyList<SourceFolder> Sources { get; init; }
    /// <summary>Paths to leave out, with * and ?, compared with the full path, e.g. "*\\old\\*".</summary>
    public IReadOnlyList<string> Exclude { get; init; } = [];
    /// <summary>Title block fields (part parameters) whose value is stored: material, surface, general tolerance. Of the others only the name.</summary>
    public IReadOnlyList<string> TitleBlockValueFields { get; init; } = [];

    /// <summary>Drawings of larger parts are skipped: mostly imported customer models, no examples.</summary>
    public int MaxPartMb { get; init; } = 20;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true,
        // A misspelled "exclude" must not read folders the user wanted to leave out.
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    };

    public static IndexConfig Load(string path)
    {
        if (!File.Exists(path)) throw new UserException($"There is no config file {path}. Copy library-config.example.json and fill in your folders.");
        IndexConfig? c;
        try
        {
            c = JsonSerializer.Deserialize<IndexConfig>(File.ReadAllText(path), Json);
        }
        catch (JsonException ex)
        {
            throw new UserException($"{path} is not a valid config: {ex.Message}");
        }
        if (c is null || string.IsNullOrWhiteSpace(c.Database) || c.Sources is not { Count: > 0 }) throw new UserException($"{path} needs a \"database\" and at least one entry in \"sources\".");
        foreach (var s in c.Sources)
        {
            if (string.IsNullOrWhiteSpace(s.Root) || !Path.IsPathFullyQualified(s.Root)) throw new UserException($"The source \"{s.Root}\" in {path} is not a full path.");
        }
        return c;
    }

    public bool IsExcluded(string path)
    {
        // The simple expressions use \ as an escape character.
        var p = path.Replace('\\', '/');
        return Exclude.Any(e => FileSystemName.MatchesSimpleExpression(e.Replace('\\', '/'), p, ignoreCase: true));
    }
}

public sealed record SourceFolder
{
    public required string Root { get; init; }
    public IReadOnlyList<string> Tags { get; init; } = [];
    public string? Quality { get; init; }
}
