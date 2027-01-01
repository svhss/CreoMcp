using CreoMcp.Core.Errors;
using CreoMcp.Core.Paths;

namespace CreoMcp.Tests;

public sealed class OutputFilesTests : IDisposable
{
    private static readonly string[] Step = [".stp", ".step"];
    private readonly string _root = Path.Combine(Path.GetTempPath(), "creomcp-out-" + Guid.NewGuid().ToString("N"));
    private readonly WorkFolder _work;

    public OutputFilesTests()
    {
        Directory.CreateDirectory(_root);
        _work = new WorkFolder(_root);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    private ErrorCode Code(Action a) => Assert.Throws<CreoException>(a).Error.Code;

    [Fact]
    public void Default_name_and_missing_extension()
    {
        Assert.Equal(Path.Combine(_root, "plate.stp"), OutputFiles.Prepare(_work, null, "plate.stp", Step, false));
        Assert.Equal(Path.Combine(_root, "out", "a.stp"), OutputFiles.Prepare(_work, "out/a", "plate.stp", Step, false));
        Assert.Equal(Path.Combine(_root, "a.STEP"), OutputFiles.Prepare(_work, "a.STEP", "plate.stp", Step, false));
    }

    [Fact]
    public void Refuses_wrong_extension_outside_templates_and_folders()
    {
        Assert.Equal(ErrorCode.InvalidArgument, Code(() => OutputFiles.Prepare(_work, "plate.prt", "plate.stp", Step, true)));
        Assert.Equal(ErrorCode.InvalidArgument, Code(() => OutputFiles.Prepare(_work, @"..\x.stp", "plate.stp", Step, true)));
        Assert.Equal(ErrorCode.InvalidArgument, Code(() => OutputFiles.Prepare(_work, @"C:\Windows\x.stp", "plate.stp", Step, true)));
        Assert.Equal(ErrorCode.InvalidArgument, Code(() => OutputFiles.Prepare(_work, "templates/x.stp", "plate.stp", Step, true)));
        Directory.CreateDirectory(Path.Combine(_root, "dir.stp"));
        Assert.Equal(ErrorCode.InvalidArgument, Code(() => OutputFiles.Prepare(_work, "dir.stp", "plate.stp", Step, true)));
    }

    [Fact]
    public void Existing_file_needs_overwrite()
    {
        File.WriteAllText(Path.Combine(_root, "plate.stp"), "x");
        Assert.Equal(ErrorCode.FileExists, Code(() => OutputFiles.Prepare(_work, "plate.stp", "plate.stp", Step, false)));
        Assert.Equal(Path.Combine(_root, "plate.stp"), OutputFiles.Prepare(_work, "plate.stp", "plate.stp", Step, true));
    }
}
