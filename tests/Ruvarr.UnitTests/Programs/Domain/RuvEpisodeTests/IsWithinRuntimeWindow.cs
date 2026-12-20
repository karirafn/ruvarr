using Ruvarr.Programs.Domain;
using Ruvarr.Testing.Builders;

using Shouldly;

namespace Ruvarr.UnitTests.Programs.Domain.RuvEpisodeTests;

public sealed class IsWithinRuntimeWindow
{
    private static RuvEpisode EightyMinuteEpisode() =>
        new RuvEpisodeBuilder().WithDuration(TimeSpan.FromMinutes(80)).Build();

    [Theory]
    [InlineData(72)]
    [InlineData(80)]
    [InlineData(88)]
    public void IsTrueWithinTenPercentInclusive(int runtimeMinutes)
    {
        // Act
        bool result = EightyMinuteEpisode().IsWithinRuntimeWindow(runtimeMinutes);

        // Assert
        result.ShouldBeTrue();
    }

    [Theory]
    [InlineData(71)]
    [InlineData(89)]
    public void IsFalseOutsideTenPercent(int runtimeMinutes)
    {
        // Act
        bool result = EightyMinuteEpisode().IsWithinRuntimeWindow(runtimeMinutes);

        // Assert
        result.ShouldBeFalse();
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0)]
    public void IsFalseWithoutARuntime(int? runtimeMinutes)
    {
        // Act
        bool result = EightyMinuteEpisode().IsWithinRuntimeWindow(runtimeMinutes);

        // Assert
        result.ShouldBeFalse();
    }
}