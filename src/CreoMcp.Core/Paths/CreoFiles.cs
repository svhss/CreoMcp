using System.Text.RegularExpressions;
using CreoMcp.Core.Dto;
using CreoMcp.Core.Errors;

namespace CreoMcp.Core.Paths;

/// <summary>
/// Creo file naming: models are stored as <c>name.ext</c> or versioned <c>name.ext.N</c> (Creo never overwrites;
/// it writes a new version). Names are limited to 31 characters.
/// </summary>
public static partial class CreoFiles
{
    public const int MaxNameLength = 31;

    private static readonly Dictionary<string, ModelKind> Kinds = new(StringComparer.OrdinalIgnoreCase)
    {
        [".prt"] = ModelKind.Part,
        [".asm"] = ModelKind.Assembly,
        [".drw"] = ModelKind.Drawing,
    };

    [GeneratedRegex(@"^[A-Za-z0-9_-]+$")]
    private static partial Regex NameChars();

    [GeneratedRegex(@"\.(\d+)$")]
    private static partial Regex VersionSuffix();

    /// <summary>Strips a trailing version (".3") from a file name: "a.prt.3" → "a.prt".</summary>
    public static string StripVersion(string fileName) => VersionSuffix().Replace(fileName, "");

    /// <summary>The model kind for a file name such as "bracket.prt" or "bracket.prt.2".</summary>
    public static ModelKind? KindOf(string fileName) =>
        Kinds.TryGetValue(Path.GetExtension(StripVersion(fileName)), out var k) ? k : null;

    public static string ExtensionOf(ModelKind kind) => Kinds.First(p => p.Value == kind).Key;

    /// <summary>
    /// Checks a new model name (no extension, 1–31 characters, letters, digits, '_' and '-').
    /// Accepts and strips the expected extension, e.g. "bracket.prt" → "bracket".
    /// </summary>
    public static string ValidateNewName(string? name, ModelKind kind, string argumentName = "name")
    {
        var n = (name ?? "").Trim();
        var ext = ExtensionOf(kind);
        if (n.EndsWith(ext, StringComparison.OrdinalIgnoreCase)) n = n[..^ext.Length];
        if (n.Length == 0 || n.Length > MaxNameLength || !NameChars().IsMatch(n))
        {
            throw new CreoException(ErrorCode.InvalidArgument,
                $"{argumentName} '{name}' is not a valid Creo model name.",
                $"Use 1–{MaxNameLength} characters: letters, digits, '_' or '-', no spaces and no folder, e.g. bracket_01.");
        }
        return n;
    }

    /// <summary>
    /// Finds a model file on disk: "dir/name.ext" or its newest "dir/name.ext.N". Returns null when there is none.
    /// </summary>
    public static string? FindLatest(string directory, string fileName)
    {
        if (!Directory.Exists(directory)) return null;
        var baseName = StripVersion(fileName);
        string? best = null;
        var bestVersion = -1;
        foreach (var file in Directory.EnumerateFiles(directory, baseName + "*"))
        {
            var name = Path.GetFileName(file);
            int version;
            if (name.Equals(baseName, StringComparison.OrdinalIgnoreCase))
            {
                version = 0;
            }
            else if (name.Length > baseName.Length + 1 &&
                     name.StartsWith(baseName + ".", StringComparison.OrdinalIgnoreCase) &&
                     int.TryParse(name.AsSpan(baseName.Length + 1), out var v))
            {
                version = v;
            }
            else
            {
                continue;
            }

            if (version > bestVersion)
            {
                bestVersion = version;
                best = file;
            }
        }
        return best;
    }

    public static bool Exists(string directory, string fileName) => FindLatest(directory, fileName) is not null;
}
