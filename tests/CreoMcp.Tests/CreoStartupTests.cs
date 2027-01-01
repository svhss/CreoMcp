using CreoMcp.Core.Session;

namespace CreoMcp.Tests;

public sealed class CreoStartupTests
{
    private static readonly DateTime Now = new(2026, 12, 19, 15, 0, 0);

    [Theory]
    [InlineData(21, 60, 39)]
    [InlineData(59.5, 60, 1)]
    [InlineData(60, 60, 0)]
    [InlineData(71, 60, 0)]
    [InlineData(5, 0, 0)]
    public void SecondsToWait(double ageSeconds, int grace, int expected)
        => Assert.Equal(expected, CreoStartup.SecondsToWait(Now.AddSeconds(-ageSeconds), Now, grace));

    [Fact]
    public void UnknownStartTime_DoesNotWait() => Assert.Equal(0, CreoStartup.SecondsToWait(null, Now, 60));
}
