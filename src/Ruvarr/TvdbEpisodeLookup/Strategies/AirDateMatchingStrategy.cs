using Ruvarr.Abstractions;
using Ruvarr.Infrastructure.Tvdb;
using Ruvarr.Infrastructure.Tvdb.Models;
using Ruvarr.Programs.Domain;

namespace Ruvarr.TvdbEpisodeLookup.Strategies;

/// <summary>
/// Only for series on RÚV: TVDB dates those by RÚV's own broadcasts, and foreign series by their original broadcast abroad.
/// </summary>
internal sealed class AirDateMatchingStrategy(
    ITvdbClient tvdb,
    ILogger<AirDateMatchingStrategy> logger) : IEpisodeMatchingStrategy
{
    public async Task MatchAsync(EpisodeMatchingContext context, CancellationToken cancellationToken)
    {
        // Cheapest checks first: the dates need no request, the titles are mostly cached, the network is always requested.
        List<(RuvEpisode Episode, Episode TvdbEpisode)> selections = SelectByFirstRunDate(context);

        if (selections.Count == 0)
        {
            return;
        }

        // Titles of already linked episodes count too: a RÚV title that fits one of them contradicts the date.
        IReadOnlyList<IslTitle> titles = await context.IslTitles.GetAsync(tvdb, context.SeriesData.Episodes, cancellationToken);
        SeasonConstraint constraint = context.SeasonConstraint;
        selections.RemoveAll(x => !constraint.AllowsAmong(IslTitleLookup.CandidatesFor(x.Episode, titles), x.TvdbEpisode));

        if (selections.Count == 0 || !await IsOnRuvAsync(context.SeriesData.Series, cancellationToken))
        {
            return;
        }

        foreach ((RuvEpisode episode, Episode tvdbEpisode) in selections)
        {
            episode.Match(tvdbEpisode.Id, tvdbEpisode.SeasonNumber, tvdbEpisode.Number, context.SonarrStatuses, MatchOrigin.Automatic, tvdbEpisode.NameTranslations.Contains("isl"));
            logger.LogInformation(
                "Matched RÚV episode {Episode} with TVDB episode '{TvdbSeries}' S{TvdbSeason:D2}E{TvdbEpisode:D2} '{TvdbEpisodeName}' via air date {AirDate}",
                episode.ToString(),
                context.SeriesData.Series.Name,
                tvdbEpisode.SeasonNumber,
                tvdbEpisode.Number,
                tvdbEpisode.Name,
                tvdbEpisode.Aired);
        }
    }

    private static List<(RuvEpisode Episode, Episode TvdbEpisode)> SelectByFirstRunDate(EpisodeMatchingContext context)
    {
        HashSet<int> linkedIds = [.. context.Program.Episodes.SelectMany(x => x.TvdbEpisodes).Select(x => x.TvdbId)];
        ILookup<DateOnly?, Episode> airedOn = context.SeriesData.Episodes
            .Where(x => x.SeasonNumber > 0)
            .ToLookup(x => x.AiredDate());
        SeasonConstraint constraint = context.SeasonConstraint;

        List<(RuvEpisode Episode, Episode TvdbEpisode)> selections = [];
        foreach (IGrouping<DateOnly, RuvEpisode> firstRuns in context.Program.Episodes.GroupBy(x => x.FirstRunDate))
        {
            if (firstRuns.ToList() is [{ TvdbEpisodes.Count: 0, IsLeftUnmatched: false } episode]
                && airedOn[firstRuns.Key].ToList() is [Episode tvdbEpisode]
                && !linkedIds.Contains(tvdbEpisode.Id)
                && constraint.Allows(tvdbEpisode))
            {
                selections.Add((episode, tvdbEpisode));
            }
        }

        return selections;
    }

    private async Task<bool> IsOnRuvAsync(Series series, CancellationToken cancellationToken)
    {
        Result<SeriesNetworks> result = await tvdb.GetSeriesNetworksAsync(series.Id, cancellationToken);

        return result.Match(
            networks => networks.IsRuv,
            error =>
            {
                logger.LogWarning(
                    "TVDB network request for series {Series} failed ({ErrorCode}); matching nothing by air date",
                    series.Name,
                    error.Code);
                return false;
            });
    }
}
