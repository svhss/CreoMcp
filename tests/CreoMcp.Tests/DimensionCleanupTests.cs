using System.Globalization;
using CreoMcp.Core.Drawing;
using CreoMcp.Core.Dto;
using CreoMcp.Core.Errors;

namespace CreoMcp.Tests;

/// <summary>The rules of cleanup_drawing_dimensions that need no Creo.</summary>
public sealed class DimensionCleanupTests
{
    private static DrawingDimensionInfo Dim(string symbol, double[]? position) =>
        new() { Symbol = symbol, Value = 1, Type = "linear", View = "top_2", Position = position };

    [Fact]
    public void Macro_sets_the_distances_and_closes_the_dialog()
    {
        var steps = DimensionCleanup.Macro(8, 7.5).Split(';', StringSplitOptions.RemoveEmptyEntries);
        Assert.Contains("~ Update `clean_dims2` `off-val` `8`", steps);
        Assert.Contains("~ Update `clean_dims2` `inc-val` `7.5`", steps);
        // Not undone by moving the dimensions back, so never made.
        Assert.Contains("~ Activate `clean_dims2` `snaplines` 0", steps);
        Assert.Contains("~ Activate `clean_dims2` `auto_break` 0", steps);
        Assert.Equal("~ Activate `clean_dims2` `apply`", steps[^2]);
        Assert.Equal("~ Activate `clean_dims2` `close`", steps[^1]);
    }

    [Fact]
    public void Macro_uses_a_decimal_point_in_every_culture()
    {
        var old = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("hu-HU");
            Assert.Contains("`7.5`", DimensionCleanup.Macro(10, 7.5));
        }
        finally
        {
            CultureInfo.CurrentCulture = old;
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    [InlineData(101)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void Distance_out_of_range_is_refused(double value)
    {
        var ex = Assert.Throws<CreoException>(() => DimensionCleanup.Distance(value, 10, "offset"));
        Assert.Equal(ErrorCode.InvalidArgument, ex.Error.Code);
        Assert.StartsWith("offset", ex.Error.Message);
    }

    [Fact]
    public void Distance_defaults_when_omitted()
    {
        Assert.Equal(10, DimensionCleanup.Distance(null, 10, "offset"));
        Assert.Equal(1, DimensionCleanup.Distance(1, 10, "offset"));
        Assert.Equal(100, DimensionCleanup.Distance(100, 10, "offset"));
    }

    [Fact]
    public void Moved_lists_only_real_moves()
    {
        // d8 moved a row, d6 only by rounding.
        var moved = DimensionCleanup.Moved(
            [Dim("d8", [265.5, 164.32]), Dim("d6", [486.87, 287.7]), Dim("gone", [1, 1]), Dim("nowhere", null)],
            [Dim("d8", [265.5, 172.32]), Dim("d6", [486.88, 287.7]), Dim("nowhere", [5, 5])]);
        var one = Assert.Single(moved);
        Assert.Equal("d8", one.Symbol);
        Assert.Equal([265.5, 164.32], one.From!);
        Assert.Equal([265.5, 172.32], one.To!);
    }
}
