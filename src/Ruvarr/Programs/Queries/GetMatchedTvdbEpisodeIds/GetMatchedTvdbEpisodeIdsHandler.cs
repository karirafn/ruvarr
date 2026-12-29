using Microsoft.EntityFrameworkCore;

using Ruvarr.Abstractions;
using Ruvarr.Programs.Domain;

namespace Ruvarr.Programs.Queries.GetMatchedTvdbEpisodeIds;

/// <summary>
/// Returns the TVDB episodes of a series that RÚV episodes other than the given one are linked to, in any program
/// matched to that series. Reads the database on every call so a fresh match shows up at once.
/// </summary>
internal sealed class GetMatchedTvdbEpisodeIdsHandler(RuvarrDbContext dbContext)
    : IRequestHandler<GetMatchedTvdbEpisodeIdsQuery, IReadOnlySet<int>>
{
    public async Task<IReadOnlySet<int>> Handle(GetMatchedTvdbEpisodeIdsQuery request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        List<int> ids = await dbContext.Set<RuvProgram>()
            .AsNoTracking()
            .Where(p => p.Series != null && p.Series.TvdbId == request.TvdbSeriesId)
            .SelectMany(p => p.Episodes)
            .Where(e => e.RuvId != request.RuvId)
            .SelectMany(e => e.TvdbEpisodes)
            .Select(t => t.TvdbId)
            .Distinct()
            .ToListAsync(cancellationToken);

        return ids.ToHashSet();
    }
}
