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
    /// The RÚV episodes of every program matched to the movie with <paramref name="tmdbId"/>, with their download items.
    /// </summary>
    public static async Task<List<RuvEpisode>> LoadMovieEpisodesAsync(
        this RuvarrDbContext dbContext,
        int tmdbId,
        CancellationToken cancellationToken)
    {
        return await dbContext.Set<RuvEpisode>()
            .Include(x => x.DownloadQueueItems)
            .Where(x => x.Program.Movie != null && x.Program.Movie.TmdbId == tmdbId)
            .ToListAsync(cancellationToken);
    }
}