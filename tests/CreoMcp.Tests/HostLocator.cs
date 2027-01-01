namespace CreoMcp.Tests;

/// <summary>Finds the built CreoMcp.Host.exe of the same configuration as the test run.</summary>
internal static class HostLocator
{
    public static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "CreoMcp.slnx"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("CreoMcp.slnx not found above " + AppContext.BaseDirectory);
    }

    public static string HostExe()
    {
#if DEBUG
        const string config = "Debug";
#else
        const string config = "Release";
#endif
        // The tests build with the same target framework as the host: bin/<config>/<tfm>/win-x64.
        var tfm = new DirectoryInfo(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar)).Parent!.Name;
        var exe = Path.Combine(RepoRoot(), "src", "CreoMcp.Host", "bin", config, tfm, "win-x64", "CreoMcp.Host.exe");
        return File.Exists(exe) ? exe : throw new FileNotFoundException("Build CreoMcp.Host first.", exe);
    }
}
