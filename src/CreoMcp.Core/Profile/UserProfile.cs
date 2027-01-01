using System.Text;
using System.Text.RegularExpressions;
using CreoMcp.Core.Errors;

namespace CreoMcp.Core.Profile;

/// <param name="Path">Full path of the file.</param>
/// <param name="Preferences">The file's text without the help comment.</param>
public sealed record ProfileContent(string Path, string Preferences);

/// <param name="Changed">False when the preference was already there.</param>
public sealed record ProfileChange(string Path, bool Changed, string Section, string Preference, string Preferences);

/// <summary>
/// The user's standing preferences for the AI: a Markdown file in the work folder, one bullet per
/// preference under section headings. The user edits it by hand or through the AI; it is read again on every use.
/// </summary>
public sealed partial class UserProfile(string path)
{
    public const string FileName = "user-profile.md";
    public const string DefaultSection = "General";
    public const int MaxPreferenceLength = 500;
    /// <summary>More than this is not sent to the AI: the profile goes into every conversation.</summary>
    public const int MaxContentLength = 20_000;

    private const string Template = """
        # Creo user profile

        <!--
        Your standing preferences for Claude when it works in Creo. One line per preference, starting with "- ".
        Edit this file in any text editor, or tell Claude "add to my profile: ...". Changes work at once: no restart.
        The headings are only for order; add your own. Text inside this comment is not sent to Claude.
        -->

        ## General

        ## Models

        ## Drawings

        """;

    private readonly Lock _lock = new();

    public string FilePath { get; } = path;

    /// <summary>Writes the empty profile when there is none. Never touches an existing file.</summary>
    public void EnsureExists()
    {
        lock (_lock)
        {
            if (File.Exists(FilePath)) return;
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            Write(Template.ReplaceLineEndings("\r\n"));
        }
    }

    public ProfileContent Read()
    {
        lock (_lock) return Content(ReadText());
    }

    public ProfileChange Add(string? preference, string? section)
    {
        var text = CleanPreference(preference);
        var name = CleanSection(section);
        lock (_lock)
        {
            var file = ReadText();
            var lines = Lines(file);
            var bullets = Bullets(lines);
            var same = bullets.FirstOrDefault(b => string.Equals(b.Text, text, StringComparison.OrdinalIgnoreCase));
            if (same is not null) return new ProfileChange(FilePath, false, same.Section, same.Text, Content(file).Preferences);

            var headings = Headings(lines);
            var at = headings.FindIndex(h => string.Equals(h.Name, name, StringComparison.OrdinalIgnoreCase));
            if (at < 0)
            {
                while (lines.Count > 0 && lines[^1].Trim().Length == 0) lines.RemoveAt(lines.Count - 1);
                lines.AddRange(["", $"## {name}", "", $"- {text}", ""]);
            }
            else
            {
                name = headings[at].Name;
                var start = headings[at].Line + 1;
                var end = at + 1 < headings.Count ? headings[at + 1].Line : lines.Count;
                var last = end - 1;
                while (last >= start && lines[last].Trim().Length == 0) last--;
                // After the section's last text; a blank line under an empty section's heading and before the next one.
                if (last < start) lines.InsertRange(start, end == start || end == lines.Count ? ["", $"- {text}", ""] : ["", $"- {text}"]);
                else lines.Insert(last + 1, $"- {text}");
            }
            var changed = Join(file, lines);
            Write(changed);
            return new ProfileChange(FilePath, true, name, text, Content(changed).Preferences);
        }
    }

    public ProfileChange Remove(string? preference)
    {
        var text = (preference ?? "").Trim();
        if (text.StartsWith("- ", StringComparison.Ordinal)) text = text[2..].Trim();
        if (text.Length == 0) throw new CreoException(ErrorCode.InvalidArgument, "preference is empty.", "Give the text of the preference to remove (see get_user_profile).");
        lock (_lock)
        {
            var file = ReadText();
            var lines = Lines(file);
            var bullets = Bullets(lines);
            var hits = bullets.Where(b => string.Equals(b.Text, text, StringComparison.OrdinalIgnoreCase)).ToList();
            if (hits.Count == 0) hits = bullets.Where(b => b.Text.Contains(text, StringComparison.OrdinalIgnoreCase)).ToList();
            if (hits.Count != 1)
            {
                var list = string.Join("; ", (hits.Count == 0 ? bullets : hits).Select(b => $"\"{b.Text}\""));
                throw new CreoException(ErrorCode.InvalidArgument,
                    hits.Count == 0 ? $"The profile has no preference '{text}'." : $"'{text}' matches {hits.Count} preferences; nothing was removed.",
                    list.Length == 0 ? "The profile is empty." : $"Give the full text of one of: {list}.");
            }
            lines.RemoveRange(hits[0].Line, hits[0].LineCount);
            var changed = Join(file, lines);
            Write(changed);
            return new ProfileChange(FilePath, true, hits[0].Section, hits[0].Text, Content(changed).Preferences);
        }
    }

    /// <summary>The profile as a text for the AI, or null when it holds no preferences.</summary>
    public static string? ForAi(ProfileContent content)
    {
        // Headings alone say nothing: only send a profile that has text under them.
        if (content.Preferences.Split('\n').All(l => l.Trim().Length == 0 || l.TrimStart().StartsWith('#'))) return null;
        var text = content.Preferences;
        if (text.Length > MaxContentLength) text = text[..MaxContentLength] + "\n(The rest was cut: the profile is too long. Tell the user.)";
        return $"""
            User profile ({content.Path}): the user's standing preferences for work in Creo. Follow the ones that fit the
            task without being asked again. What the user says in this conversation wins over the profile, and the
            profile never replaces the tools' safety rules (confirmations, no saving or overwriting unasked).

            {text}
            """;
    }

    private sealed record Heading(int Line, string Name);
    private sealed record Bullet(int Line, int LineCount, string Section, string Text);

    private static string CleanPreference(string? preference)
    {
        var text = Whitespace().Replace(preference ?? "", " ").Trim();
        if (text.StartsWith("- ", StringComparison.Ordinal)) text = text[2..].Trim();
        if (text.Length == 0) throw new CreoException(ErrorCode.InvalidArgument, "preference is empty.", "Give one preference as one sentence, e.g. \"Show holes with their hole note\".");
        if (text.Length > MaxPreferenceLength)
        {
            throw new CreoException(ErrorCode.InvalidArgument, $"The preference has {text.Length} characters (max {MaxPreferenceLength}).",
                "Shorten it, or split it into several preferences.");
        }
        CheckNoComment(text, "preference");
        return text;
    }

    private static string CleanSection(string? section)
    {
        var name = Whitespace().Replace(section ?? "", " ").Trim().TrimStart('#').Trim();
        if (name.Length == 0) return DefaultSection;
        if (name.Length > 60) throw new CreoException(ErrorCode.InvalidArgument, "section is longer than 60 characters.", "Use a short heading such as Drawings, Models or General.");
        CheckNoComment(name, "section");
        return name;
    }

    /// <summary>A comment mark would hide the text after it from the AI.</summary>
    private static void CheckNoComment(string text, string argument)
    {
        if (text.Contains("<!--", StringComparison.Ordinal) || text.Contains("-->", StringComparison.Ordinal))
            throw new CreoException(ErrorCode.InvalidArgument, $"{argument} contains a comment mark (<!-- or -->).", "Leave it out.");
    }

    private ProfileContent Content(string file) =>
        new(FilePath, BlankLines().Replace(Comments().Replace(file.ReplaceLineEndings("\n"), ""), "\n\n").Trim());

    private string ReadText()
    {
        try
        {
            return File.Exists(FilePath) ? File.ReadAllText(FilePath) : Template.ReplaceLineEndings("\r\n");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new CreoException(ErrorCode.CreoError, $"The user profile {FilePath} cannot be read: {ex.Message}", "Close the program that locks it, then try again.");
        }
    }

    private void Write(string text)
    {
        var temp = FilePath + ".tmp";
        try
        {
            // Written next to it and swapped in, so that a crash cannot leave half a profile.
            File.WriteAllText(temp, text, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            File.Move(temp, FilePath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            try { File.Delete(temp); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            throw new CreoException(ErrorCode.CreoError, $"The user profile {FilePath} cannot be written: {ex.Message}", "Close the program that locks it, then try again.");
        }
    }

    private static List<string> Lines(string file) => [.. file.ReplaceLineEndings("\n").Split('\n')];

    private static string Join(string original, List<string> lines) => string.Join(original.Contains("\r\n") || !original.Contains('\n') ? "\r\n" : "\n", lines);

    /// <summary>Which lines are (partly) inside a comment: they hold help text, not preferences.</summary>
    private static bool[] InComment(List<string> lines)
    {
        var result = new bool[lines.Count];
        var inside = false;
        for (var i = 0; i < lines.Count; i++)
        {
            var open = lines[i].LastIndexOf("<!--", StringComparison.Ordinal);
            var close = lines[i].LastIndexOf("-->", StringComparison.Ordinal);
            result[i] = inside || open >= 0;
            if (open > close) inside = true;
            else if (close >= 0) inside = false;
        }
        return result;
    }

    private static List<Heading> Headings(List<string> lines)
    {
        var comment = InComment(lines);
        var result = new List<Heading>();
        for (var i = 0; i < lines.Count; i++)
        {
            // Level 1 is the file's title; deeper headings belong to their section.
            if (!comment[i] && lines[i].StartsWith("## ", StringComparison.Ordinal)) result.Add(new Heading(i, lines[i][3..].Trim()));
        }
        return result;
    }

    private static List<Bullet> Bullets(List<string> lines)
    {
        var comment = InComment(lines);
        var headings = Headings(lines);
        var result = new List<Bullet>();
        for (var i = 0; i < lines.Count; i++)
        {
            if (comment[i] || !BulletStart().IsMatch(lines[i])) continue;
            // Indented lines after a bullet belong to it (a preference the user wrapped by hand).
            var end = i + 1;
            while (end < lines.Count && !comment[end] && lines[end].Trim().Length > 0 && char.IsWhiteSpace(lines[end][0]) && !BulletStart().IsMatch(lines[end])) end++;
            var text = string.Join(" ", lines.GetRange(i, end - i).Select(l => l.Trim()))[1..].Trim();
            result.Add(new Bullet(i, end - i, headings.LastOrDefault(h => h.Line < i)?.Name ?? "", text));
        }
        return result;
    }

    [GeneratedRegex(@"\s+")] private static partial Regex Whitespace();
    [GeneratedRegex(@"^\s*[-*] ")] private static partial Regex BulletStart();
    // An unclosed comment runs to the end of the file, as in Markdown.
    [GeneratedRegex(@"<!--.*?(-->|\z)", RegexOptions.Singleline)] private static partial Regex Comments();
    [GeneratedRegex(@"\n[ \t]*\n(\s*\n)+")] private static partial Regex BlankLines();
}
