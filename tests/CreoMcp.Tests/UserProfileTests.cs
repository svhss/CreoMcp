using CreoMcp.Core.Errors;
using CreoMcp.Core.Profile;

namespace CreoMcp.Tests;

public sealed class UserProfileTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("creomcp-profile-").FullName;
    private readonly UserProfile _profile;

    public UserProfileTests() => _profile = new UserProfile(Path.Combine(_dir, UserProfile.FileName));

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private string File_ => File.ReadAllText(_profile.FilePath);

    [Fact]
    public void EnsureExists_WritesATemplateOnceAndNeverOverwrites()
    {
        _profile.EnsureExists();
        Assert.Contains("## Drawings", File_);
        Assert.Null(UserProfile.ForAi(_profile.Read()));
        File.WriteAllText(_profile.FilePath, "mine");
        _profile.EnsureExists();
        Assert.Equal("mine", File_);
    }

    [Fact]
    public void Add_PutsThePreferenceUnderItsHeadingAndKeepsTheHelpText()
    {
        _profile.EnsureExists();
        var first = _profile.Add("- Show holes with\n their hole note", "drawings");
        Assert.True(first.Changed);
        Assert.Equal("Drawings", first.Section);
        _profile.Add("Material S235 unless told otherwise", "Models");
        _profile.Add("Second drawing rule: őű ⌀", "Drawings");
        _profile.Add("Answer in English", null);
        _profile.Add("Own heading", "Naming");

        Assert.Equal("""
            # Creo user profile

            ## General

            - Answer in English

            ## Models

            - Material S235 unless told otherwise

            ## Drawings

            - Show holes with their hole note
            - Second drawing rule: őű ⌀

            ## Naming

            - Own heading
            """.ReplaceLineEndings("\n"), _profile.Read().Preferences);
        Assert.Contains("<!--", File_);
        Assert.DoesNotContain("\n", File_.Replace("\r\n", ""));
        Assert.False(_profile.Add("show holes with their HOLE note", "General").Changed);
        Assert.Contains("Show holes", UserProfile.ForAi(_profile.Read()));
        Assert.DoesNotContain("<!--", UserProfile.ForAi(_profile.Read()));
    }

    [Fact]
    public void HandWrittenFile_IsKeptAsItIs()
    {
        File.WriteAllText(_profile.FilePath, "No headings, just text.\n* star bullet\n  wrapped line\n<!-- - hidden rule -->\n");
        Assert.Contains("No headings", UserProfile.ForAi(_profile.Read()));
        Assert.DoesNotContain("hidden rule", _profile.Read().Preferences);
        _profile.Add("New", "Drawings");
        Assert.StartsWith("No headings, just text.\n* star bullet\n  wrapped line\n<!-- - hidden rule -->\n", File_);
        Assert.Throws<CreoException>(() => _profile.Remove("hidden rule"));
        Assert.Equal("star bullet wrapped line", _profile.Remove("star").Preference);
        Assert.Equal("No headings, just text.\n<!-- - hidden rule -->\n\n## Drawings\n\n- New\n", File_);
    }

    [Fact]
    public void Remove_NeedsOneClearMatch()
    {
        _profile.Add("Hole notes on", "Drawings");
        _profile.Add("Hole notes with fit", "Drawings");
        var before = File_;
        var ex = Assert.Throws<CreoException>(() => _profile.Remove("hole notes"));
        Assert.Contains("Hole notes with fit", ex.Error.Hint);
        Assert.Throws<CreoException>(() => _profile.Remove("axes"));
        Assert.Throws<CreoException>(() => _profile.Remove("- "));
        Assert.Equal(before, File_);
        Assert.Equal("Hole notes on", _profile.Remove("hole notes on").Preference);
        Assert.DoesNotContain("Hole notes on", File_);
    }

    [Theory]
    [InlineData("")]
    [InlineData("  \n ")]
    [InlineData("hide <!-- this")]
    public void Add_RefusesBadText(string text) => Assert.Throws<CreoException>(() => _profile.Add(text, null));

    [Fact]
    public void Add_RefusesTooLongText() => Assert.Throws<CreoException>(() => _profile.Add(new string('x', UserProfile.MaxPreferenceLength + 1), null));

    [Fact]
    public void ForAi_CutsAProfileThatIsTooLong()
    {
        File.WriteAllText(_profile.FilePath, new string('x', UserProfile.MaxContentLength + 500));
        Assert.Contains("was cut", UserProfile.ForAi(_profile.Read()));
    }
}
