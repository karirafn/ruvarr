using Microsoft.EntityFrameworkCore;

using Ruvarr.Abstractions;
using Ruvarr.Contracts;
using Ruvarr.Programs.Domain;
using Ruvarr.Settings;

namespace Ruvarr.Programs.Queries.GetProgram;

internal sealed class GetProgramHandler(RuvarrDbContext dbContext, ISettingsStore settingsStore) : IRequestHandler<GetProgramQuery, ProgramSummary?>
{
    public async Task<ProgramSummary?> Handle(GetProgramQuery request, CancellationToken cancellationToken)
    {
        var projected = await dbContext.Set<RuvProgram>()
            .IgnoreAutoIncludes()
            .Where(x => x.RuvId == request.ProgramRuvId)
            .Select(x => new
            {
                x.Channel,
                x.Name,
                x.ForeignName,
                x.RuvId,
                x.Slug,
                x.IsMonitored,
                x.HasMissingEpisodes,
                SeriesName = x.Series!.Name,
                SeriesSlug = x.Series.Slug,
                SeriesTvdbId = (int?)x.Series.TvdbId,
                SeriesSonarrTitleSlug = x.Series.SonarrTitleSlug,
                HasSeries = x.Series != null,
                x.ImageUrl,
                x.Description,
                EpisodeCount = x.Episodes.Count,
                EpisodeTitles = x.Episodes.Select(e => e.Title).ToList(),
                HasAnyEpisodes = x.Episodes.Any(),
                AllEpisodesMatched = x.Episodes.All(e => e.TvdbEpisodes.Count > 0),
                AnyEpisodeMatched = x.Episodes.Any(e => e.TvdbEpisodes.Count > 0),
                HasMovie = x.Movie != null,
                MovieTmdbId = (int?)x.Movie!.TmdbId,
                TmdbTitle = x.Movie.Name,
                TmdbYear = (int?)x.Movie.Year,
                MovieRadarrStatus = (RadarrMovieStatus?)x.Movie.RadarrStatus,
                MovieIsInRadarr = (bool?)x.Movie.IsInRadarr,
                x.ManualSeasons,
                x.IsMovieCandidate,
                x.IsLeftUnmatched,
                LatestEpisodeDuration = x.Episodes
                    .OrderByDescending(e => e.FirstRun)
                    .Select(e => (TimeSpan?)e.Duration)
                    .FirstOrDefault(),
            })
            .FirstOrDefaultAsync(cancellationToken);

        if (projected is null)
        {
            return null;
        }

        ParsedSeason? parsedSeason = RuvProgram.ParseSeason(projected.Name, projected.ForeignName);
        EpisodeMatchStatus matchStatus = DeriveEpisodeMatchStatus(
            projected.HasSeries, projected.HasAnyEpisodes, projected.AllEpisodesMatched, projected.AnyEpisodeMatched);

        RuvarrSettings settings = settingsStore.Current;
        bool isMovie = projected.HasMovie || projected.IsMovieCandidate;
        LibraryStatusView? libraryStatus = isMovie && settings.IsRadarrConfigured
            ? LibraryStatusRule.From(await LoadMovieItemsAsync(request.ProgramRuvId, projected.MovieTmdbId, cancellationToken), projected.MovieRadarrStatus)
            : null;

        return new ProgramSummary(
            projected.Channel,
            projected.Name,
            projected.RuvId,
            projected.IsMonitored,
            projected.HasMissingEpisodes,
            projected.SeriesName,
            projected.SeriesSlug != null ? new Uri($"https://www.thetvdb.com/series/{Uri.EscapeDataString(projected.SeriesSlug)}") : null,
            projected.SeriesTvdbId,
            projected.Slug != null ? new Uri($"https://www.ruv.is/sjonvarp/spila/{Uri.EscapeDataString(projected.Slug)}/{projected.RuvId}") : null,
            matchStatus,
            projected.ImageUrl,
            projected.HasMovie,
            projected.Description,
            projected.EpisodeCount,
            projected.ManualSeasons?.Numbers ?? [],
            parsedSeason?.Token,
            parsedSeason?.Number,
            projected.IsMovieCandidate,
            projected.ForeignName,
            projected.LatestEpisodeDuration is TimeSpan duration ? (int)Math.Round(duration.TotalMinutes) : null,
            projected.MovieTmdbId,
            projected.TmdbTitle,
            projected.TmdbYear,
            projected.MovieRadarrStatus,
            libraryStatus,
            !isMovie && settings.IsSonarrConfigured && projected.SeriesSonarrTitleSlug is { } titleSlug
                ? ArrLinks.SonarrSeries(settings.SonarrBaseAddress, titleSlug)
                : null,
            isMovie && settings.IsRadarrConfigured && projected.MovieIsInRadarr == true && projected.MovieTmdbId is { } tmdbId
                ? ArrLinks.RadarrMovie(settings.RadarrBaseAddress, tmdbId)
                : null,
            StatedSeasonLength: RuvProgram.StatedSeasonLengthOf(projected.EpisodeTitles),
            IsLeftUnmatched: projected.IsLeftUnmatched);
    }

    // The downloads of every program matched to the same movie count (ADR 0019).
    private async Task<LibraryStatusItem[]> LoadMovieItemsAsync(int programRuvId, int? tmdbId, CancellationToken cancellationToken)
    {
        IQueryable<RuvProgram> programs = dbContext.Set<RuvProgram>().IgnoreAutoIncludes();
        programs = tmdbId is { } id
            ? programs.Where(x => x.Movie!.TmdbId == id)
            : programs.Where(x => x.RuvId == programRuvId);

        return await programs
            .SelectMany(x => x.Episodes.SelectMany(e => e.DownloadQueueItems))
            .Select(d => new LibraryStatusItem(d.Episode.RuvId, d.Status, d.NextRetryAt, d.AwaitingImportSince, d.Created))
            .ToArrayAsync(cancellationToken);
    }

    private static EpisodeMatchStatus DeriveEpisodeMatchStatus(bool hasSeries, bool hasAnyEpisodes, bool allEpisodesMatched, bool anyEpisodeMatched)
    {
        if (!hasSeries || !hasAnyEpisodes || !anyEpisodeMatched)
        {
            return EpisodeMatchStatus.NoneMatched;
        }

        return allEpisodesMatched ? EpisodeMatchStatus.FullyMatched : EpisodeMatchStatus.PartiallyMatched;
    }
}