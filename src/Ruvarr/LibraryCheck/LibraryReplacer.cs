using Microsoft.EntityFrameworkCore;

using Ruvarr.Abstractions;
using Ruvarr.Downloads.Domain;
using Ruvarr.Infrastructure.Sonarr;
using Ruvarr.Infrastructure.Sonarr.Models;
using Ruvarr.Programs.Domain;

namespace Ruvarr.LibraryCheck;

/// <summary>
/// Queues a download for each confirmed row whose file is unchanged since the check. Sonarr's ManualImport then
/// replaces the library file; Sonarr deletes the old one or moves it to its recycle bin if one is set (ADR 0018). Ruvarr never writes there itself.
/// </summary>
internal sealed class LibraryReplacer(
    RuvarrDbContext dbContext,
    ISonarrClient sonarr,
    ILogger<LibraryReplacer> logger)
{
    public async Task<LibraryReplaceOutcome> ReplaceAsync(IReadOnlyCollection<LibraryCheckRow> rows, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(rows);

        List<string> ruvIds = [.. rows.Select(r => r.EpisodeRuvId)];
        Dictionary<string, RuvEpisode> episodes = await dbContext.Set<RuvEpisode>()
            .Where(e => ruvIds.Contains(e.RuvId))
            .Include(e => e.Program)
            .Include(e => e.DownloadQueueItems)
            .ToDictionaryAsync(e => e.RuvId, cancellationToken);

        List<LibraryCheckRow> queued = [];
        int unreadable = 0;
        foreach (IGrouping<int, LibraryCheckRow> series in rows.GroupBy(r => r.SonarrSeriesId))
        {
            Result<IReadOnlyList<SonarrEpisode>> sonarrEpisodes = await sonarr.GetEpisodesAsync(series.Key, cancellationToken);
            if (sonarrEpisodes.IsFailure)
            {
                logger.LogWarning("Sonarr episode read for series {SeriesId} failed ({ErrorCode}); skipping its replacements", series.Key, sonarrEpisodes.Error.Code);
                unreadable += series.Count();
                continue;
            }

            List<RuvEpisode> linkedEpisodes = await LinkedEpisodesAsync([.. series], sonarrEpisodes.FromResult(), cancellationToken);
            foreach (LibraryCheckRow row in series)
            {
                if (!episodes.TryGetValue(row.EpisodeRuvId, out RuvEpisode? episode)
                    || LibraryCheckRule.HasDownloadUnderway(episode.DownloadQueueItems)
                    || !IsUnchanged(row, sonarrEpisodes.FromResult())
                    || IsDownloadUnderwayFor(row, linkedEpisodes, sonarrEpisodes.FromResult()))
                {
                    continue;
                }

                dbContext.Set<DownloadQueueItem>().Add(
                    DownloadQueueItem.CreateLibraryReplacement(episode, importUntrimmed: row.Reason != LibraryCheckReason.Leftovers));
                logger.LogInformation("Downloading {Episode} again to replace its library file", episode.ToString());
                queued.Add(row);
            }
        }

        await dbContext.SaveChangesAsync(cancellationToken);
        return new LibraryReplaceOutcome(queued, rows.Count - queued.Count - unreadable, unreadable);
    }

    private async Task<List<RuvEpisode>> LinkedEpisodesAsync(
        IReadOnlyCollection<LibraryCheckRow> rows, IReadOnlyList<SonarrEpisode> sonarrEpisodes, CancellationToken cancellationToken)
    {
        List<int> tvdbIds = [.. rows.SelectMany(r => TvdbIdsOf(r, sonarrEpisodes)).Distinct()];
        return await dbContext.Set<RuvEpisode>()
            .Where(e => e.Program.Series != null && e.Program.Movie == null)
            .Where(e => e.TvdbEpisodes.Any(link => tvdbIds.Contains(link.TvdbId)))
            .Include(e => e.TvdbEpisodes)
            .Include(e => e.DownloadQueueItems)
            .AsSplitQuery()
            .ToListAsync(cancellationToken);
    }

    private static bool IsDownloadUnderwayFor(
        LibraryCheckRow row, IEnumerable<RuvEpisode> linkedEpisodes, IReadOnlyList<SonarrEpisode> sonarrEpisodes)
    {
        HashSet<int> tvdbIds = [.. TvdbIdsOf(row, sonarrEpisodes)];
        return linkedEpisodes
            .Where(e => e.TvdbEpisodes.Any(link => tvdbIds.Contains(link.TvdbId)))
            .Any(e => LibraryCheckRule.HasDownloadUnderway(e.DownloadQueueItems));
    }

    private static IEnumerable<int> TvdbIdsOf(LibraryCheckRow row, IEnumerable<SonarrEpisode> sonarrEpisodes) => sonarrEpisodes
        .Where(e => e.TvdbId != 0 && e.EpisodeFile?.Id == row.EpisodeFileId)
        .Select(e => e.TvdbId);

    private static bool IsUnchanged(LibraryCheckRow row, IReadOnlyList<SonarrEpisode> sonarrEpisodes) =>
        row.SonarrEpisodeIds.All(id => sonarrEpisodes.FirstOrDefault(e => e.Id == id) is
        {
            HasFile: true,
            EpisodeFile: { } file,
        } && file.Id == row.EpisodeFileId && file.MediaInfo?.RunTimeSeconds == row.LibrarySeconds);
}

/// <summary>What confirming did: the rows it queued, how many it skipped because the file or its downloads changed, and how many because Sonarr's episodes couldn't be read.</summary>
internal sealed record LibraryReplaceOutcome(IReadOnlyList<LibraryCheckRow> Rows, int ChangedCount, int UnreadableCount);
