using Microsoft.EntityFrameworkCore;

using Ruvarr.Programs.Domain;

namespace Ruvarr.Activity;

internal readonly record struct RefreshChanges(
    int SeriesFound,
    int NewEpisodes,
    int NewMatches,
    int MatchesCleared,
    int EpisodesRemoved)
{
    public static RefreshChanges None { get; }

    public static RefreshChanges operator +(RefreshChanges left, RefreshChanges right) => new(
        left.SeriesFound + right.SeriesFound,
        left.NewEpisodes + right.NewEpisodes,
        left.NewMatches + right.NewMatches,
        left.MatchesCleared + right.MatchesCleared,
        left.EpisodesRemoved + right.EpisodesRemoved);
}

// What a refresh can change about one program: its TVDB series and, per RÚV episode id, the TVDB
// episodes it links to.
internal sealed class ProgramRefreshState(bool hasSeries, IReadOnlyDictionary<string, IReadOnlySet<int>> tvdbIdsByEpisode)
{
    public bool HasSeries { get; } = hasSeries;

    public IReadOnlyDictionary<string, IReadOnlySet<int>> TvdbIdsByEpisode { get; } = tvdbIdsByEpisode;

    // Null when the program is not in the database.
    public static async Task<ProgramRefreshState?> ReadAsync(IServiceScopeFactory scopeFactory, int ruvId, CancellationToken cancellationToken)
    {
        await using AsyncServiceScope scope = scopeFactory.CreateAsyncScope();
        RuvarrDbContext dbContext = scope.ServiceProvider.GetRequiredService<RuvarrDbContext>();
        RuvProgram? program = await dbContext.Set<RuvProgram>()
            .AsNoTracking()
            .Include(x => x.Series)
            .Include(x => x.Episodes)
                .ThenInclude(x => x.TvdbEpisodes)
            .Where(x => x.RuvId == ruvId)
            .FirstOrDefaultAsync(cancellationToken);

        return program is null
            ? null
            : new ProgramRefreshState(
                program.Series is not null,
                program.Episodes.ToDictionary(
                    e => e.RuvId,
                    e => (IReadOnlySet<int>)e.TvdbEpisodes.Select(t => t.TvdbId).ToHashSet(),
                    StringComparer.Ordinal));
    }

    public RefreshChanges ChangesTo(ProgramRefreshState after)
    {
        ArgumentNullException.ThrowIfNull(after);

        int newMatches = 0;
        int matchesCleared = 0;
        foreach ((string episodeId, IReadOnlySet<int> linksAfter) in after.TvdbIdsByEpisode)
        {
            if (!TvdbIdsByEpisode.TryGetValue(episodeId, out IReadOnlySet<int>? linksBefore))
            {
                continue;
            }

            if (linksAfter.Count > 0 && !linksAfter.SetEquals(linksBefore))
            {
                newMatches++;
            }
            else if (linksBefore.Count > 0 && linksAfter.Count == 0)
            {
                matchesCleared++;
            }
        }

        return new RefreshChanges(
            SeriesFound: !HasSeries && after.HasSeries ? 1 : 0,
            NewEpisodes: after.TvdbIdsByEpisode.Keys.Count(id => !TvdbIdsByEpisode.ContainsKey(id)),
            NewMatches: newMatches,
            MatchesCleared: matchesCleared,
            EpisodesRemoved: TvdbIdsByEpisode.Keys.Count(id => !after.TvdbIdsByEpisode.ContainsKey(id)));
    }
}
