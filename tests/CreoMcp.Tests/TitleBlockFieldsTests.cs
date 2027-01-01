using CreoMcp.Core.Drawing;
using CreoMcp.Core.Errors;

namespace CreoMcp.Tests;

public sealed class TitleBlockFieldsTests
{
    [Fact]
    public void Parse_FindsCallouts_SkipsSymbols_KeepsFirstSpelling()
    {
        var fields = TitleBlockFields.Parse(["&DRAWING_NO", "&sym(LOGO)", "&MASS (kg)", null, "Designer: &designer", "&drawing_no", "&DESCRIPTION\n&scale", "A&B"]);
        Assert.Equal(["DRAWING_NO", "MASS", "designer", "DESCRIPTION", "scale", "B"], fields);
    }

    [Fact]
    public void Parse_EmptyInput_IsEmpty() => Assert.Empty(TitleBlockFields.Parse(["", "no callouts", "&sym(VETITESI_NEZET)"]));

    [Theory]
    [InlineData("scale")]
    [InlineData("SCALE")]
    [InlineData("todays_date")]
    public void SystemNames_IgnoreCase(string name) => Assert.Contains(name, TitleBlockFields.SystemNames);

    [Fact]
    public void NoteLines_SplitsAndTrims()
    {
        Assert.Equal(["Általános tűrés: ISO 2768-mK", "", "Élletörés 0,5x45°"], TitleBlockFields.NoteLines("Általános tűrés: ISO 2768-mK  \r\n\nÉlletörés 0,5x45°\n\n"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("  \n ")]
    public void NoteLines_Empty_IsInvalidArgument(string? text)
        => Assert.Equal(ErrorCode.InvalidArgument, Assert.Throws<CreoException>(() => TitleBlockFields.NoteLines(text)).Error.Code);

    [Fact]
    public void NoteLines_TooMany_IsInvalidArgument()
        => Assert.Equal(ErrorCode.InvalidArgument, Assert.Throws<CreoException>(() => TitleBlockFields.NoteLines(string.Join("\n", Enumerable.Repeat("x", 31)))).Error.Code);

    [Fact]
    public void SheetPosition_Inside_IsReturned() => Assert.Equal([20.0, 60.0], TitleBlockFields.SheetPosition([20, 60], 210, 297));

    [Theory]
    [InlineData(new[] { 1.0 })]
    [InlineData(new[] { -1.0, 5.0 })]
    [InlineData(new[] { 5.0, 300.0 })]
    [InlineData(new[] { double.NaN, 5.0 })]
    public void SheetPosition_Bad_IsInvalidArgument(double[] position)
        => Assert.Equal(ErrorCode.InvalidArgument, Assert.Throws<CreoException>(() => TitleBlockFields.SheetPosition(position, 210, 297)).Error.Code);

    [Fact]
    public void SheetPosition_Null_IsInvalidArgument()
        => Assert.Equal(ErrorCode.InvalidArgument, Assert.Throws<CreoException>(() => TitleBlockFields.SheetPosition(null, 210, 297)).Error.Code);
}
