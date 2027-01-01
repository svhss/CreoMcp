using System.Text;
using CreoMcp.Indexer;

namespace CreoMcp.Tests.Indexer;

/// <summary>Source folders with files that only look like Creo files.</summary>
internal sealed class SourceDir : IDisposable
{
    public string Root { get; } = Directory.CreateTempSubdirectory("creomcp-index-").FullName;
    public string In => Path.Combine(Root, "in");
    public string Work => Path.Combine(Root, "work");
    public string Db => Path.Combine(Root, "library", "drawings.db");

    public IndexConfig Config(params string[] exclude) =>
        new() { Database = Db, Sources = [new SourceFolder { Root = In, Tags = ["t"], Quality = "good" }], Exclude = exclude };

    /// <summary>The start of the record as Creo 12.4 writes it (bytes of a real drawing, other names).</summary>
    public static byte[] Drawing(params string[] entries) =>
        [.. "#UGC:2 DRAWING\n\u00e0"u8, .. "\nmodel_names\0"u8, 0xF8, (byte)entries.Length, .. entries.SelectMany(e => Encoding.Latin1.GetBytes(e + "\0")), 0xF1, .. "#\n#Dwg_Objects\n"u8];

    public static string Part(string name) => $@"???default\?{name}?2??.PRT";

    public void Add(string file, byte[]? content = null)
    {
        var path = Path.Combine(In, file);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, content ?? Encoding.UTF8.GetBytes(file));
    }

    /// <summary>name.drw.1 and the part it shows.</summary>
    public void AddDrawing(string name, int version = 1)
    {
        Add($"{name}.drw.{version}", [.. Drawing(Part(name)), (byte)version]);
        Add($"{name}.prt.1");
    }

    public void Dispose() => Directory.Delete(Root, recursive: true);
}

public sealed class SourceTests : IDisposable
{
    private readonly SourceDir _d = new();
    public void Dispose() => _d.Dispose();

    [Fact]
    public void ShownModels_PartsAssembliesAndFamilyTableInstances()
    {
        Assert.Equal(["bracket.prt"], ShownModels.Read(SourceDir.Drawing(SourceDir.Part("bracket"))));
        Assert.Equal(["frame.asm", "screw.prt"], ShownModels.Read(SourceDir.Drawing(@"???default\?frame?1??.ASM", @"???default\?screw-m6?2??<???default\?screw?2???>?.PRT")));
    }

    [Fact]
    public void ShownModels_FilesOfOlderCreoVersions()
    {
        Assert.Equal(["bracket-01.prt"], ShownModels.Read(SourceDir.Drawing("BRACKET-01.PRT")));
        Assert.Equal(["frame.asm", "screw.prt"], ShownModels.Read(SourceDir.Drawing("FRAME.ASM", "SCREW_FLAT1<SCREW>.PRT")));
        // An instance of an instance: the file is the last one's.
        Assert.Equal(["screw.prt"], ShownModels.Read(SourceDir.Drawing("A<B<SCREW>>.PRT")));
        Assert.Null(ShownModels.Read(SourceDir.Drawing("<>.PRT")));
    }

    [Fact]
    public void ShownModels_NullWhenNotUnderstood()
    {
        Assert.Null(ShownModels.Read("no such record"u8));
        Assert.Null(ShownModels.Read(SourceDir.Drawing()));
        Assert.Null(ShownModels.Read(SourceDir.Drawing("something else")));
        Assert.Null(ShownModels.Read(SourceDir.Drawing(SourceDir.Part("a"), "b.xyz")));
        // Cut off in the middle of the record.
        Assert.Null(ShownModels.Read(SourceDir.Drawing(SourceDir.Part("bracket")).AsSpan(0, 45)));
    }

    [Fact]
    public void Scan_NewestVersionsPerFolder()
    {
        _d.Add("a.drw.2"); _d.Add("a.drw.10"); _d.Add("a.drw"); _d.Add("a.prt.3"); _d.Add("readme.txt");
        _d.Add(@"sub\b.drw"); _d.Add(@"parts only\c.prt");
        var scan = SourceScan.Of(_d.Config());
        Assert.Equal(2, scan.DrawingCount);
        var a = scan.Folders[0].Drawings.Single();
        Assert.Equal((Path.Combine(_d.In, "a.drw"), 10, Path.Combine(_d.In, "a.drw.10")), (a.Path, a.File.Version, a.File.FullPath));
        Assert.Equal(["a.drw", "a.prt"], scan.Folders[0].Models.Keys.Order());
    }

    [Fact]
    public void Scan_LeavesOutExcludedPathsAndCountsPdfsWithoutADrawing()
    {
        _d.Add("a.drw"); _d.Add(@"Old\b.drw"); _d.Add(@"Customer X\c.drw"); _d.Add(@"pdf\A.PDF"); _d.Add(@"pdf\only.pdf"); _d.Add(@"old\gone.pdf");
        var scan = SourceScan.Of(_d.Config(@"*\old\*", "*customer x*"));
        Assert.Equal(["a.drw"], scan.Folders.SelectMany(f => f.Drawings).Select(d => d.File.Name));
        Assert.Equal(["only.pdf"], scan.PdfWithoutDrawing.Select(Path.GetFileName));
    }

    [Fact]
    public void Scan_OverlappingSourcesGiveADrawingOnce()
    {
        _d.Add(@"sub\a.drw");
        var config = _d.Config() with { Sources = [new SourceFolder { Root = _d.In }, new SourceFolder { Root = Path.Combine(_d.In, "sub") }] };
        Assert.Equal(1, SourceScan.Of(config).DrawingCount);
    }

    [Fact]
    public void FoldersOf_FindsAFolderWhenItIsAskedFor()
    {
        _d.Add(@"a\1.drw"); _d.Add(@"b\2.drw");
        using var folders = SourceScan.FoldersOf(_d.Config()).GetEnumerator();
        Assert.True(folders.MoveNext());
        Assert.Equal("1.drw", folders.Current.Drawings.Single().File.Name);
        // Not listed yet, so it is still found.
        _d.Add(@"b\3.drw");
        Assert.True(folders.MoveNext());
        Assert.Equal(["2.drw", "3.drw"], folders.Current.Drawings.Select(d => d.File.Name));
        Assert.False(folders.MoveNext());
    }

    [Fact]
    public void Scan_AMissingSourceFolderIsAnError() => Assert.Throws<UserException>(() => SourceScan.Of(_d.Config()));

    [Fact]
    public void Config_TheExampleIsValidAndMistakesAreRefused()
    {
        var example = IndexConfig.Load(Path.Combine(Integration.CreoHost.RepoRoot, "library-config.example.json"));
        Assert.True(example.IsExcluded(@"Y:\Projects\OLD\a.drw"));
        Assert.True(example.IsExcluded(@"Y:\Projects\Confidential 2025\a.drw"));
        Assert.False(example.IsExcluded(@"Y:\Projects\holders\a.drw"));

        string Error(string json)
        {
            var f = Path.Combine(_d.Root, "c.json");
            File.WriteAllText(f, json);
            return Assert.Throws<UserException>(() => IndexConfig.Load(f)).Message;
        }
        Assert.Contains("excludes", Error("""{ "database": "x", "sources": [{ "root": "C:\\a" }], "excludes": ["*old*"] }"""));
        Assert.Contains("sources", Error("""{ "database": "x", "sources": [] }"""));
        Assert.Contains("full path", Error("""{ "database": "x", "sources": [{ "root": "a" }] }"""));
        Assert.Throws<UserException>(() => IndexConfig.Load(Path.Combine(_d.Root, "none.json")));
    }
}
