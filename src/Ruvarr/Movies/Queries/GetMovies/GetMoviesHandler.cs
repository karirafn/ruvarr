using Microsoft.EntityFrameworkCore;

using Ruvarr.Abstractions;
using Ruvarr.Contracts;
using Ruvarr.Programs.Domain;

namespace Ruvarr.Movies.Queries.GetMovies;

internal sealed class GetMoviesHandler(RuvarrDbContext dbContext) : IRequestHandler<GetMoviesQuery, IReadOnlyList<MovieSummary>>
{
    public async Task<IReadOnlyList<MovieSummary>> Handle(GetMoviesQuery request, CancellationToken cancellationToken)
    {
        // A program that holds a TMDB match stays here after RÚV re-tags it (ADR 0019).
        IQueryable<RuvProgram> query = dbContext
            .Set<RuvProgram>()
            .Where(x => x.IsMovieCandidate || x.Movie != null);

        if (request.IsMatched is { } isMatched)
        {
            query = query.Where(x => (x.Movie != null) == isMatched);
        }

        if (request.RadarrStatus is { } radarrStatus)
        {
            query = query.Where(x => x.Movie != null && x.Movie.RadarrStatus == radarrStatus);
        }

        if (request.IsPendingLookup is { } isPending)
        {
            query = query.Where(x => (x.NextLookup != null) == isPending);
        }

        var rows = await query
            .IgnoreAutoIncludes()
            .OrderBy(x => x.Name)
            .Select(x => new
            {
                x.RuvId,
                x.Name,
                x.ForeignName,
                x.ImageUrl,
                x.NextLookup,
                TmdbTitle = x.Movie!.Name,
                TmdbYear = (int?)x.Movie.Year,
                TmdbId = (int?)x.Movie.TmdbId,
                RadarrStatus = (RadarrMovieStatus?)x.Movie.RadarrStatus,
                LatestEpisodeDuration = x.Episodes
                    .OrderByDescending(e => e.FirstRun)
                    .Select(e => (TimeSpan?)e.Duration)
                    .FirstOrDefault(),
                LatestDownload = x.Episodes
                    .SelectMany(e => e.DownloadQueueItems)
                    .OrderByDescending(d => d.Created)
                    .Select(d => new { EpisodeRuvId = d.Episode.RuvId, d.Status, d.NextRetryAt, d.Downloaded })
                    .FirstOrDefault(),
            })
            .ToListAsync(cancellationToken);

        return [.. rows.Select(x => new MovieSummary(
            x.RuvId,
            x.Name,
            x.ForeignName,
            x.LatestEpisodeDuration is TimeSpan duration ? (int)Math.Round(duration.TotalMinutes) : null,
            x.ImageUrl,
            x.TmdbTitle,
            x.TmdbYear,
            x.TmdbId,
            x.NextLookup,
            x.RadarrStatus,
            x.LatestDownload is { } download
                ? new MovieDownloadSummary(
                    download.EpisodeRuvId,
                    download.Status,
                    download.NextRetryAt,
                    download.Downloaded,
                    download.Status is DownloadQueueStatus.Failed or DownloadQueueStatus.Exhausted)
                : null))];
    }
}
