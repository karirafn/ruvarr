using Ruvarr.Programs.Domain;

using Shouldly;

namespace Ruvarr.UnitTests.Programs.Domain.RuvEpisodeTests;

public sealed class IsWithinFallbackRuntimeWindow
{
    [Theory]
    [InlineData(100, 115, true)]
    [InlineData(100, 85, true)]
    [InlineData(100, 116, false)]
    [InlineData(100, 84, false)]
    [InlineData(2.3, 3, true)]
    [InlineData(2.3, 4, false)]
    [InlineData(62, 0, false)]
    public void UsesFifteenPercentOrOneMinute(double minutes, int runtime, bool expected) =>
        RuntimeWindow.ContainsFallback(TimeSpan.FromMinutes(minutes), runtime).ShouldBe(expected);

    [Fact]
    public void IsFalse_ForAMissingRuntime() =>
        RuntimeWindow.ContainsFallback(TimeSpan.FromMinutes(90), null).ShouldBeFalse();
}
