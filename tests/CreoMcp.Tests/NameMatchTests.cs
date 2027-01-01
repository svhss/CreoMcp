using CreoMcp.Core.Names;
using Xunit;

namespace CreoMcp.Tests;

public class NameMatchTests
{
    private static readonly string[] Views = ["ALUL", "BAL", "DEFAULT", "ELöL", "FELüL", "HáTUL", "JOBB"];

    [Theory]
    [InlineData("FELUL", "FELüL")]
    [InlineData("felül", "FELüL")]
    [InlineData("ELÖL", "ELöL")]
    [InlineData("hatul", "HáTUL")]
    [InlineData("default", "DEFAULT")]
    public void Finds_views_ignoring_case_and_accents(string wanted, string expected)
        => Assert.Equal(expected, NameMatch.Find(Views, wanted));

    [Fact]
    public void Unknown_or_ambiguous_names_give_null()
    {
        Assert.Null(NameMatch.Find(Views, "ISO"));
        Assert.Null(NameMatch.Find(["FELüL", "FELÜL2", "FELűL"], "FELUL")); // two loose matches
        Assert.Equal("FELűL", NameMatch.Find(["FELüL", "FELűL"], "felűl")); // exact (ignoring case) wins
    }
}
