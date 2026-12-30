using Ruvarr.Abstractions;
using Ruvarr.TvdbEpisodeLookup.Strategies;

using Shouldly;

namespace Ruvarr.UnitTests.TvdbEpisodeLookup;

public sealed class StrategyRegistrationTests
{
    [Fact]
    public void AirDateMatchingRunsLast()
    {
        // Arrange
        ServiceCollection services = new();

        // Act
        services.AddRuvarr("Host=unused", Path.Combine(Path.GetTempPath(), Path.GetRandomFileName()));

        // Assert
        services.Where(x => x.ServiceType == typeof(IEpisodeMatchingStrategy))
            .Select(x => x.ImplementationType)
            .ShouldBe([
                typeof(TranslationMatchingStrategy),
                typeof(EpisodeNumberMatchingStrategy),
                typeof(PartOneSiblingMatchingStrategy),
                typeof(AirDateMatchingStrategy),
            ]);
    }
}
