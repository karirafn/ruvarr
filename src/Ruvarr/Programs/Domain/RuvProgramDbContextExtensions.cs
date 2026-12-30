using Microsoft.EntityFrameworkCore;

namespace Ruvarr.Programs.Domain;

internal static class RuvProgramDbContextExtensions
{
    public static async Task<RuvProgram?> FindRuvProgramAsync(
        this RuvarrDbContext dbContext,
        int ruvId,
        CancellationToken cancellationToken)
    {
        return await dbContext.Set<RuvProgram>()
            .Include(x => x.Episodes)
                .ThenInclude(x => x.TvdbEpisodes)
            .FirstOrDefaultAsync(x => x.RuvId == ruvId, cancellationToken);
    }

    /// <summary>
    /// The RÚV episodes of every program matched to the movie with <paramref name="tmdbId"/>, with their programs and
    /// download items.
    /// </summary>
    public static async Task<List<RuvEpisode>> LoadMovieEpisodesAsync(
        this RuvarrDbContext dbContext,
        int tmdbId,
        CancellationToken cancellationToken)
    {
        return await dbContext.Set<RuvEpisode>()
            .Include(x => x.Program)
            .Include(x => x.DownloadQueueItems)
            .Where(x => x.Program.Movie != null && x.Program.Movie.TmdbId == tmdbId)
            .ToListAsync(cancellationToken);
    }

    /// <summary>
    /// The episodes that may be another version of <paramref name="episode"/>, itself included: those of its movie, or
    /// those sharing a TVDB link with it. Loaded with their programs, TVDB links and download items.
    /// </summary>
    public static async Task<List<RuvEpisode>> LoadVersionsAsync(
        this RuvarrDbContext dbContext,
        RuvEpisode episode,
        CancellationToken cancellationToken)
    {
        if (episode.Program.Movie is { } movie)
        {
            return await dbContext.LoadMovieEpisodesAsync(movie.TmdbId, cancellationToken);
        }

        List<int> tvdbIds = [.. episode.TvdbEpisodes.Select(x => x.TvdbId)];

        return await dbContext.Set<RuvEpisode>()
            .Include(x => x.Program)
            .Include(x => x.TvdbEpisodes)
            .Include(x => x.DownloadQueueItems)
            .Where(x => x.TvdbEpisodes.Any(link => tvdbIds.Contains(link.TvdbId)))
            .AsSplitQuery()
            .ToListAsync(cancellationToken);
    }
}