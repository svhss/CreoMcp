using CreoMcp.Core.DrawingLibrary;
using CreoMcp.Library;

namespace CreoMcp.Indexer;

/// <summary>The texts of "scan" and "report".</summary>
public static class Reports
{
    /// <param name="store">Null when there is no database yet.</param>
    public static IEnumerable<string> Scan(IndexConfig config, LibraryStore? store)
    {
        var scan = SourceScan.Of(config);
        int toRead = 0, unchanged = 0, assembly = 0, large = 0;
        var missing = new List<string>();
        var bad = new List<string>();
        foreach (var folder in scan.Folders)
        {
            foreach (var d in folder.Drawings)
            {
                try
                {
                    var (source, models) = IndexRun.Look(d);
                    var skip = IndexRun.SkipReason(folder, models, config.MaxPartMb);
                    if (skip?.Status == DrawingStatus.SkippedAssembly) assembly++;
                    else if (skip?.Status == DrawingStatus.SkippedLargeModel) large++;
                    else if (skip is not null) missing.Add($"{d.Path}: {skip.Value.Why}");
                    else if (store is null || store.NeedsReading(source.Path, source.Hash)) toRead++;
                    else unchanged++;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    bad.Add($"{d.Path}: {ex.Message}");
                }
            }
        }
        yield return $"{scan.DrawingCount} drawings in {scan.Folders.Count} folder(s)";
        yield return $"  {toRead,5} to read";
        yield return $"  {unchanged,5} handled before and not changed (failed ones: run --retry-failed)";
        yield return $"  {assembly,5} of an assembly (will be skipped)";
        yield return $"  {large,5} of a part over {config.MaxPartMb} MB (will be skipped)";
        yield return $"  {missing.Count,5} without their part (will be skipped)";
        foreach (var m in missing) yield return "        " + m;
        if (bad.Count > 0) yield return $"  {bad.Count,5} not readable";
        foreach (var b in bad) yield return "        " + b;
        yield return $"{scan.PdfWithoutDrawing.Count} PDF files without a drawing file (not read)";
    }

    public static IEnumerable<string> Report(IndexConfig config, LibraryStore store)
    {
        var status = store.CountByStatus();
        yield return $"Drawings in the library: {status.Values.Sum()}";
        foreach (var (name, count) in status.OrderByDescending(s => s.Value)) yield return $"  {count,5} {name}";
        yield return "Read drawings by shape of the part:";
        foreach (var (name, count) in store.CountByShape().OrderByDescending(s => s.Value)) yield return $"  {count,5} {name}";
        var problems = store.NotRead().Where(p => p.Status is DrawingStatus.Failed or DrawingStatus.Crashed or DrawingStatus.SkippedMissingModel).ToList();
        if (problems.Count > 0)
        {
            yield return "Not read, by reason:";
            // "CREO_ERROR: read_drawing: ..." - the code is the reason, the rest names the drawing's own details.
            foreach (var g in problems.GroupBy(p => p.Status == DrawingStatus.Failed ? $"{p.Status} {p.Reason?.Split(':')[0]}" : p.Status).OrderByDescending(g => g.Count()))
            {
                yield return $"  {g.Count(),5} {g.Key}";
                foreach (var p in g) yield return $"        {p.Path}: {p.Reason}";
            }
        }
        yield return $"PDF files without a drawing file: {SourceScan.Of(config).PdfWithoutDrawing.Count}";
    }
}
