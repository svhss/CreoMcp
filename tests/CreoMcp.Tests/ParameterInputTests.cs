using CreoMcp.Core.Dto;
using CreoMcp.Core.Errors;

namespace CreoMcp.Tests;

public sealed class ParameterInputTests
{
    private static object Convert(ParameterInput v, string type) => v.ConvertTo(type, "P");

    private static void Bad(ParameterInput v, string type) =>
        Assert.Equal(ErrorCode.InvalidArgument, Assert.Throws<CreoException>(() => v.ConvertTo(type, "P")).Error.Code);

    [Fact]
    public void Converts_to_the_parameter_type()
    {
        Assert.Equal("Bracket", Convert(new() { Text = "Bracket" }, "string"));
        Assert.Equal("12.5", Convert(new() { Number = 12.5 }, "string"));
        Assert.Equal(12.5, Convert(new() { Number = 12.5 }, "real"));
        Assert.Equal(7.25, Convert(new() { Text = "7.25" }, "real"));
        Assert.Equal(3, Convert(new() { Number = 3 }, "integer"));
        Assert.Equal(4, Convert(new() { Text = "4" }, "integer"));
        Assert.Equal(true, Convert(new() { Flag = true }, "boolean"));
        Assert.Equal(false, Convert(new() { Text = "No" }, "boolean"));
    }

    [Fact]
    public void Refuses_values_that_do_not_fit()
    {
        Bad(new() { Text = "abc" }, "real");
        Bad(new() { Number = 2.5 }, "integer");
        Bad(new() { Flag = true }, "real");
        Bad(new() { Text = "maybe" }, "boolean");
        Bad(new() { Text = "x" }, "note");
    }

    [Fact]
    public void New_parameter_type_follows_the_json_value()
    {
        Assert.Equal("string", new ParameterInput { Text = "x" }.NewParameterType);
        Assert.Equal("real", new ParameterInput { Number = 1 }.NewParameterType);
        Assert.Equal("boolean", new ParameterInput { Flag = false }.NewParameterType);
    }
}
