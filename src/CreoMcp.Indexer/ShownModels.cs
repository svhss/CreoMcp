using System.Text;
using System.Text.RegularExpressions;

namespace CreoMcp.Indexer;

/// <summary>
/// The models a drawing file shows, from its "model_names" record. Creo blocks on a dialog when one is missing, so this is
/// known before Creo opens the drawing. PTC does not document the format: use it only for this check.
/// </summary>
public static partial class ShownModels
{
    // One entry per model, e.g. "???default\?bracket?2??.PRT"; an instance of a family table is followed by its generic:
    // "???default\?screw-m6?2??<???default\?screw?2???>?.PRT".
    [GeneratedRegex(@"\\\?([^?<>\\]+)\?")] private static partial Regex Name();
    // Files saved before about 2019: "BRACKET.PRT", or "SCREW-M6<SCREW>.PRT" for an instance.
    [GeneratedRegex(@"^(?:[^?<>\\]+<)*([^?<>\\]+)>*\.(?:PRT|ASM)$", RegexOptions.IgnoreCase)] private static partial Regex OldEntry();
    [GeneratedRegex(@"\.(PRT|ASM)$", RegexOptions.IgnoreCase)] private static partial Regex Extension();

    /// <summary>File names such as "bracket.prt"; null when the record is missing or not understood.</summary>
    public static IReadOnlyList<string>? Read(ReadOnlySpan<byte> file)
    {
        var start = file.IndexOf("model_names\0"u8);
        if (start < 0) return null;
        var data = file[(start + "model_names\0"u8.Length)..];
        // 0xF8 and the number of entries; how a number over 127 is written is not known.
        if (data.Length < 2 || data[0] != 0xF8 || data[1] is 0 or > 127) return null;
        var count = data[1];
        data = data[2..];
        var result = new List<string>();
        for (var i = 0; i < count; i++)
        {
            var end = data.IndexOf((byte)0);
            if (end < 0) return null;
            var entry = Encoding.Latin1.GetString(data[..end]);
            data = data[(end + 1)..];
            var names = Name().Matches(entry);
            var extension = Extension().Match(entry);
            if (OldEntry().Match(entry) is { Success: true } old)
            {
                result.Add((old.Groups[1].Value + extension.Value).ToLowerInvariant());
                continue;
            }
            if (names.Count == 0 || !extension.Success) return null;
            // The file on disk is the generic's.
            result.Add((names[^1].Groups[1].Value + extension.Value).ToLowerInvariant());
        }
        return result;
    }
}
