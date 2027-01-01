using CreoMcp.Core.Errors;

namespace CreoMcp.Core.Paths;

/// <summary>
/// The only folder the server reads models from and writes files to ("Work on copies").
/// Every path argument from the AI goes through <see cref="Resolve"/>.
/// </summary>
public sealed class WorkFolder
{
    public string Root { get; }

    public WorkFolder(string root)
    {
        if (string.IsNullOrWhiteSpace(root)) throw new ArgumentException("Work folder must be set.", nameof(root));
        Root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
    }

    public void EnsureExists() => Directory.CreateDirectory(Root);

    /// <summary>
    /// Resolves a path relative to the work folder (or an absolute path inside it) to a full path.
    /// Throws <see cref="ErrorCode.InvalidArgument"/> if the path is empty, malformed, leaves the folder,
    /// or passes through a link or junction.
    /// </summary>
    public string Resolve(string? path, string argumentName = "path")
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new CreoException(ErrorCode.InvalidArgument, $"{argumentName} is empty.",
                $"Give a file name or a path relative to the work folder {Root}.");
        }

        string full;
        try
        {
            full = Path.GetFullPath(path, Root);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw new CreoException(ErrorCode.InvalidArgument, $"{argumentName} '{path}' is not a valid path.",
                "Use a plain file name such as bracket.prt or a relative path such as parts/bracket.prt.");
        }

        full = Path.TrimEndingDirectorySeparator(full);
        if (!IsInside(full))
        {
            throw new CreoException(ErrorCode.InvalidArgument,
                $"{argumentName} '{path}' is outside the work folder {Root}.",
                "The server only works on files inside the work folder. Copy the file there first, or use a relative path.");
        }

        CheckNameParts(full, path, argumentName);
        CheckNoReparsePoints(full, path, argumentName);
        return full;
    }

    private static readonly HashSet<string> DeviceNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    /// <summary>Rejects alternate data streams ("a.stp:x") and Windows device names ("CON.prt") below the root.</summary>
    private void CheckNameParts(string full, string original, string argumentName)
    {
        var relative = full.Length > Root.Length ? full[(Root.Length + 1)..] : "";
        foreach (var part in relative.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            var stem = part.Split('.')[0];
            if (part.Contains(':') || DeviceNames.Contains(stem))
            {
                throw new CreoException(ErrorCode.InvalidArgument,
                    $"{argumentName} '{original}' contains a name that is not allowed ('{part}').",
                    "Use plain file and folder names without ':' and not a Windows device name such as CON or NUL.");
            }
        }
    }

    /// <summary>The path relative to the root, with forward slashes, for output to the AI.</summary>
    public string ToRelative(string fullPath) => Path.GetRelativePath(Root, fullPath).Replace('\\', '/');

    /// <summary>True when a full path is the work folder or inside it (no checks on links).</summary>
    public bool Contains(string? fullPath) =>
        !string.IsNullOrEmpty(fullPath) && IsInside(Path.TrimEndingDirectorySeparator(Path.GetFullPath(fullPath)));

    private bool IsInside(string full) =>
        string.Equals(full, Root, StringComparison.OrdinalIgnoreCase) ||
        full.StartsWith(Root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    private void CheckNoReparsePoints(string full, string original, string argumentName)
    {
        var current = full;
        while (current.Length > Root.Length)
        {
            if ((File.Exists(current) || Directory.Exists(current)) &&
                File.GetAttributes(current).HasFlag(FileAttributes.ReparsePoint))
            {
                throw new CreoException(ErrorCode.InvalidArgument,
                    $"{argumentName} '{original}' goes through a link or junction.",
                    "Links are not allowed inside the work folder. Use the real file.");
            }
            current = Path.GetDirectoryName(current)!;
        }
    }
}
