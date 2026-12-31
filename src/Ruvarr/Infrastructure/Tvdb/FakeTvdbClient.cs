using System.Globalization;

using Ruvarr.Abstractions;
using Ruvarr.Infrastructure.Tvdb.Models;

namespace Ruvarr.Infrastructure.Tvdb;

/// <summary>
/// Answers for the series that tests/Ruvarr.DevSeed matches, so the app can be run locally without reaching TVDB.
/// </summary>
internal sealed class FakeTvdbClient : ITvdbClient
{
    private static readonly Uri PlaceholderUri = new("http://127.0.0.1:1/fake-tvdb");

    // The season lengths differ from the lengths seeded titles state for unmatched or out-of-range episodes,
    // so the startup jobs neither link nor unlink anything in the seeded database.
    private static readonly SeriesData[] AllSeries =
    [
        CreateSeries(8008, "Konráð og Baldur", [13, 13]),
        CreateSeries(8009, "Kennarinn", [8]),
        CreateSeries(8010, "Refurinn Pablo", [20], new() { [1] = 101000 }),
        CreateSeries(8011, "Sögur úr sveitinni", [10, 10, 10], new() { [3] = 101100 }),
        CreateSeries(8013, "Bryggjan", [8], new() { [1] = 101300 }),
    ];

    public Task<SeriesData?> GetSeriesAsync(int id, CancellationToken cancellationToken = default) =>
        Task.FromResult(AllSeries.FirstOrDefault(x => x.Series.Id == id));

    public Task<Result<SeriesNetworks>> GetSeriesNetworksAsync(int id, CancellationToken cancellationToken = default) =>
        Task.FromResult<Result<SeriesNetworks>>(new SeriesNetworks(OriginalNetwork: null, LatestNetwork: null));

    public Task<Episode?> GetEpisodeAsync(int id, CancellationToken cancellationToken = default) =>
        Task.FromResult(AllSeries.SelectMany(x => x.Episodes).FirstOrDefault(x => x.Id == id));

    public Task<EpisodeTranslation?> GetEpisodeTranslationAsync(int id, string language = "isl", CancellationToken cancellationToken = default) =>
        Task.FromResult<EpisodeTranslation?>(null);

    public Task<SearchResponse> SearchAsync(
        string? query = null,
        string? type = null,
        int? year = null,
        string? company = null,
        string? country = null,
        string? directory = null,
        string? language = null,
        string? network = null,
        string? remoteId = null,
        int? offset = null,
        int? limit = null,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(new SearchResponse(
            "success",
            [.. AllSeries.Select(x => CreateSearchResult(x.Series))],
            new Links(Prev: null, Self: PlaceholderUri, Next: null, TotalItems: AllSeries.Length, PageSize: AllSeries.Length)));

    // A season listed in seededIdBases numbers its ids from that base, matching the links the seed stores.
    private static SeriesData CreateSeries(int id, string name, int[] seasonLengths, Dictionary<int, int>? seededIdBases = null)
    {
        List<Episode> episodes = [.. seasonLengths.SelectMany((length, index) =>
        {
            int season = index + 1;
            int idBase = seededIdBases is not null && seededIdBases.TryGetValue(season, out int seeded)
                ? seeded
                : (id * 1000) + (season * 100);

            return Enumerable.Range(1, length).Select(number => CreateEpisode(idBase + number, id, season, number));
        })];

        Series series = new(
            id,
            name,
            string.Create(CultureInfo.InvariantCulture, $"fake-{id}"),
            PlaceholderUri,
            NameTranslations: [],
            OverviewTranslations: [],
            episodes,
            Aliases: [],
            FirstAired: "",
            LastAired: "",
            NextAired: "",
            Score: 0,
            new Status(1, "Continuing", "series", KeepUpdated: false),
            OriginalCountry: "isl",
            OriginalLanguage: "isl",
            IsOrderRandomized: false,
            LastUpdated: "",
            AverageRuntime: null,
            Overview: "",
            Year: "2020");

        return new SeriesData(series, episodes);
    }

    private static Episode CreateEpisode(int id, int seriesId, int season, int number) => new(
        id,
        seriesId,
        string.Create(CultureInfo.InvariantCulture, $"Fake episode {season}x{number:D2}"),
        Overview: "",
        Aired: null,
        Runtime: null,
        NameTranslations: [],
        OverviewTranslations: [],
        PlaceholderUri,
        ImageType: null,
        IsMovie: 0,
        number,
        AbsoluteNumber: 0,
        season,
        LastUpdated: "",
        FinaleType: null,
        Year: "2020",
        AirsAfterSeason: 0,
        AirsBeforeSeason: 0,
        AirsBeforeEpisode: 0);

    private static Datum CreateSearchResult(Series series)
    {
        string id = series.Id.ToString(CultureInfo.InvariantCulture);

        return new Datum(
            ObjectId: $"series-{id}",
            Aliases: [],
            Country: series.OriginalCountry,
            Id: $"series-{id}",
            ImageUrl: PlaceholderUri,
            series.Name,
            FirstAirDate: series.FirstAired,
            Overview: series.Overview,
            PrimaryLanguage: series.OriginalLanguage,
            PrimaryType: "series",
            Status: series.Status.Name,
            Type: "series",
            TvdbId: id,
            series.Year,
            series.Slug,
            Overviews: new Dictionary<string, string>(),
            Translations: new Dictionary<string, string>(),
            Network: "",
            RemoteIds: []);
    }
}
