using Microsoft.Extensions.Caching.Memory;

using NSubstitute;

using Ruvarr.Abstractions;
using Ruvarr.Infrastructure.Radarr;
using Ruvarr.Infrastructure.Radarr.Models;

using Shouldly;

namespace Ruvarr.UnitTests.Infrastructure.Radarr.CachingRadarrClientTests;

public sealed class GetMissingMoviesAsync
{
    private static readonly RadarrMovie Missing = new(Id: 12, TmdbId: 771, HasFile: false, Monitored: true, IsAvailable: true);

    private readonly IRadarrClient _inner = Substitute.For<IRadarrClient>();

    private void GivenInner(Result<IReadOnlyCollection<RadarrMovie>> result) =>
        _inner.GetMissingMoviesAsync(Arg.Any<CancellationToken>()).Returns(result);

    [Fact]
    public async Task SecondRead_IsServedFromTheCache()
    {
        // Arrange
        GivenInner(new Result<IReadOnlyCollection<RadarrMovie>>([Missing]));
        using MemoryCache cache = new(new MemoryCacheOptions());
        using CachingRadarrClient sut = new(() => _inner, cache);
        await sut.GetMissingMoviesAsync(CancellationToken.None);

        // Act
        Result<IReadOnlyCollection<RadarrMovie>> result = await sut.GetMissingMoviesAsync(CancellationToken.None);

        // Assert
        result.FromResult().ShouldBe([Missing]);
        await _inner.Received(1).GetMissingMoviesAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Failure_IsNotCached()
    {
        // Arrange
        GivenInner(new Result<IReadOnlyCollection<RadarrMovie>>(ApiClientErrors.RequestFailed));
        using MemoryCache cache = new(new MemoryCacheOptions());
        using CachingRadarrClient sut = new(() => _inner, cache);
        await sut.GetMissingMoviesAsync(CancellationToken.None);

        // Act
        Result<IReadOnlyCollection<RadarrMovie>> result = await sut.GetMissingMoviesAsync(CancellationToken.None);

        // Assert
        result.IsFailure.ShouldBeTrue();
        await _inner.Received(2).GetMissingMoviesAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task InvalidateMissingMovies_DropsTheCachedList()
    {
        // Arrange
        GivenInner(new Result<IReadOnlyCollection<RadarrMovie>>([Missing]));
        using MemoryCache cache = new(new MemoryCacheOptions());
        using CachingRadarrClient sut = new(() => _inner, cache);
        await sut.GetMissingMoviesAsync(CancellationToken.None);

        // Act
        sut.InvalidateMissingMovies();
        await sut.GetMissingMoviesAsync(CancellationToken.None);

        // Assert
        await _inner.Received(2).GetMissingMoviesAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task GetMoviesAsync_IsNeverCached()
    {
        // Arrange
        _inner.GetMoviesAsync(771, Arg.Any<CancellationToken>())
            .Returns(new Result<IReadOnlyList<RadarrMovie>>([Missing]));
        using MemoryCache cache = new(new MemoryCacheOptions());
        using CachingRadarrClient sut = new(() => _inner, cache);
        await sut.GetMoviesAsync(771, CancellationToken.None);

        // Act
        await sut.GetMoviesAsync(771, CancellationToken.None);

        // Assert
        await _inner.Received(2).GetMoviesAsync(771, Arg.Any<CancellationToken>());
    }
}