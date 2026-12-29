using Microsoft.EntityFrameworkCore;

using Ruvarr.Abstractions;
using Ruvarr.Contracts;
using Ruvarr.Extensions;
using Ruvarr.Programs.Domain;
using Ruvarr.Settings;

namespace Ruvarr.Movies.Queries.GetMovies;

internal sealed class GetMoviesHandler(RuvarrDbContext dbContext, ISettingsStore settingsStore)
    : IRequestHandler<GetMoviesQuery, IReadOnlyList<MovieSummary>>
{
    public async Task<IReadOnlyList<MovieSummary>> Handle(GetMoviesQuery request, CancellationToken cancellationToken)
    {
        // A program that holds a TMDB match stays here after RÚV re-tags it (ADR 0019).
        IQueryable<RuvProgram> movies = dbContext
            .Set<RuvProgram>()
            .Where(x => x.IsMovieCandidate || x.Movie != null);

        IQueryable<RuvProgram> query = movies;

        if (request.IsMatched is { } isMatched)
        {
            query = query.Where(x => (x.Movie != null) == isMatched);
        }

        if (request.IsFilm is { } isFilm)
        {
            query = query.Where(x => x.IsFilm == isFilm);
        }

        if (request.HasForeignName is { } hasForeignName)
        {
            query = query.Where(x => (x.ForeignName != null) == hasForeignName);
        }

        if (request.IsPendingLookup is { } isPending)
        {
            query = query.Where(x => (x.NextLookup != null) == isPending);
        }

        var rows = await query
            .IgnoreAutoIncludes()
            .Select(x => new
            {
                x.RuvId,
                x.Name,
                x.ForeignName,
                x.ImageUrl,
                x.NextLookup,
                x.Channel,
                x.Slug,
                x.IsLeftUnmatched,
                x.Created,
                TmdbTitle = x.Movie!.Name,
                TmdbYear = (int?)x.Movie.Year,
                TmdbId = (int?)x.Movie.TmdbId,
                RadarrStatus = (RadarrMovieStatus?)x.Movie.RadarrStatus,
                LatestEpisodeDuration = x.Episodes
                    .OrderByDescending(e => e.FirstRun)
                    .Select(e => (TimeSpan?)e.Duration)
                    .FirstOrDefault(),
                // Same episode as the runtime: the one with the newest first run.
                ExpiryDate = x.Episodes
                    .OrderByDescending(e => e.FirstRun)
                    .Select(e => e.ExpiryDate)
                    .FirstOrDefault(),
            })
            .ToListAsync(cancellationToken);

        // Without Radarr there is no status to show, so every Status option but All selects nothing.
        ItemsByOwner? items = settingsStore.Current.IsRadarrConfigured ? await LoadItemsAsync(movies, cancellationToken) : null;

        return [.. rows
            .OrderBy(x => x.Name, IcelandicComparer.Names)
            .ThenBy(x => x.RuvId)
            .Select(x => new MovieSummary(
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
                items is null ? null : LibraryStatusRule.From(items.For(x.RuvId, x.TmdbId), x.RadarrStatus),
                x.Channel,
                x.Slug is { } slug ? new Uri($"https://www.ruv.is/sjonvarp/spila/{Uri.EscapeDataString(slug)}/{x.RuvId}") : null,
                x.IsLeftUnmatched,
                x.Created,
                x.ExpiryDate))
            .Where(x => request.Status.Includes(x.LibraryStatus))];
    }

    // Every program matched to a movie is listed here, so the listed programs' items hold every download of each movie (ADR 0019).
    private static async Task<ItemsByOwner> LoadItemsAsync(IQueryable<RuvProgram> movies, CancellationToken cancellationToken)
    {
        var items = await movies
            .IgnoreAutoIncludes()
            .SelectMany(x => x.Episodes.SelectMany(e => e.DownloadQueueItems))
            .Select(d => new
            {
                ProgramRuvId = d.Episode.Program.RuvId,
                TmdbId = (int?)d.Episode.Program.Movie!.TmdbId,
                Item = new LibraryStatusItem(d.Episode.RuvId, d.Status, d.NextRetryAt, d.AwaitingImportSince, d.Created),
            })
            .ToListAsync(cancellationToken);

        return new ItemsByOwner(
            items.Where(x => x.TmdbId is null).ToLookup(x => x.ProgramRuvId, x => x.Item),
            items.Where(x => x.TmdbId is not null).ToLookup(x => x.TmdbId!.Value, x => x.Item));
    }

    private sealed record ItemsByOwner(ILookup<int, LibraryStatusItem> ByUnmatchedProgram, ILookup<int, LibraryStatusItem> ByMovie)
    {
        public LibraryStatusItem[] For(int programRuvId, int? tmdbId) =>
            tmdbId is { } id ? [.. ByMovie[id]] : [.. ByUnmatchedProgram[programRuvId]];
    }
}
