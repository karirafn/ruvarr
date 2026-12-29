using System.Runtime.CompilerServices;

using Microsoft.EntityFrameworkCore;

using Ruvarr.Abstractions;
using Ruvarr.Contracts;
using Ruvarr.Extensions;
using Ruvarr.Programs.Domain;

namespace Ruvarr.Programs.Queries.GetPrograms;

internal sealed class GetProgramsHandler(RuvarrDbContext dbContext) : IStreamingRequestHandler<GetProgramsQuery, ProgramSummary>
{
    public async IAsyncEnumerable<ProgramSummary> Handle(GetProgramsQuery request, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var rows = await dbContext
            .Set<RuvProgram>()
            .Where(x => x.HasMultipleEpisodes)
            .ApplyFilters(request)
            .IgnoreAutoIncludes()
            .Select(x => new
            {
                x.Channel,
                x.Name,
                x.ForeignName,
                x.ImageUrl,
                x.NextLookup,
                x.RuvId,
                x.Slug,
                x.IsMonitored,
                x.HasMissingEpisodes,
                SeriesName = x.Series!.Name,
                SeriesSlug = x.Series.Slug,
                SeriesTvdbId = (int?)x.Series.TvdbId,
                HasSeries = x.Series != null,
                EpisodeCount = x.Episodes.Count,
                HasAnyEpisodes = x.Episodes.Any(),
                AllEpisodesMatched = x.Episodes.All(e => e.TvdbEpisodes.Count > 0),
                AnyEpisodeMatched = x.Episodes.Any(e => e.TvdbEpisodes.Count > 0),
                HasMovie = x.Movie != null,
                MovieTmdbId = (int?)x.Movie!.TmdbId,
                x.ManualSeasons,
                x.IsMovieCandidate,
                x.IsLeftUnmatched,
                x.Created,
            })
            .ToListAsync(cancellationToken);

        foreach (var x in rows.OrderBy(r => r.Name, IcelandicComparer.Names).ThenBy(r => r.RuvId))
        {
            ParsedSeason? parsedSeason = RuvProgram.ParseSeason(x.Name, x.ForeignName);
            yield return new ProgramSummary(
                x.Channel,
                x.Name,
                x.RuvId,
                x.IsMonitored,
                x.HasMissingEpisodes,
                x.SeriesName,
                x.SeriesSlug is { } seriesSlug ? new Uri($"https://www.thetvdb.com/series/{Uri.EscapeDataString(seriesSlug)}") : null,
                x.SeriesTvdbId,
                x.Slug is { } programSlug ? new Uri($"https://www.ruv.is/sjonvarp/spila/{Uri.EscapeDataString(programSlug)}/{x.RuvId}") : null,
                DeriveEpisodeMatchStatus(x.HasSeries, x.HasAnyEpisodes, x.AllEpisodesMatched, x.AnyEpisodeMatched),
                x.ImageUrl,
                x.HasMovie,
                null,
                x.EpisodeCount,
                x.ManualSeasons?.Numbers ?? [],
                parsedSeason?.Token,
                parsedSeason?.Number,
                x.IsMovieCandidate,
                x.ForeignName,
                null,
                x.MovieTmdbId,
                NextLookup: x.NextLookup,
                IsLeftUnmatched: x.IsLeftUnmatched,
                Created: x.Created);
        }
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