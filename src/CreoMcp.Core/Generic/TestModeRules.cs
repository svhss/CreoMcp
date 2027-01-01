using CreoMcp.Core.Errors;

namespace CreoMcp.Core.Generic;

/// <summary>
/// What vbapi_call may do in test mode: change objects of models whose files are in the test folder.
/// Some members stay blocked even then: deleting or erasing models, Backup, purge, closing windows, and session
/// changes that would break the server (working directory, config, macros).
/// </summary>
public static class TestModeRules
{
    private static readonly HashSet<string> AlwaysBlocked = new(StringComparer.OrdinalIgnoreCase)
    {
        "IpfcModel.Delete", "IpfcModel.Erase", "IpfcModel.EraseWithDependencies", "IpfcBaseSession.EraseUndisplayedModels",
        "IpfcModel.Backup", "IpfcWindow.Close", "IpfcBaseSession.ChangeDirectory", "IpfcBaseSession.RunMacro",
        "IpfcBaseSession.LoadConfigFile", "IpfcBaseSession.SetConfigOption",
    };

    /// <summary>Why Type.Member is blocked even in test mode, or null.</summary>
    public static string? AlwaysBlockedReason(string type, string member)
    {
        if (member.Contains("Purge", StringComparison.OrdinalIgnoreCase)) return "purge is always blocked";
        if (type.Contains("Listener", StringComparison.OrdinalIgnoreCase) || type.Contains("AsyncConnection", StringComparison.OrdinalIgnoreCase))
            return "callbacks and the connection are not called";
        if (!AlwaysBlocked.Contains($"{type}.{member}")) return null;
        return member switch
        {
            "Delete" => "it deletes the model's files",
            "Erase" or "EraseWithDependencies" or "EraseUndisplayedModels" => "erasing models from the session is always blocked (use close_model)",
            "Backup" => "Backup is always blocked (use save_model, or Save on a model in the test folder)",
            "Close" => "closing windows crashed Creo",
            _ => "it changes the whole Creo session (working directory, config or macros), which the server depends on",
        };
    }

    /// <summary>The full test folder; it must be inside the work folder.</summary>
    public static string ResolveFolder(string workRoot, string testFolder)
    {
        var root = Path.GetFullPath(workRoot).TrimEnd('\\', '/');
        var full = Path.GetFullPath(Path.IsPathRooted(testFolder) ? testFolder : Path.Combine(root, testFolder)).TrimEnd('\\', '/');
        if (!IsInside(root, full) || string.Equals(root, full, StringComparison.OrdinalIgnoreCase))
            throw new CreoException(ErrorCode.NotAllowed, $"The test folder {full} is not a folder inside the work folder {root}.",
                "Set CREOMCP_TESTFOLDER to a subfolder of the work folder, e.g. test, and restart the server.");
        return full;
    }

    public static bool IsInside(string folder, string path)
    {
        var f = Path.GetFullPath(folder).TrimEnd('\\', '/');
        var p = Path.GetFullPath(path).TrimEnd('\\', '/');
        return string.Equals(f, p, StringComparison.OrdinalIgnoreCase) || p.StartsWith(f + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Refuses a text argument that names a place outside the test folder (an absolute path or one with ..).</summary>
    public static void CheckPathArgument(string text, string testFolder, string member)
    {
        var looksLikePath = text.Contains('\\') || text.Contains('/') || text.Contains(':');
        if (!looksLikePath) return;
        if (text.Contains("..", StringComparison.Ordinal) || (Path.IsPathRooted(text) && !IsInside(testFolder, text)))
            throw new CreoException(ErrorCode.NotAllowed, $"{member}: '{text}' is outside the test folder {testFolder}; nothing was changed.",
                "Use a file name or a path inside the test folder (relative names land there).");
    }
}
