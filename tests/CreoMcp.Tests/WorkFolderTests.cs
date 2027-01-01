using CreoMcp.Core.Errors;
using CreoMcp.Core.Paths;

namespace CreoMcp.Tests;

public sealed class WorkFolderTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "creomcp-wf-" + Guid.NewGuid().ToString("N"));
    private readonly WorkFolder _wf;

    public WorkFolderTests()
    {
        Directory.CreateDirectory(_root);
        _wf = new WorkFolder(_root);
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Theory]
    [InlineData("bracket.prt")]
    [InlineData("parts/bracket.prt")]
    [InlineData(@"parts\sub\..\bracket.prt")]
    public void Resolves_relative_paths_inside(string path)
    {
        var full = _wf.Resolve(path);
        Assert.StartsWith(_wf.Root + Path.DirectorySeparatorChar, full, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Accepts_absolute_path_inside()
    {
        var inside = Path.Combine(_root, "a.prt");
        Assert.Equal(inside, _wf.Resolve(inside), ignoreCase: true);
    }

    [Theory]
    [InlineData(@"..\outside.prt")]
    [InlineData(@"parts\..\..\outside.prt")]
    [InlineData(@"C:\Windows\win.ini")]
    [InlineData(@"\\server\share\x.prt")]
    public void Rejects_paths_outside(string path)
    {
        var ex = Assert.Throws<CreoException>(() => _wf.Resolve(path));
        Assert.Equal(ErrorCode.InvalidArgument, ex.Error.Code);
        Assert.NotNull(ex.Error.Hint);
    }

    [Fact]
    public void Rejects_sibling_folder_with_same_prefix()
    {
        var sibling = _wf.Root + "2" + Path.DirectorySeparatorChar + "x.prt";
        Assert.Throws<CreoException>(() => _wf.Resolve(sibling));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void Rejects_empty(string? path)
    {
        var ex = Assert.Throws<CreoException>(() => _wf.Resolve(path));
        Assert.Equal(ErrorCode.InvalidArgument, ex.Error.Code);
    }

    [Fact]
    public void Rejects_junction_inside_work_folder()
    {
        var target = Path.Combine(Path.GetTempPath(), "creomcp-wf-target-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(target);
        var link = Path.Combine(_root, "link");
        try
        {
            // A junction needs no admin rights (unlike a symbolic link).
            using (var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"")
                   { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true })!)
            {
                p.WaitForExit();
                Assert.Equal(0, p.ExitCode);
            }
            Assert.True(File.GetAttributes(link).HasFlag(FileAttributes.ReparsePoint));

            var ex = Assert.Throws<CreoException>(() => _wf.Resolve(@"link\x.prt"));
            Assert.Equal(ErrorCode.InvalidArgument, ex.Error.Code);
            Assert.Throws<CreoException>(() => _wf.Resolve("link"));
        }
        finally
        {
            if (Directory.Exists(link)) Directory.Delete(link); // removes the junction only, not the target
            Directory.Delete(target, recursive: true);
        }
    }

    [Theory]
    [InlineData("a.stp:hidden")]
    [InlineData(@"sub\x.prt:stream")]
    [InlineData("CON")]
    [InlineData("con.prt")]
    [InlineData(@"NUL.prt.2")]
    [InlineData(@"sub\COM1\x.prt")]
    [InlineData("a:b.prt")]
    [InlineData(@"\\?\C:\Windows\win.ini")]
    [InlineData(@"\\.\C:\x.prt")]
    public void Rejects_streams_device_names_and_special_prefixes(string path)
    {
        var ex = Assert.Throws<CreoException>(() => _wf.Resolve(path));
        Assert.Equal(ErrorCode.InvalidArgument, ex.Error.Code);
    }

    [Theory]
    [InlineData("console.prt")]
    [InlineData("com10.prt")]
    [InlineData("null_part.prt")]
    public void Accepts_names_that_only_look_like_devices(string path) =>
        Assert.StartsWith(_wf.Root, _wf.Resolve(path), StringComparison.OrdinalIgnoreCase);

    [Fact]
    public void ToRelative_uses_forward_slashes()
    {
        Assert.Equal("parts/a.prt", _wf.ToRelative(Path.Combine(_root, "parts", "a.prt")));
    }
}
