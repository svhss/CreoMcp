using CreoMcp.Core.Errors;

namespace CreoMcp.Core.Paths;

/// <summary>
/// Checks output file paths from the AI (export_step, export_image): inside the work folder, an allowed extension,
/// no Creo model file, not in templates, and no overwrite without <c>overwrite: true</c>.
/// </summary>
public static class OutputFiles
{
    /// <summary>
    /// Resolves <paramref name="path"/> (or <paramref name="defaultName"/> when empty) to a full path in the work folder.
    /// A missing extension gets <c>allowedExtensions[0]</c>. Throws INVALID_ARGUMENT or FILE_EXISTS.
    /// </summary>
    public static string Prepare(WorkFolder work, string? path, string defaultName, IReadOnlyList<string> allowedExtensions,
        bool overwrite, string argumentName = "path")
    {
        var p = string.IsNullOrWhiteSpace(path) ? defaultName : path.Trim();
        var ext = Path.GetExtension(p);
        if (ext.Length == 0)
        {
            p += allowedExtensions[0];
        }
        else if (!allowedExtensions.Contains(ext, StringComparer.OrdinalIgnoreCase))
        {
            throw new CreoException(ErrorCode.InvalidArgument,
                $"{argumentName} '{path}' has the extension {ext}; allowed: {string.Join(", ", allowedExtensions)}.",
                $"Use a file name such as {Path.GetFileNameWithoutExtension(defaultName)}{allowedExtensions[0]}.");
        }

        var full = work.Resolve(p, argumentName);
        var relative = work.ToRelative(full);
        if (relative.StartsWith("templates/", StringComparison.OrdinalIgnoreCase))
        {
            throw new CreoException(ErrorCode.InvalidArgument, $"{argumentName} '{path}' is in the templates folder.",
                "Write outputs to the work folder root or a folder such as out/.");
        }

        if (Directory.Exists(full))
        {
            throw new CreoException(ErrorCode.InvalidArgument, $"{argumentName} '{path}' is a folder.",
                "Give a file name, e.g. out/part.stp.");
        }
        if (File.Exists(full) && !overwrite)
        {
            throw new CreoException(ErrorCode.FileExists, $"{relative} already exists in the work folder.",
                "Choose another file name, or pass overwrite: true if the user agreed to replace it.");
        }
        return full;
    }
}
