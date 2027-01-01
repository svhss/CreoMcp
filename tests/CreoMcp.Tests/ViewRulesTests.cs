using CreoMcp.Core.Drawing;
using CreoMcp.Core.Errors;

namespace CreoMcp.Tests;

public sealed class ViewRulesTests
{
    [Theory]
    [InlineData("hidden_line", "hidden_line")]
    [InlineData("Hidden Line", "hidden_line")]
    [InlineData("hidden", "hidden_line")]
    [InlineData("no-hidden", "no_hidden")]
    [InlineData(" ", null)]
    [InlineData(null, null)]
    public void ParseStyle_KnowsCommonSpellings(string? text, string? expected) => Assert.Equal(expected, ViewRules.ParseStyle(text));

    [Fact]
    public void Parse_UnknownNameListsTheAllowedOnes()
    {
        var ex = Assert.Throws<CreoException>(() => ViewRules.ParseStyle("dashed"));
        Assert.Contains("hidden_line", ex.Error.Hint);
        Assert.Throws<CreoException>(() => ViewRules.ParseTangent("hidden_line"));
    }

    [Theory]
    [InlineData(0, 0, false, false, true)]
    [InlineData(1, 0, false, false, false)]
    [InlineData(0, 1, false, false, false)]
    [InlineData(0, 0, true, false, false)]
    [InlineData(0, 0, false, true, false)]
    public void KeepReason_OnlyAPlainViewWithNothingInItIsEmpty(int dimensions, int notes, bool pictorial, bool ownScale, bool empty)
        => Assert.Equal(empty, ViewRules.KeepReason(new ViewContent("v", dimensions, notes, pictorial, ownScale)) is null);

    [Fact]
    public void AlongModelAxis_FalseForAnIsometricView()
    {
        var box = new Box(0, 0, 10, 10);
        Assert.True(new ViewProjection("top", box, [0.2, 0, 0, 50], [0, 0, -0.2, 100]).AlongModelAxis);
        Assert.False(new ViewProjection("iso", box, [0.7071, 0, -0.7071, 50], [-0.4082, 0.8165, -0.4082, 100]).AlongModelAxis);
    }
}
