using CreoMcp.Core;
using CreoMcp.Core.Dto;
using CreoMcp.Core.DrawingLibrary;
using CreoMcp.Core.Errors;
using CreoMcp.Indexer;
using CreoMcp.Library;
using CreoMcp.Tests.DrawingLibrary;

namespace CreoMcp.Tests.Indexer;

public sealed class IndexRunTests : IDisposable
{
    private readonly SourceDir _d = new();
    private readonly LibraryStore _store;
    private readonly FakeReader _creo;
    private readonly List<string> _lines = [];

    public IndexRunTests()
    {
        Directory.CreateDirectory(_d.In);
        _store = LibraryStore.OpenForWriting(_d.Db);
        _creo = new FakeReader(_d.Work);
    }

    public void Dispose()
    {
        _store.Dispose();
        _d.Dispose();
    }

    private Task<RunResult> Run(int? limit = null, bool retry = false, CancellationToken stop = default) =>
        new IndexRun(_d.Config(), _store, _creo, _d.Work, _lines.Add).RunAsync(
            new RunOptions { Limit = limit, RetryFailed = retry, BusyWait = TimeSpan.FromSeconds(5), BusyPoll = TimeSpan.FromMilliseconds(5) }, stop);

    private StoredDrawing? Stored(string name) => _store.Get(Path.Combine(_d.In, name + ".drw"));

    [Fact]
    public async Task ReadsCopiesAndLeavesTheSourcesAlone()
    {
        _d.AddDrawing("a", 2); _d.AddDrawing("b");
        File.SetAttributes(Path.Combine(_d.In, "a.prt.1"), FileAttributes.ReadOnly);
        var before = Snapshot();
        Assert.Equal(new RunResult(2, 0, 0, 0, null), await Run());
        Assert.Equal(before, Snapshot());
        File.SetAttributes(Path.Combine(_d.In, "a.prt.1"), FileAttributes.Normal);

        Assert.All(_creo.Opened, p => Assert.StartsWith("_index/run-", p));
        Assert.Equal((DrawingStatus.Done, 2, "good"), (Stored("a")!.Status, Stored("a")!.Source.Version, Stored("a")!.Source.Quality));
        Assert.NotNull(Stored("a")!.Derived);
        // The copies are gone, also the read-only one.
        Assert.Empty(Directory.GetFileSystemEntries(Path.Combine(_d.Work, "_index")));

        Assert.Equal(new RunResult(0, 0, 0, 2, null), await Run());
        Assert.Equal(2, _creo.Opened.Count);

        List<(string, DateTime, string)> Snapshot() => Directory.GetFiles(_d.In).Order().Select(f => (f, File.GetLastWriteTimeUtc(f), Convert.ToHexString(File.ReadAllBytes(f)))).ToList();
    }

    [Fact]
    public async Task SkipsWithoutCreoWhatWouldBlockIt()
    {
        _d.Add("lost.drw", SourceDir.Drawing(SourceDir.Part("elsewhere")));
        _d.Add("frame.drw", SourceDir.Drawing(@"???default\?frame?1??.ASM"));
        // A part first, and an assembly in another view.
        _d.Add("both.drw", SourceDir.Drawing(SourceDir.Part("both"), @"???default\?unit?1??.ASM"));
        _d.Add("both.prt");
        _d.Add("odd.drw");
        Assert.Equal(new RunResult(0, 0, 4, 0, null), await Run());
        Assert.Empty(_creo.Opened);
        Assert.Equal((DrawingStatus.SkippedMissingModel, "elsewhere.prt is not beside the drawing."), (Stored("lost")!.Status, Stored("lost")!.Error));
        Assert.Equal(DrawingStatus.SkippedAssembly, Stored("frame")!.Status);
        Assert.Equal(DrawingStatus.SkippedAssembly, Stored("both")!.Status);
        Assert.Equal(DrawingStatus.SkippedMissingModel, Stored("odd")!.Status);

        // The part is there now.
        _d.Add("elsewhere.prt");
        Assert.Equal(new RunResult(1, 0, 1, 2, null), await Run());
    }

    [Fact]
    public async Task SkipsPartsOverTheSizeLimit()
    {
        _d.AddDrawing("a"); _d.AddDrawing("engine");
        _d.Add("engine.prt.1", new byte[21 * 1024 * 1024]);
        Assert.Equal(new RunResult(1, 0, 1, 0, null), await Run());
        Assert.Equal((DrawingStatus.SkippedLargeModel, "engine.prt has 21 MB, the limit is 20 MB (maxPartMb)."), (Stored("engine")!.Status, Stored("engine")!.Error));
    }

    [Fact]
    public async Task AnErrorInOneDrawingDoesNotStopTheRun()
    {
        foreach (var n in new[] { "a", "b", "c" }) _d.AddDrawing(n);
        _creo.OnRead["b"] = () => throw new CreoException(ErrorCode.NotSupportedByBackend, "b.prt has the length unit inch.");
        Assert.Equal(new RunResult(2, 1, 0, 0, null), await Run());
        Assert.Equal((DrawingStatus.Failed, "NOT_SUPPORTED_BY_BACKEND: b.prt has the length unit inch."), (Stored("b")!.Status, Stored("b")!.Error));

        _creo.OnRead.Clear();
        Assert.Equal(new RunResult(0, 0, 0, 3, null), await Run());
        Assert.Equal(new RunResult(1, 0, 0, 2, null), await Run(retry: true));
        Assert.Equal(DrawingStatus.Done, Stored("b")!.Status);
    }

    [Fact]
    public async Task LimitCountsWhatCreoGetsAndTheNextRunGoesOn()
    {
        _d.Add("0.drw", SourceDir.Drawing(@"???default\?frame?1??.ASM"));
        foreach (var n in new[] { "a", "b", "c" }) _d.AddDrawing(n);
        Assert.Equal(new RunResult(2, 0, 1, 0, null), await Run(limit: 2));
        Assert.Equal(new RunResult(1, 0, 0, 3, null), await Run(limit: 2));
    }

    [Fact]
    public async Task AKnownFileIsNotOpenedAgainToCompareIt()
    {
        _d.AddDrawing("a");
        await Run();
        // Locked: reading it would fail.
        using (new FileStream(Path.Combine(_d.In, "a.drw.1"), FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.Equal(new RunResult(0, 0, 0, 1, null), await Run());
        // Another time with the same content: compared by content, and still not read with Creo.
        File.SetLastWriteTimeUtc(Path.Combine(_d.In, "a.drw.1"), new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        Assert.Equal(new RunResult(0, 0, 0, 1, null), await Run());
        Assert.Single(_creo.Opened);
    }

    [Fact]
    public async Task ANewVersionIsReadAgainInTheSameEntry()
    {
        _d.AddDrawing("a");
        await Run();
        var id = Stored("a")!.Id;
        _d.AddDrawing("a", 2);
        Assert.Equal(new RunResult(1, 0, 0, 0, null), await Run());
        Assert.Equal((id, 2), (Stored("a")!.Id, Stored("a")!.Source.Version));
        Assert.Equal(1, _store.CountByStatus().Values.Sum());
    }

    [Fact]
    public async Task WhenCreoCrashesTheRunStopsAndTheNextOneGoesOnAfterThatDrawing()
    {
        foreach (var n in new[] { "a", "b", "c" }) _d.AddDrawing(n);
        _creo.OnRead["b"] = () => { _creo.Connected = false; throw new CreoException(ErrorCode.NotConnected, "The connection to Creo was lost."); };
        var r = await Run();
        Assert.Equal((1, 1), (r.Done, r.Failed));
        Assert.Contains("crashed", r.StoppedBecause);
        Assert.Equal(DrawingStatus.Crashed, Stored("b")!.Status);
        Assert.Null(Stored("c"));

        Assert.Contains("not connected", (await Run()).StoppedBecause);
        _creo.Restart();
        Assert.Equal(new RunResult(1, 0, 0, 2, null), await Run());
        Assert.Equal(DrawingStatus.Done, Stored("c")!.Status);
    }

    [Fact]
    public async Task WhenTheProgramIsKilledTheDrawingIsKnownAndOldCopiesGo()
    {
        foreach (var n in new[] { "a", "b" }) _d.AddDrawing(n);
        // An exception that no code expects ends the run as a kill would.
        _creo.OnRead["a"] = () => { Assert.Equal(DrawingStatus.Crashed, Stored("a")!.Status); throw new InvalidOperationException("killed"); };
        await Assert.ThrowsAsync<InvalidOperationException>(() => Run());
        Directory.CreateDirectory(Path.Combine(_d.Work, "_index", "run-20260101-000000", "1"));

        _creo.Restart();
        Assert.Equal(new RunResult(1, 0, 0, 1, null), await Run());
        Assert.Equal(DrawingStatus.Crashed, Stored("a")!.Status);
        Assert.Empty(Directory.GetFileSystemEntries(Path.Combine(_d.Work, "_index")));
    }

    [Fact]
    public async Task ATimeoutStopsTheRunOnlyWhenCreoStaysBusy()
    {
        foreach (var n in new[] { "a", "b", "c" }) _d.AddDrawing(n);
        _creo.OnRead["a"] = () => { _creo.BusyPolls = 3; throw new CreoException(ErrorCode.Timeout, "read_drawing did not finish."); };
        _creo.OnRead["b"] = () => { _creo.BusyPolls = int.MaxValue; throw new CreoException(ErrorCode.Timeout, "read_drawing did not finish."); };
        var r = await Run();
        Assert.Equal((0, 2), (r.Done, r.Failed));
        Assert.Contains("b.drw", r.StoppedBecause);
        Assert.Equal((DrawingStatus.Failed, DrawingStatus.Failed), (Stored("a")!.Status, Stored("b")!.Status));
        Assert.Null(Stored("c"));
    }

    [Fact]
    public async Task NeverStartsWithModelsInSession()
    {
        _d.AddDrawing("a"); _d.AddDrawing("b");
        _creo.Models = 1;
        Assert.Contains("open in Creo", (await Run()).StoppedBecause);
        Assert.Empty(_creo.Opened);
        Assert.Null(Stored("a"));

        // Somebody opens a model during the run: the next drawing must not be stored as failed.
        _creo.Models = 0;
        _creo.AfterClose = () => _creo.Models = 1;
        var r = await Run();
        Assert.Equal(1, r.Done);
        Assert.Contains("open in Creo", r.StoppedBecause);
        Assert.Null(Stored("b"));
    }

    [Fact]
    public async Task StopsWhenTheSessionCannotBeCleaned()
    {
        _d.AddDrawing("a"); _d.AddDrawing("b");
        _creo.AfterClose = () => throw new CreoException(ErrorCode.CreoError, "these models are still in the session: x.prt.");
        var r = await Run();
        Assert.Contains("x.prt", r.StoppedBecause);
        Assert.Equal(DrawingStatus.Done, Stored("a")!.Status);
        Assert.Null(Stored("b"));
    }

    [Fact]
    public async Task TheUserCanStopAfterTheCurrentDrawing()
    {
        _d.AddDrawing("a"); _d.AddDrawing("b");
        using var stop = new CancellationTokenSource();
        _creo.OnRead["a"] = stop.Cancel;
        var r = await Run(stop: stop.Token);
        Assert.Equal((1, "Stopped by the user."), (r.Done, r.StoppedBecause));
        Assert.Equal(new RunResult(1, 0, 0, 1, null), await Run());
    }

    [Fact]
    public async Task ASecondRunAtTheSameTimeIsRefused()
    {
        _d.AddDrawing("a");
        _creo.OnRead["a"] = () => Assert.Throws<UserException>(() => new Staging(_d.Work));
        Assert.Equal(1, (await Run()).Done);
    }

    [Fact]
    public async Task ReportsNameTheProblems()
    {
        _d.AddDrawing("a"); _d.AddDrawing("b"); _d.Add("only.pdf");
        _d.Add("lost.drw", SourceDir.Drawing(SourceDir.Part("elsewhere")));
        var scan = Reports.Scan(_d.Config(), null).ToList();
        Assert.Contains(scan, l => l.EndsWith("2 to read"));
        Assert.Contains(scan, l => l.Contains("elsewhere.prt is not beside"));

        _creo.OnRead["b"] = () => throw new CreoException(ErrorCode.CreoError, "read_drawing: Creo reported XToolkitGeneralError.");
        await Run();
        Assert.Contains(Reports.Scan(_d.Config(), _store), l => l.EndsWith("0 to read"));
        var report = Reports.Report(_d.Config(), _store).ToList();
        Assert.Contains(report, l => l.EndsWith("1 done"));
        Assert.Contains(report, l => l.EndsWith("1 plate"));
        Assert.Contains(report, l => l.EndsWith("1 failed CREO_ERROR"));
        Assert.Contains(report, l => l.EndsWith("PDF files without a drawing file: 1"));
    }

    [Fact]
    public async Task NewTagsAreStoredWithoutReadingAgain()
    {
        _d.AddDrawing("a");
        await Run();
        var config = _d.Config() with { Sources = [new SourceFolder { Root = _d.In, Tags = ["new"], Quality = null }] };
        await new IndexRun(config, _store, _creo, _d.Work, _lines.Add).RunAsync(new RunOptions(), default);
        Assert.Single(_creo.Opened);
        Assert.Equal(["new"], Stored("a")!.Source.Tags);
        Assert.Null(Stored("a")!.Source.Quality);
    }

    /// <summary>Creo as the run sees it. It refuses what the real reader refuses.</summary>
    private sealed class FakeReader(string work) : IDrawingReader
    {
        private string? _open;
        public Dictionary<string, Action> OnRead { get; } = [];
        public Action? AfterClose { get; set; }
        public List<string> Opened { get; } = [];
        public bool Connected { get; set; } = true;
        public int Models { get; set; }
        public int BusyPolls { get; set; }

        public void Restart()
        {
            (Connected, Models, BusyPolls, _open) = (true, 0, 0, null);
            OnRead.Clear();
        }

        public Task<CreoStatus> GetStatusAsync(CancellationToken ct)
        {
            var busy = BusyPolls > 0;
            if (busy) BusyPolls--;
            return Task.FromResult(new CreoStatus { Backend = "fake", WorkFolder = work, Connected = Connected, Busy = busy, OpenModelCount = Models });
        }

        public Task OpenDrawingAsync(string path, CancellationToken ct)
        {
            Assert.Equal(0, Models);
            var full = Path.Combine(work, path);
            var name = Path.GetFileNameWithoutExtension(path);
            Assert.NotNull(CreoMcp.Core.Paths.CreoFiles.FindLatest(Path.GetDirectoryName(full)!, name + ".drw"));
            Assert.NotNull(CreoMcp.Core.Paths.CreoFiles.FindLatest(Path.GetDirectoryName(full)!, name + ".prt") ?? CreoMcp.Core.Paths.CreoFiles.FindLatest(Path.GetDirectoryName(full)!, "elsewhere.prt"));
            Opened.Add(path);
            (_open, Models) = (name, 2);
            return Task.CompletedTask;
        }

        public Task<RawDrawing> ReadDrawingAsync(DrawingReadOptions options, CancellationToken ct)
        {
            if (OnRead.TryGetValue(_open!, out var action)) action();
            return Task.FromResult(Samples.PlateDrawing(_open!));
        }

        public Task CloseDrawingAsync(CancellationToken ct)
        {
            (_open, Models) = (null, 0);
            AfterClose?.Invoke();
            return Task.CompletedTask;
        }
    }
}
