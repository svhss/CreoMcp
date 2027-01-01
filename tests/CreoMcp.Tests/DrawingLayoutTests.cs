using CreoMcp.Core.Drawing;
using CreoMcp.Core.Errors;

namespace CreoMcp.Tests;

public sealed class DrawingLayoutTests
{
    [Theory]
    [InlineData(null, DrawingViews.Standard)]
    [InlineData("Standard", DrawingViews.Standard)]
    [InlineData(" front ", DrawingViews.Front)]
    [InlineData("none", DrawingViews.None)]
    public void ParseViews_KnownModes(string? text, DrawingViews expected) => Assert.Equal(expected, DrawingLayout.ParseViews(text));

    [Fact]
    public void ParseViews_Unknown_IsInvalidArgument()
    {
        var ex = Assert.Throws<CreoException>(() => DrawingLayout.ParseViews("iso"));
        Assert.Equal(ErrorCode.InvalidArgument, ex.Error.Code);
    }

    [Fact]
    public void Plan_SmallPlateOnA4_PicksLargestFittingScale()
    {
        // Free area on A4 portrait: 180 x (297 - 65.34 - 10) = 180 x 221.66. Plate 56 x 8 x 40.
        var p = DrawingLayout.Plan(210, 297, 56, 8, 40, DrawingViews.Standard);
        Assert.Equal(1, p.Scale);   // at 2:1 the block is 207 wide: too wide
        Assert.True(p.Fits);
        Assert.Equal(p.Front[1], p.Side![1], 6);      // side view beside the front view
        Assert.Equal(p.Front[0], p.Below![0], 6);     // view below under the front view
        Assert.True(p.Side[0] > p.Front[0]);
        Assert.True(p.Below[1] < p.Front[1]);
        // The views do not overlap: gap between front and side, and between front and below.
        Assert.Equal(DrawingLayout.Gap, (p.Side[0] - 20) - (p.Front[0] + 28), 6);
        Assert.Equal(DrawingLayout.Gap, (p.Front[1] - 4) - (p.Below[1] + 20), 6);
    }

    [Fact]
    public void Plan_LargePart_ScalesDown()
    {
        var p = DrawingLayout.Plan(210, 297, 600, 300, 200, DrawingViews.Standard);
        Assert.Equal(0.2, p.Scale);
        Assert.True(p.Fits);
    }

    [Fact]
    public void Plan_GivenScaleTooLarge_ReportsNoFit()
    {
        var p = DrawingLayout.Plan(210, 297, 56, 8, 40, DrawingViews.Standard, 5);
        Assert.Equal(5, p.Scale);
        Assert.False(p.Fits);
    }

    [Fact]
    public void Plan_FrontOnly_HasNoProjections()
    {
        var p = DrawingLayout.Plan(297, 210, 56, 8, 40, DrawingViews.Front);
        Assert.Null(p.Side);
        Assert.Null(p.Below);
        Assert.Equal(2, p.Scale);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(double.NaN)]
    public void Plan_BadScale_IsInvalidArgument(double scale)
    {
        var ex = Assert.Throws<CreoException>(() => DrawingLayout.Plan(210, 297, 10, 10, 10, DrawingViews.Standard, scale));
        Assert.Equal(ErrorCode.InvalidArgument, ex.Error.Code);
    }

    [Theory]
    [InlineData(1, "1:1")]
    [InlineData(0.5, "1:2")]
    [InlineData(0.2, "1:5")]
    [InlineData(2, "2:1")]
    public void ScaleText_IsoForm(double scale, string expected) => Assert.Equal(expected, DrawingLayout.ScaleText(scale));

    [Fact]
    public void TemplateErrors_OneWarningPerLine()
    {
        var w = DrawingTemplateErrors.Parse(
            "pfcExceptions::XToolkitDrawingCreateErrors\r\n" +
            "pfcDWGCREATE_ERR_SAVED_VIEW_DOESNT_EXIST sheet number: 1 view name: VIEW_TEMPLATE_1 object name: FRONT\r\n" +
            "pfcDWGCREATE_ERR_SAVED_VIEW_DOESNT_EXIST sheet number: 1 view name: VIEW_TEMPLATE_2 object name: TOP\n");
        Assert.Equal(2, w.Count);
        Assert.StartsWith("Template problem: SAVED_VIEW_DOESNT_EXIST sheet number: 1 view name: VIEW_TEMPLATE_1", w[0]);
    }

    [Fact]
    public void TemplateErrors_SingleLine_StillOneWarning()
        => Assert.Equal(["Template problem: something"], DrawingTemplateErrors.Parse("something"));
}
