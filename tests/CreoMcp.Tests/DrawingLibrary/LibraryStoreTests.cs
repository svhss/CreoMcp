using System.Text.Json;
using CreoMcp.Core.DrawingLibrary;
using CreoMcp.Core.Errors;
using CreoMcp.Library;
using Microsoft.Data.Sqlite;

namespace CreoMcp.Tests.DrawingLibrary;

public sealed class LibraryStoreTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("creomcp-lib-").FullName;
    private string Db => Path.Combine(_dir, "library", "drawings.db");

    // Also fails when a store keeps the file open.
    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static string Json(object? o) => JsonSerializer.Serialize(o);

    /// <summary>The "done when" of step 1: a fake drawing can be written, read and found.</summary>
    [Fact]
    public void ADrawingCanBeWrittenReadAndFound()
    {
        long id;
        using (var w = LibraryStore.OpenForWriting(Db)) id = w.SaveDone(Samples.Source(), Samples.PlateDrawing());

        using var r = LibraryStore.OpenForReading(Db);
        var d = r.Get(id)!;
        Assert.Equal((DrawingStatus.Done, LibraryStore.ExtractorVersion, null), (d.Status, d.ExtractorVersion, d.Error));
        Assert.Equal(Json(Samples.Source()), Json(d.Source));
        Assert.Equal(DateTimeKind.Utc, d.Source.ModifiedUtc.Kind);
        Assert.Equal(Json(Samples.PlateDrawing()), Json(d.Raw));
        Assert.Equal(Json(DrawingRules.Derive(Samples.PlateDrawing())), Json(d.Derived));

        var match = Assert.Single(r.FindSimilar(PartShape.Fingerprint(Samples.Plate(60, 42, 8, "new.prt"))));
        Assert.Equal((id, "plate.drw"), (match.Id, match.FileName));
        Assert.Contains("both plate", match.Reasons);
        Assert.Equal((1, 1), (r.CountByStatus()["done"], r.CountByShape()["plate"]));
    }

    [Fact]
    public void FindSimilar_BestFirstWithoutWeakMatchesOrThePartItself()
    {
        using var s = LibraryStore.OpenForWriting(Db);
        void Add(string name, RawPart part) => s.SaveDone(Samples.Source($@"C:\in\{name}.drw", name), Samples.PlateDrawing(name, part));
        Add("far", Samples.Plate(900, 60, 5, "far.prt") with { Holes = [] });
        Add("close", Samples.Plate(70, 45, 8, "close.prt"));
        Add("closest", Samples.Plate(57, 40, 8, "closest.prt"));
        Add("itself", Samples.Plate(file: "itself.prt"));
        Add("shaft", Samples.Shaft());

        var part = PartShape.Fingerprint(Samples.Plate());
        Assert.Equal(["closest.drw", "close.drw"], s.FindSimilar(part, excludeModel: "ITSELF.prt").Select(m => m.FileName));
        Assert.Equal(["itself.drw"], s.FindSimilar(part, limit: 1).Select(m => m.FileName));
        Assert.Empty(s.FindSimilar(part with { Shape = ShapeClass.Bracket }));
        Assert.Equal(ErrorCode.InvalidArgument, Assert.Throws<CreoException>(() => s.FindSimilar(part, limit: 0)).Error.Code);
    }

    [Fact]
    public void NeedsReading_OnlyNewChangedOrRetried()
    {
        using var s = LibraryStore.OpenForWriting(Db);
        Assert.True(s.NeedsReading(@"C:\in\plate.drw", "aa"));
        s.SaveDone(Samples.Source(), Samples.PlateDrawing());
        Assert.False(s.NeedsReading(@"c:\IN\plate.drw", "aa"));
        Assert.True(s.NeedsReading(@"C:\in\plate.drw", "bb"));

        foreach (var (status, always, retry) in new[]
        {
            (DrawingStatus.Failed, false, true), (DrawingStatus.Crashed, false, true),
            (DrawingStatus.SkippedAssembly, false, false), (DrawingStatus.SkippedMissingModel, true, true),
        })
        {
            s.SaveNotRead(Samples.Source(status), status, "why");
            Assert.Equal((always, retry), (s.NeedsReading(status, "aa"), s.NeedsReading(status, "aa", retryFailed: true)));
        }
    }

    [Fact]
    public void SaveNotRead_ReplacesAnEarlierReadingUnderTheSameId()
    {
        using var s = LibraryStore.OpenForWriting(Db);
        var id = s.SaveDone(Samples.Source(), Samples.PlateDrawing());
        Assert.Equal(id, s.SaveNotRead(Samples.Source(hash: "bb"), DrawingStatus.Failed, "XToolkitNotFound"));
        var d = s.Get(@"C:\in\plate.drw")!;
        Assert.Equal((DrawingStatus.Failed, "XToolkitNotFound", "bb"), (d.Status, d.Error, d.Source.Hash));
        Assert.Null(d.Raw);
        Assert.Null(d.Derived);
        Assert.Empty(s.FindSimilar(PartShape.Fingerprint(Samples.Plate())));
        Assert.Throws<ArgumentException>(() => s.SaveNotRead(Samples.Source(), DrawingStatus.Done, null));
    }

    [Fact]
    public void SetRemoved_TakesOutWhatIsInTheListAndNothingElse()
    {
        using var s = LibraryStore.OpenForWriting(Db);
        foreach (var name in new[] { "a", "b" }) s.SaveDone(Samples.Source($@"C:\in\{name}.drw", name), Samples.PlateDrawing(name, Samples.Plate(file: name + ".prt")));
        s.SaveNotRead(Samples.Source(@"C:\in\c.drw", "c"), DrawingStatus.Failed, "x");
        var part = PartShape.Fingerprint(Samples.Plate(file: "new.prt"));
        string[] Found() => s.FindSimilar(part).Select(m => m.Path).Order().ToArray();

        // One wrong line: nothing changes.
        Assert.Equal([@"C:\in\c.drw"], s.SetRemoved([@"C:\in\a.drw", @"C:\in\c.drw"]).Unknown);
        Assert.Equal(2, Found().Length);

        Assert.Equal((1, 0), (s.SetRemoved([@"c:\IN\a.drw"]) is var (gone, back, _) ? (gone, back) : default));
        Assert.Equal([@"C:\in\b.drw"], Found());
        Assert.Equal(1, s.CountByShape()["plate"]);
        // Not read again, also not when the file changes.
        Assert.False(s.NeedsReading(@"C:\in\a.drw", "another hash", retryFailed: true));

        Assert.Equal((1, 1), (s.SetRemoved([@"C:\in\b.drw"]) is var (gone2, back2, _) ? (gone2, back2) : default));
        Assert.Equal([@"C:\in\a.drw"], Found());
        Assert.NotNull(s.Get(@"C:\in\b.drw")!.Raw);
    }

    [Fact]
    public void DeriveAgain_RunsNewRulesOnTheStoredFacts()
    {
        using (var s = LibraryStore.OpenForWriting(Db)) s.SaveDone(Samples.Source(), Samples.PlateDrawing());
        Sql("UPDATE derived SET rules_version = 0, shape = 'old', data = '{}'");
        using var w = LibraryStore.OpenForWriting(Db);
        Assert.Equal(1, w.DeriveAgain());
        Assert.Equal(1, w.CountByShape()["plate"]);
        Assert.Equal(3, w.Get(1)!.Derived!.Dimensions.Count);
        Assert.Equal((0, 1), (w.DeriveAgain(), w.DeriveAgain(all: true)));
    }

    [Fact]
    public void OpenForReading_SaysWhatIsWrong()
    {
        CreoError Open() => Assert.Throws<CreoException>(() => LibraryStore.OpenForReading(Db)).Error;
        Assert.Equal(ErrorCode.LibraryNotAvailable, Open().Code);
        Assert.False(File.Exists(Db));

        LibraryStore.OpenForWriting(Db).Dispose();
        Sql("PRAGMA user_version = 99");
        Assert.Contains("version 99", Open().Message);
        Assert.Throws<CreoException>(() => LibraryStore.OpenForWriting(Db));

        File.WriteAllText(Db, new string('x', 5000));
        Assert.Equal(ErrorCode.LibraryNotAvailable, Open().Code);
        Assert.Equal(ErrorCode.LibraryNotAvailable, Assert.Throws<CreoException>(() => LibraryStore.OpenForWriting(Db)).Error.Code);
    }

    [Fact]
    public void OpenForReading_CannotWrite()
    {
        LibraryStore.OpenForWriting(Db).Dispose();
        using var r = LibraryStore.OpenForReading(Db);
        Assert.Throws<SqliteException>(() => r.SaveNotRead(Samples.Source(), DrawingStatus.Failed, "x"));
    }

    [Fact]
    public void Library_DoesNotNeedTheVbApi() =>
        Assert.DoesNotContain(typeof(LibraryStore).Assembly.GetReferencedAssemblies(), a => a.Name is "CreoMcp.VbApi" or "Interop.pfcls");

    private void Sql(string sql)
    {
        using var c = new SqliteConnection($"Data Source={Db};Pooling=False");
        c.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }
}
