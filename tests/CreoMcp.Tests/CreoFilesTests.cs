using CreoMcp.Core.Dto;
using CreoMcp.Core.Errors;
using CreoMcp.Core.Paths;

namespace CreoMcp.Tests;

public sealed class CreoFilesTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "creomcp-files-" + Guid.NewGuid().ToString("N"));

    public CreoFilesTests() => Directory.CreateDirectory(_dir);

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private void Touch(string name) => File.WriteAllText(Path.Combine(_dir, name), "");

    [Theory]
    [InlineData("a.prt", "a.prt")]
    [InlineData("a.prt.12", "a.prt")]
    [InlineData("a.b.asm.3", "a.b.asm")]
    public void StripVersion(string input, string expected) => Assert.Equal(expected, CreoFiles.StripVersion(input));

    [Theory]
    [InlineData("x.prt", ModelKind.Part)]
    [InlineData("X.PRT.4", ModelKind.Part)]
    [InlineData("x.asm", ModelKind.Assembly)]
    [InlineData("x.drw.1", ModelKind.Drawing)]
    public void KindOf_known(string file, ModelKind kind) => Assert.Equal(kind, CreoFiles.KindOf(file));

    [Theory]
    [InlineData("x.step")]
    [InlineData("x")]
    public void KindOf_unknown(string file) => Assert.Null(CreoFiles.KindOf(file));

    [Fact]
    public void FindLatest_prefers_highest_version()
    {
        Touch("piston.prt.1");
        Touch("piston.prt.10");
        Touch("piston.prt.2");
        Touch("piston_copy.prt.99");
        Assert.Equal("piston.prt.10", Path.GetFileName(CreoFiles.FindLatest(_dir, "piston.prt")));
    }

    [Fact]
    public void FindLatest_accepts_unversioned_file()
    {
        Touch("PISTON.prt");
        Assert.Equal("PISTON.prt", Path.GetFileName(CreoFiles.FindLatest(_dir, "piston.prt")));
    }

    [Fact]
    public void FindLatest_returns_null_when_missing()
    {
        Touch("other.prt");
        Assert.Null(CreoFiles.FindLatest(_dir, "piston.prt"));
        Assert.Null(CreoFiles.FindLatest(Path.Combine(_dir, "nope"), "piston.prt"));
    }

    [Theory]
    [InlineData("bracket_01", "bracket_01")]
    [InlineData("bracket.prt", "bracket")]
    [InlineData(" plate-2 ", "plate-2")]
    public void ValidateNewName_accepts(string name, string expected) =>
        Assert.Equal(expected, CreoFiles.ValidateNewName(name, ModelKind.Part));

    [Theory]
    [InlineData("")]
    [InlineData("has space")]
    [InlineData("sub/part")]
    [InlineData("part.asm")]
    [InlineData("a_name_that_is_much_too_long_for_creo")]
    public void ValidateNewName_rejects(string name)
    {
        var ex = Assert.Throws<CreoException>(() => CreoFiles.ValidateNewName(name, ModelKind.Part));
        Assert.Equal(ErrorCode.InvalidArgument, ex.Error.Code);
    }
}
