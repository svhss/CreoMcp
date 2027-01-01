using System.Diagnostics;
using System.Security.Cryptography;
using CreoMcp.Core;
using CreoMcp.Core.Dto;
using CreoMcp.Core.DrawingLibrary;
using CreoMcp.Core.Errors;
using CreoMcp.Library;

namespace CreoMcp.Indexer;

public sealed record RunOptions
{
    /// <summary>Stop after this many drawings were given to Creo.</summary>
    public int? Limit { get; init; }
    public bool RetryFailed { get; init; }
    /// <summary>How long to wait after a timeout for Creo to get free again.</summary>
    public TimeSpan BusyWait { get; init; } = TimeSpan.FromMinutes(2);
    public TimeSpan BusyPoll { get; init; } = TimeSpan.FromSeconds(2);
}

/// <param name="StoppedBecause">Null when all drawings were handled or the limit was reached.</param>
public sealed record RunResult(int Done, int Failed, int Skipped, int Unchanged, string? StoppedBecause);

/// <summary>
/// Reads the drawings of the source folders into the library. An error in one
/// drawing is stored and the run goes on; it stops only when Creo is gone, does not answer, or is not empty.
/// </summary>
public sealed class IndexRun(IndexConfig config, LibraryStore store, IDrawingReader reader, string workFolder, Action<string> print)
{
    private sealed class StopException(string reason) : Exception(reason);

    private int _done, _failed, _skipped, _unchanged;

    public async Task<RunResult> RunAsync(RunOptions options, CancellationToken stop)
    {
        var folders = SourceScan.FoldersOf(config);
        string? reason = null;
        try
        {
            await CheckSessionAsync();
            using var staging = new Staging(workFolder);
            await RunFoldersAsync(folders, staging, options, stop);
        }
        catch (StopException ex)
        {
            reason = ex.Message;
        }
        return new RunResult(_done, _failed, _skipped, _unchanged, reason);
    }

    private async Task RunFoldersAsync(IEnumerable<FoundFolder> folders, Staging staging, RunOptions options, CancellationToken stop)
    {
        int number = 0, read = 0;
        foreach (var folder in Listed(folders))
        {
            number++;
            string? copies = null;
            foreach (var drawing in folder.Drawings)
            {
                if (stop.IsCancellationRequested) throw new StopException("Stopped by the user.");
                DrawingSource source;
                (string Status, string Why)? skip;
                try
                {
                    // Without reading the file: over a network that is most of the time of a run that goes on where the last one stopped.
                    var info = new FileInfo(drawing.File.FullPath);
                    if (info.Exists && store.IsKnown(drawing.Path, drawing.File.Version, info.Length, info.LastWriteTimeUtc, options.RetryFailed))
                    {
                        store.UpdateLabels(drawing.Path, drawing.Source.Tags, drawing.Source.Quality);
                        _unchanged++;
                        continue;
                    }
                    (source, var models) = Look(drawing);
                    skip = SkipReason(folder, models, config.MaxPartMb);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Without its content there is no hash to store it with: the next run looks at it again.
                    Tell(drawing, "not readable: " + ex.Message);
                    _failed++;
                    continue;
                }
                if (!store.NeedsReading(source.Path, source.Hash, options.RetryFailed))
                {
                    store.UpdateLabels(source.Path, source.Tags, source.Quality);
                    _unchanged++;
                    continue;
                }
                if (skip is var (status, why))
                {
                    store.SaveNotRead(source, status, why);
                    _skipped++;
                    Tell(drawing, $"{status}: {why}");
                    continue;
                }
                if (read >= options.Limit) return;
                read++;

                try
                {
                    copies ??= staging.Copy(folder, number);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    throw new StopException($"The models of {folder.Path} could not be copied: {ex.Message}");
                }
                if (Hash(File.ReadAllBytes(staging.FullPath(copies, drawing.File))) != source.Hash)
                {
                    Tell(drawing, "changed while it was copied; the next run reads it");
                    _failed++;
                    continue;
                }
                await ReadAsync(drawing, source, $"{copies}/{drawing.File.Name}", options);
            }
        }
    }

    /// <summary>The source is listed while the run goes on, so it can get lost in the middle (network, USB).</summary>
    private static IEnumerable<FoundFolder> Listed(IEnumerable<FoundFolder> folders)
    {
        using var e = folders.GetEnumerator();
        while (true)
        {
            try
            {
                if (!e.MoveNext()) yield break;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new StopException($"The source folders cannot be read any more: {ex.Message}");
            }
            yield return e.Current;
        }
    }

    private async Task ReadAsync(FoundDrawing drawing, DrawingSource source, string copy, RunOptions options)
    {
        await CheckSessionAsync();
        // Stored first: when Creo or this program dies, the next run knows which drawing it was and does not try it again.
        store.SaveNotRead(source, DrawingStatus.Crashed, "The run ended while Creo had this drawing.");
        var watch = Stopwatch.StartNew();
        RawDrawing? raw = null;
        CreoError? error = null;
        try
        {
            await reader.OpenDrawingAsync(copy, CancellationToken.None);
            raw = await reader.ReadDrawingAsync(new DrawingReadOptions(config.TitleBlockValueFields), CancellationToken.None);
        }
        catch (CreoException ex)
        {
            error = ex.Error;
        }
        if (raw is not null)
        {
            store.SaveDone(source, raw);
            _done++;
            Tell(drawing, $"done in {watch.Elapsed.TotalSeconds:0} s" + (raw.Warnings.Count > 0 ? $", {raw.Warnings.Count} warning(s)" : ""));
        }
        else
        {
            var status = await StatusAfterErrorAsync(options);
            if (!status.Connected)
            {
                _failed++;
                store.SaveNotRead(source, DrawingStatus.Crashed, $"Creo closed while it had this drawing ({error!.Message})");
                throw new StopException($"Creo closed or crashed at {drawing.Path}. Start Creo and run again: the run goes on with the next drawing.");
            }
            _failed++;
            store.SaveNotRead(source, DrawingStatus.Failed, $"{CodeName(error!.Code)}: {error.Message}");
            Tell(drawing, "failed: " + error.Message);
            if (status.Busy) throw new StopException($"Creo does not answer since {drawing.Path}. Look for a dialog in the Creo window and close it, then run again.");
        }
        await CloseAsync(drawing);
    }

    private async Task CloseAsync(FoundDrawing drawing)
    {
        try
        {
            await reader.CloseDrawingAsync(CancellationToken.None);
        }
        catch (CreoException ex)
        {
            // The next drawing would find the wrong models in session.
            throw new StopException($"Creo could not be cleaned after {drawing.Path}: {ex.Error.Message} {ex.Error.Hint}");
        }
    }

    /// <summary>The cleaning after a drawing also removes models without a window, so nothing of the user may be in session.</summary>
    private async Task CheckSessionAsync()
    {
        CreoStatus s;
        try
        {
            s = await reader.GetStatusAsync(CancellationToken.None);
        }
        catch (CreoException ex)
        {
            throw new StopException(ex.Error.Message);
        }
        if (!s.Connected) throw new StopException($"Creo is not connected. {s.Hint}");
        if (s.Busy) throw new StopException($"Creo is busy. {s.Hint}");
        if (s.OpenModelCount is not 0) throw new StopException($"{s.OpenModelCount} model(s) are open in Creo. Save and close them, then use File > Manage Session > Erase Not Displayed. If the last run was killed, they are its copies: close them without saving.");
    }

    private async Task<CreoStatus> StatusAfterErrorAsync(RunOptions options)
    {
        var watch = Stopwatch.StartNew();
        while (true)
        {
            CreoStatus s;
            try
            {
                s = await reader.GetStatusAsync(CancellationToken.None);
            }
            catch (CreoException ex) when (ex.Error.Code is ErrorCode.Timeout or ErrorCode.Busy)
            {
                s = new CreoStatus { Backend = "", WorkFolder = workFolder, Connected = true, Busy = true };
            }
            catch (CreoException)
            {
                s = new CreoStatus { Backend = "", WorkFolder = workFolder, Connected = false };
            }
            if (!s.Busy || watch.Elapsed >= options.BusyWait) return s;
            await Task.Delay(options.BusyPoll);
        }
    }

    /// <summary>Reads the drawing file (not with Creo): its hash and the models it shows.</summary>
    public static (DrawingSource Source, IReadOnlyList<string>? Models) Look(FoundDrawing d)
    {
        var info = new FileInfo(d.File.FullPath);
        var bytes = File.ReadAllBytes(d.File.FullPath);
        return (new DrawingSource
        {
            Path = d.Path, Version = d.File.Version, SizeBytes = bytes.Length, ModifiedUtc = info.LastWriteTimeUtc, Hash = Hash(bytes),
            Tags = d.Source.Tags, Quality = d.Source.Quality,
        }, ShownModels.Read(bytes));
    }

    /// <summary>Why Creo must not open the drawing, or null.</summary>
    public static (string Status, string Why)? SkipReason(FoundFolder folder, IReadOnlyList<string>? models, int maxPartMb)
    {
        if (models is null) return (DrawingStatus.SkippedMissingModel, "The file does not say which model it shows.");
        if (models.FirstOrDefault(m => m.EndsWith(".asm")) is { } asm) return (DrawingStatus.SkippedAssembly, $"It shows {asm}.");
        var missing = models.Where(m => !folder.Models.ContainsKey(m)).ToList();
        if (missing.Count > 0) return (DrawingStatus.SkippedMissingModel, $"{string.Join(", ", missing)} is not beside the drawing.");
        foreach (var m in models)
        {
            var mb = new FileInfo(folder.Models[m].FullPath).Length / (1024.0 * 1024);
            if (mb > maxPartMb) return (DrawingStatus.SkippedLargeModel, FormattableString.Invariant($"{m} has {mb:0} MB, the limit is {maxPartMb} MB (maxPartMb)."));
        }
        return null;
    }

    private static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
    private static string CodeName(ErrorCode code) => System.Text.Json.JsonSerializer.Serialize(code).Trim('"');
    private void Tell(FoundDrawing d, string what) => print($"{d.File.Name}: {what}");
}
