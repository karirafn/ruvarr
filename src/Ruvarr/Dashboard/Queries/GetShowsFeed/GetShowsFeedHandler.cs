using System.Globalization;

using Microsoft.EntityFrameworkCore;

using Ruvarr.Abstractions;
using Ruvarr.Contracts;
using Ruvarr.Programs.Domain;
using Ruvarr.Settings;

namespace Ruvarr.Dashboard.Queries.GetShowsFeed;

internal sealed class GetShowsFeedHandler(RuvarrDbContext dbContext, TimeProvider timeProvider, ISettingsStore settingsStore)
    : IRequestHandler<GetShowsFeedQuery, ShowsFeed>
{
    internal const int WindowDays = 7;

    public async Task<ShowsFeed> Handle(GetShowsFeedQuery request, CancellationToken cancellationToken)
    {
        DateTimeOffset now = timeProvider.GetUtcNow();
        DateTime cutoff = now.UtcDateTime - TimeSpan.FromDays(WindowDays);
        DateOnly today = DashboardFormat.LocalDate(now, timeProvider.LocalTimeZone);

        IReadOnlyList<FeedDay> yourShows = await GetYourShowsAsync(cutoff, cancellationToken);
        IReadOnlyList<NewProgram> newOnRuv = await GetNewOnRuvAsync(cutoff, cancellationToken);

        return new ShowsFeed(today, yourShows, newOnRuv);
    }

    private async Task<IReadOnlyList<FeedDay>> GetYourShowsAsync(DateTime cutoff, CancellationToken cancellationToken)
    {
        List<RuvEpisode> episodes = await dbContext.Set<RuvEpisode>()
            // EF Core 11 throws when a split query's results change between its statements, which background
            // jobs writing episodes and downloads can cause; over the 7-day window a single query returns about
            // one row per episode, so splitting saves nothing.
            .AsSingleQuery()
            .Include(e => e.Program)
            .Include(e => e.TvdbEpisodes)
            .Include(e => e.DownloadQueueItems)
            .Where(e => e.Program.IsMonitored)
            .Where(e => e.Created >= cutoff)
            .ToListAsync(cancellationToken);

        TimeZoneInfo zone = timeProvider.LocalTimeZone;

        return episodes
            .GroupBy(e => DashboardFormat.LocalDate(new DateTimeOffset(DateTime.SpecifyKind(e.Created, DateTimeKind.Utc)), zone))
            .OrderByDescending(day => day.Key)
            .Select(day => new FeedDay(
                day.Key,
                [.. day
                    .GroupBy(e => e.Program.RuvId)
                    .OrderByDescending(p => p.Max(e => e.Created))
                    .ThenBy(p => p.First().Program.Name, StringComparer.CurrentCulture)
                    .Select(p => ToFeedProgram(p.First().Program, p))]))
            .ToList();
    }

    private static FeedProgram ToFeedProgram(RuvProgram program, IEnumerable<RuvEpisode> episodes) =>
        new(
            program.RuvId,
            program.Name,
            program.ImageUrl,
            [.. episodes
                .OrderByDescending(e => e.TvdbEpisodes.Count == 0 ? -1 : e.TvdbEpisodes.Max(t => t.SeasonNumber))
                .ThenByDescending(e => e.TvdbEpisodes.Count == 0 ? -1 : e.TvdbEpisodes.Max(t => t.EpisodeNumber))
                .ThenByDescending(e => e.FirstRun)
                .Select(e => new FeedEpisode(
                    e.RuvId,
                    EpisodeLabel(e),
                    e.Title,
                    e.TvdbEpisodes.Count == 0
                        ? null
                        : LibraryStatusRule.From(
                            [.. e.DownloadQueueItems.Select(d => new LibraryStatusItem(e.RuvId, d.Status, d.NextRetryAt, d.AwaitingImportSince, d.Created))],
                            e.SonarrStatus)))]);

    // One feed line per RÚV episode: a multi-episode match in one season reads as a range (S01E29–30).
    internal static string? EpisodeLabel(RuvEpisode episode)
    {
        List<TvdbEpisode> ordered = [.. episode.TvdbEpisodes.OrderBy(t => t.SeasonNumber).ThenBy(t => t.EpisodeNumber)];
        if (ordered.Count < 2 || ordered.Any(t => t.SeasonNumber != ordered[0].SeasonNumber))
        {
            return episode.SeasonEpisodeLabel;
        }

        return string.Create(
            CultureInfo.InvariantCulture,
            $"S{ordered[0].SeasonNumber:D2}E{ordered[0].EpisodeNumber:D2}–{ordered[^1].EpisodeNumber:D2}");
    }

    private async Task<IReadOnlyList<NewProgram>> GetNewOnRuvAsync(DateTime cutoff, CancellationToken cancellationToken)
    {
        var programs = await dbContext.Set<RuvProgram>()
            .Where(p => p.Created >= cutoff)
            .OrderByDescending(p => p.Created)
            .Select(p => new
            {
                p.RuvId,
                p.Name,
                p.ImageUrl,
                p.HasMultipleEpisodes,
                p.IsMovieCandidate,
                p.ForeignName,
                LatestRuntime = p.Episodes.OrderByDescending(e => e.FirstRun).Select(e => (TimeSpan?)e.Duration).FirstOrDefault(),
                MovieName = p.Movie != null ? p.Movie.Name : null,
                MovieYear = p.Movie != null ? (int?)p.Movie.Year : null,
                TmdbId = p.Movie != null ? (int?)p.Movie.TmdbId : null,
                RadarrStatus = p.Movie != null ? (RadarrMovieStatus?)p.Movie.RadarrStatus : null,
                HasSeries = p.Series != null,
                HasMovie = p.Movie != null,
                p.IsMonitored,
            })
            .ToListAsync(cancellationToken);

        bool isRadarrConfigured = settingsStore.Current.IsRadarrConfigured;

        return programs
            .Select(p => new NewProgram(
                p.RuvId,
                p.Name,
                p.ImageUrl,
                NewProgram.KindFor(p.HasMultipleEpisodes, p.IsMovieCandidate, p.HasMovie),
                NewProgram.ActionFor(p.HasSeries, p.HasMovie, p.IsMonitored, p.IsMovieCandidate, isRadarrConfigured, p.RadarrStatus),
                p.ForeignName,
                p.LatestRuntime is { } runtime ? (int)Math.Round(runtime.TotalMinutes) : null,
                p.MovieName,
                p.MovieYear,
                p.TmdbId))
            .ToList();
    }
}
