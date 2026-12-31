using Ruvarr.Abstractions;
using Ruvarr.Infrastructure.Tvdb;
using Ruvarr.Infrastructure.Tvdb.Models;

using Shouldly;

namespace Ruvarr.UnitTests.Infrastructure.Tvdb.FakeTvdbClientTests;

public sealed class Responses
{
    private static readonly int[] SeriesIds = [8008, 8009, 8010, 8011, 8013];

    private readonly FakeTvdbClient _client = new();

    [Theory]
    [InlineData(8008, new[] { 13, 13 })]
    [InlineData(8009, new[] { 8 })]
    [InlineData(8010, new[] { 20 })]
    [InlineData(8011, new[] { 10, 10, 10 })]
    [InlineData(8013, new[] { 8 })]
    public async Task GetSeries_HoldsNumberedSeasonsOfTheExpectedLengths(int seriesId, int[] seasonLengths)
    {
        // Act
        SeriesData? series = await _client.GetSeriesAsync(seriesId, TestContext.Current.CancellationToken);

        // Assert
        series.ShouldNotBeNull();
        series.Episodes.Select(e => (e.SeasonNumber, e.Number)).ShouldBe(
            seasonLengths.SelectMany((length, index) => Enumerable.Range(1, length).Select(n => (index + 1, n))));
    }

    [Theory]
    [InlineData(8010, 1, 101000)]
    [InlineData(8011, 3, 101100)]
    [InlineData(8013, 1, 101300)]
    public async Task GetSeries_GivesSeededLinksTheSeededEpisodeIds(int seriesId, int season, int idBase)
    {
        // Act
        SeriesData? series = await _client.GetSeriesAsync(seriesId, TestContext.Current.CancellationToken);

        // Assert
        List<Episode> episodes = [.. series!.Episodes.Where(e => e.SeasonNumber == season)];
        episodes.ShouldNotBeEmpty();
        episodes.ShouldAllBe(e => e.Id == idBase + e.Number);
    }

    [Fact]
    public async Task GetSeries_GivesEveryEpisodeAUniqueId()
    {
        // Act
        List<int> ids = [];
        foreach (int seriesId in SeriesIds)
        {
            SeriesData? series = await _client.GetSeriesAsync(seriesId, TestContext.Current.CancellationToken);
            ids.AddRange(series!.Episodes.Select(e => e.Id));
        }

        // Assert
        ids.ShouldBeUnique();
    }

    [Fact]
    public async Task GetSeries_OffersNoAirDateOrTranslationToMatchOn()
    {
        // Act
        SeriesData? series = await _client.GetSeriesAsync(8008, TestContext.Current.CancellationToken);

        // Assert
        series!.Episodes.ShouldAllBe(e => e.Aired == null && e.NameTranslations.Count == 0);
    }

    [Theory]
    [InlineData(1008)]
    [InlineData(8012)]
    public async Task GetSeries_ReturnsNull_ForAnUnknownSeries(int seriesId)
    {
        // Act
        SeriesData? series = await _client.GetSeriesAsync(seriesId, TestContext.Current.CancellationToken);

        // Assert
        series.ShouldBeNull();
    }

    [Fact]
    public async Task GetEpisode_ReturnsTheEpisodeWithThatId()
    {
        // Act
        Episode? episode = await _client.GetEpisodeAsync(101103, TestContext.Current.CancellationToken);

        // Assert
        episode.ShouldNotBeNull();
        (episode.SeriesId, episode.SeasonNumber, episode.Number).ShouldBe((8011, 3, 3));
    }

    [Fact]
    public async Task GetEpisode_ReturnsNull_ForAnUnknownId()
    {
        // Act
        Episode? episode = await _client.GetEpisodeAsync(1, TestContext.Current.CancellationToken);

        // Assert
        episode.ShouldBeNull();
    }

    [Fact]
    public async Task GetEpisodeTranslation_ReturnsNull()
    {
        // Act
        EpisodeTranslation? translation = await _client.GetEpisodeTranslationAsync(101001, cancellationToken: TestContext.Current.CancellationToken);

        // Assert
        translation.ShouldBeNull();
    }

    [Fact]
    public async Task GetSeriesNetworks_SucceedsWithNoNetworks()
    {
        // Act
        Result<SeriesNetworks> result = await _client.GetSeriesNetworksAsync(8008, TestContext.Current.CancellationToken);

        // Assert
        result.IsFailure.ShouldBeFalse();
        result.FromResult().ShouldBe(new SeriesNetworks(null, null));
    }

    [Fact]
    public async Task Search_ReturnsEverySeriesForAnyQuery()
    {
        // Act
        SearchResponse response = await _client.SearchAsync("anything", cancellationToken: TestContext.Current.CancellationToken);

        // Assert
        response.Data.Select(d => (d.TvdbId, d.Name, d.Type)).ShouldBe(
        [
            ("8008", "Konráð og Baldur", "series"),
            ("8009", "Kennarinn", "series"),
            ("8010", "Refurinn Pablo", "series"),
            ("8011", "Sögur úr sveitinni", "series"),
            ("8013", "Bryggjan", "series"),
        ]);
    }
}
