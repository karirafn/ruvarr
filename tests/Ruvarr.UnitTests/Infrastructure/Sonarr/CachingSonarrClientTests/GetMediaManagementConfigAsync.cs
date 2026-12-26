using Microsoft.Extensions.Caching.Memory;

using NSubstitute;

using Ruvarr.Abstractions;
using Ruvarr.Infrastructure.Sonarr;
using Ruvarr.Infrastructure.Sonarr.Models;

using Shouldly;

namespace Ruvarr.UnitTests.Infrastructure.Sonarr.CachingSonarrClientTests;

public sealed class GetMediaManagementConfigAsync
{
    [Fact]
    public async Task EveryCall_ReadsSonarrAgain()
    {
        // Arrange
        ISonarrClient innerClient = Substitute.For<ISonarrClient>();
        using MemoryCache cache = new(new MemoryCacheOptions());
        innerClient.GetMediaManagementConfigAsync(Arg.Any<CancellationToken>())
            .Returns(
                new Result<SonarrMediaManagementConfig>(new SonarrMediaManagementConfig("/recycle")),
                new Result<SonarrMediaManagementConfig>(new SonarrMediaManagementConfig(null)));
        using CachingSonarrClient sut = new(() => innerClient, cache);

        // Act
        await sut.GetMediaManagementConfigAsync(CancellationToken.None);
        Result<SonarrMediaManagementConfig> second = await sut.GetMediaManagementConfigAsync(CancellationToken.None);

        // Assert
        second.FromResult().IsRecycleBinSet.ShouldBeFalse();
    }
}
