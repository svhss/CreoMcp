using CreoMcp.Core.Errors;
using CreoMcp.Core.Paths;

namespace CreoMcp.Tests;

public sealed class DrawingExportFormatTests
{
    [Theory]
    [InlineData(null, "PDF")]
    [InlineData("", "PDF")]
    [InlineData(" PDF ", "PDF")]
    [InlineData(".dxf", "DXF")]
    [InlineData("Dxf", "DXF")]
    public void Parse_Known(string? text, string expected) => Assert.Equal(expected, DrawingExportFormat.Parse(text));

    [Theory]
    [InlineData("dwg")]
    [InlineData("png")]
    public void Parse_Unknown_IsInvalidArgument(string text)
        => Assert.Equal(ErrorCode.InvalidArgument, Assert.Throws<CreoException>(() => DrawingExportFormat.Parse(text)).Error.Code);

    [Fact]
    public void Extensions_MatchFormat()
    {
        Assert.Equal([".pdf"], DrawingExportFormat.Extensions("PDF"));
        Assert.Equal([".dxf"], DrawingExportFormat.Extensions("DXF"));
    }
}
