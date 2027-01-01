using CreoMcp.Core;

namespace CreoMcp.Indexer;

/// <summary>
/// Copies for one run, in _index\run-... of the work folder. Creo opens only these, never a source file. One source folder at
/// a time, with all its models. The lock file keeps a second indexer out.
/// </summary>
public sealed class Staging : IDisposable
{
    private readonly string _run;
    private readonly string _relative;
    private readonly FileStream _lock;

    public Staging(string workFolder)
    {
        var root = Path.Combine(workFolder, IDrawingReader.StagingFolder);
        Directory.CreateDirectory(root);
        try
        {
            _lock = new FileStream(Path.Combine(root, "run.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
        }
        catch (IOException)
        {
            throw new UserException("Another creomcp-index run is active. Wait until it ends.");
        }
        // A run that was killed leaves its copies.
        foreach (var old in Directory.GetDirectories(root, "run-*")) TryDelete(old);
        var name = "run-" + DateTime.Now.ToString("yyyyMMdd-HHmmss");
        _run = Path.Combine(root, name);
        _relative = $"{IDrawingReader.StagingFolder}/{name}";
    }

    /// <summary>Copies the models of a source folder, after removing the copies of the folder before. Returns the path of the copies, relative to the work folder.</summary>
    public string Copy(FoundFolder folder, int number)
    {
        if (Directory.Exists(_run)) foreach (var old in Directory.GetDirectories(_run)) TryDelete(old);
        var target = Path.Combine(_run, number.ToString());
        Directory.CreateDirectory(target);
        foreach (var m in folder.Models.Values) File.Copy(m.FullPath, Path.Combine(target, Path.GetFileName(m.FullPath)));
        return $"{_relative}/{number}";
    }

    public string FullPath(string relative, ModelFile file) => Path.Combine(_run, Path.GetFileName(relative), Path.GetFileName(file.FullPath));

    private static void TryDelete(string dir)
    {
        try
        {
            // Copies of read-only files are read-only too.
            foreach (var f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
            Directory.Delete(dir, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Creo can still hold a file (std.out); the next run tries again.
        }
    }

    public void Dispose()
    {
        if (Directory.Exists(_run)) TryDelete(_run);
        _lock.Dispose();
    }
}
