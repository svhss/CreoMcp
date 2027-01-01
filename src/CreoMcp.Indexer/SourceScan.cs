using CreoMcp.Core.Dto;
using CreoMcp.Core.Paths;

namespace CreoMcp.Indexer;

/// <summary>The newest version of one Creo file, e.g. bracket.drw.7.</summary>
/// <param name="Name">Without version: "bracket.drw".</param>
public sealed record ModelFile(string FullPath, string Name, int Version);

/// <param name="Path">Full path without version. It is the key in the library, so that a new version replaces the old one.</param>
public sealed record FoundDrawing(string Path, ModelFile File, SourceFolder Source);

/// <summary>A folder with drawings and all its models (newest versions): Creo finds a part only beside its drawing.</summary>
public sealed record FoundFolder(string Path, IReadOnlyList<FoundDrawing> Drawings, IReadOnlyDictionary<string, ModelFile> Models);

/// <summary>What is in the source folders. Only lists files; nothing is opened or changed.</summary>
public sealed record SourceScan(IReadOnlyList<FoundFolder> Folders, IReadOnlyList<string> PdfWithoutDrawing)
{
    public int DrawingCount => Folders.Sum(f => f.Drawings.Count);

    public static SourceScan Of(IndexConfig config)
    {
        var folders = new List<FoundFolder>();
        var pdfs = new List<string>();
        foreach (var source in Walk(config).GroupBy(w => w.Source))
        {
            var drawn = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var found = new List<string>();
            foreach (var (_, folder, files) in source)
            {
                drawn.UnionWith(folder.Models.Keys.Where(m => CreoFiles.KindOf(m) == ModelKind.Drawing).Select(m => Path.GetFileNameWithoutExtension(m)));
                if (folder.Drawings.Count > 0) folders.Add(folder);
                found.AddRange(files.Where(f => Path.GetExtension(f).Equals(".pdf", StringComparison.OrdinalIgnoreCase)));
            }
            pdfs.AddRange(found.Where(f => !drawn.Contains(Path.GetFileNameWithoutExtension(f))));
        }
        return new SourceScan(folders, pdfs.Distinct(StringComparer.OrdinalIgnoreCase).ToList());
    }

    /// <summary>
    /// The folders with drawings, each found when it is asked for: a run on a large network drive starts with the first
    /// drawing at once, not after the last file is listed.
    /// </summary>
    public static IEnumerable<FoundFolder> FoldersOf(IndexConfig config) => Walk(config).Select(w => w.Folder).Where(f => f.Drawings.Count > 0);

    private static IEnumerable<(SourceFolder Source, FoundFolder Folder, List<string> Files)> Walk(IndexConfig config)
    {
        foreach (var s in config.Sources)
            if (!Directory.Exists(s.Root)) throw new UserException($"The source folder {s.Root} does not exist or cannot be reached.");
        return Folders();

        IEnumerable<(SourceFolder, FoundFolder, List<string>)> Folders()
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var source in config.Sources)
            {
                var open = new Stack<string>([source.Root]);
                while (open.TryPop(out var folder))
                {
                    foreach (var sub in Directory.GetDirectories(folder, "*", new EnumerationOptions()).OrderByDescending(d => d, StringComparer.OrdinalIgnoreCase)) open.Push(sub);
                    var files = Directory.GetFiles(folder, "*", new EnumerationOptions()).Where(f => !config.IsExcluded(f)).ToList();
                    var models = Newest(files);
                    // Two sources can overlap: the first one counts.
                    var drawings = models.Values.Where(m => CreoFiles.KindOf(m.Name) == ModelKind.Drawing)
                        .Select(m => new FoundDrawing(Path.Combine(folder, m.Name), m, source)).OrderBy(d => d.Path, StringComparer.OrdinalIgnoreCase)
                        .Where(d => seen.Add(d.Path)).ToList();
                    yield return (source, new FoundFolder(folder, drawings, models), files);
                }
            }
        }
    }

    private static Dictionary<string, ModelFile> Newest(IEnumerable<string> files)
    {
        var result = new Dictionary<string, ModelFile>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in files)
        {
            var fileName = Path.GetFileName(file);
            if (CreoFiles.KindOf(fileName) is null) continue;
            var name = CreoFiles.StripVersion(fileName);
            var version = name.Length == fileName.Length ? 0 : int.TryParse(fileName.AsSpan(name.Length + 1), out var v) ? v : -1;
            if (version >= 0 && (!result.TryGetValue(name, out var known) || version > known.Version)) result[name] = new ModelFile(file, name, version);
        }
        return result;
    }
}
