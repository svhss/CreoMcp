using System.Text;
using CreoMcp.Core.Errors;

namespace CreoMcp.Core.Mapkeys;

/// <summary>One mapkey: its name (key sequence), label and the macro string for IpfcBaseSession.RunMacro.</summary>
public sealed record Mapkey(string Name, string? Label, string Macro);

/// <summary>
/// Reads mapkeys from a config file in Creo's format (mapkey NAME [@MAPKEY_LABEL...;][@MAPKEY_NAME...;]MACRO, with
/// "mapkey(continued)" lines after a trailing backslash). run_mapkey runs only mapkeys from mapkeys.pro in the work
/// folder, which the user curates; the AI never passes a raw macro string.
/// </summary>
public static class MapkeyFile
{
    public const string FileName = "mapkeys.pro";

    public static List<Mapkey> Parse(string text)
    {
        var entries = new List<(string Name, StringBuilder Value)>();
        (string Name, StringBuilder Value)? current = null;
        var continued = false;
        foreach (var raw in text.Replace("\r\n", "\n").Split('\n'))
        {
            var line = raw.TrimStart('\uFEFF').TrimEnd();
            string body;
            if (continued && line.StartsWith("mapkey(continued)", StringComparison.OrdinalIgnoreCase) && current is not null)
            {
                body = line["mapkey(continued)".Length..].TrimStart();
            }
            else if (line.StartsWith("mapkey ", StringComparison.OrdinalIgnoreCase) || line.StartsWith("mapkey\t", StringComparison.OrdinalIgnoreCase))
            {
                var rest = line[7..].TrimStart();
                var space = rest.IndexOfAny([' ', '\t']);
                if (space <= 0) { continued = false; current = null; continue; }
                current = (rest[..space], new StringBuilder());
                entries.Add(current.Value);
                body = rest[(space + 1)..].TrimStart();
            }
            else
            {
                continued = false;
                current = null;
                continue;
            }
            continued = body.EndsWith('\\');
            if (continued) body = body[..^1];
            current!.Value.Value.Append(body);
        }

        var result = new List<Mapkey>();
        foreach (var (name, value) in entries)
        {
            var v = value.ToString().Trim();
            string? label = null;
            // Leading @MAPKEY_LABEL / @MAPKEY_NAME segments end at the first ';'. The macro is what follows (the
            // RunMacro docs: "the mapkey value minus the key sequence and the name").
            while (v.StartsWith("@MAPKEY_", StringComparison.OrdinalIgnoreCase))
            {
                var semi = v.IndexOf(';');
                if (semi < 0) { v = ""; break; }
                var seg = v[..semi];
                if (seg.StartsWith("@MAPKEY_LABEL", StringComparison.OrdinalIgnoreCase)) label = seg["@MAPKEY_LABEL".Length..].Trim();
                v = v[(semi + 1)..].TrimStart();
            }
            if (v.StartsWith(';')) v = v[1..].TrimStart();
            if (v.Length > 0) result.Add(new Mapkey(name, string.IsNullOrEmpty(label) ? null : label, v));
        }
        return result;
    }

    /// <summary>Finds a mapkey by name (case-sensitive first, as Creo key sequences are; then case-insensitive).</summary>
    public static Mapkey Find(string workFolderRoot, string? name)
    {
        var path = Path.Combine(workFolderRoot, FileName);
        if (!File.Exists(path))
        {
            throw new CreoException(ErrorCode.NotSupportedByBackend, $"No {FileName} in the work folder, so no mapkeys can be run.",
                $"Tell the user: run_mapkey runs only mapkeys they put in {FileName} in the work folder.");
        }
        var all = Parse(File.ReadAllText(path));
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new CreoException(ErrorCode.InvalidArgument, "name is empty.", Available(all));
        }
        return all.FirstOrDefault(m => m.Name == name) ?? all.FirstOrDefault(m => m.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            ?? throw new CreoException(ErrorCode.InvalidArgument, $"No mapkey '{name}' in {FileName}.", Available(all));
    }

    private static string Available(List<Mapkey> all) =>
        all.Count == 0 ? $"{FileName} has no mapkeys." :
        "Available mapkeys: " + string.Join(", ", all.Take(40).Select(m => m.Label is null ? m.Name : $"{m.Name} ({m.Label})")) + ".";
}
