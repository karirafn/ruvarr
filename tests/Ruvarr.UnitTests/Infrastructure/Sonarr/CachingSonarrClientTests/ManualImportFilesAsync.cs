using Microsoft.Extensions.Caching.Memory;

using NSubstitute;

using Ruvarr.Abstractions;
using Ruvarr.Infrastructure.Sonarr;
using Ruvarr.Infrastructure.Sonarr.Models;

using Shouldly;

namespace Ruvarr.UnitTests.Infrastructure.Sonarr.CachingSonarrClientTests;

public sealed class ManualImportFilesAsync
{
    [Fact]
    public async Task WhenInnerClientFails_ReturnsFailureAndInvalidatesMissingEpisodes()
    {
        // Arrange
        ISonarrClient innerClient = Substitute.For<ISonarrClient>();
        using MemoryCache cache = new(new MemoryCacheOptions());

        innerClient.GetMissingEpisodesAsync(Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(new Result<IReadOnlyCollection<MissingEpisode>>(Array.Empty<MissingEpisode>()));
        innerClient.ManualImportFilesAsync(Arg.Any<IEnumerable<ManualImportRequest>>(), Arg.Any<CancellationToken>())
            .Returns(RuvarrResult.Failure(ApiClientErrors.RequestFailed));

        using CachingSonarrClient sut = new(() => innerClient, cache);
        await sut.GetMissingEpisodesAsync(cancellationToken: CancellationToken.None);

        // Act
        RuvarrResult result = await sut.ManualImportFilesAsync([], CancellationToken.None);
        await sut.GetMissingEpisodesAsync(cancellationToken: CancellationToken.None);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.ShouldBe(ApiClientErrors.RequestFailed);
        await innerClient.Received(2).GetMissingEpisodesAsync(Arg.Any<int>(), Arg.Any<CancellationToken>());
    }
}
