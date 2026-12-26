using Microsoft.EntityFrameworkCore;

using Ruvarr.Abstractions;
using Ruvarr.Downloads.Domain;
using Ruvarr.Downloads.MisplacedFiles;
using Ruvarr.Infrastructure.FFmpeg;
using Ruvarr.Infrastructure.Ruv;
using Ruvarr.Infrastructure.Sonarr;
using Ruvarr.Infrastructure.Sonarr.Models;
using Ruvarr.Programs.Domain;

namespace Ruvarr.LibraryCheck;

/// <summary>
/// Compares Sonarr's files with RÚV's streams. <see cref="ListFilesAsync"/> reads Ruvarr and Sonarr once;
/// <see cref="CheckAsync"/> then reads RÚV for one file at a time.
/// </summary>
internal sealed class LibraryChecker(
    RuvarrDbContext dbContext,
    ISonarrClient sonarr,
    IRuvStreamInspector streamInspector,
    IFfmpegService ffmpeg,
    LibraryCheckFrames frames,
    ILogger<LibraryChecker> logger)
{
    /// <summary>The library files linked to RÚV episodes, leaving out misplaced files and files Sonarr can't time.</summary>
    public async Task<Result<IReadOnlyList<LibraryFile>>> ListFilesAsync(CancellationToken cancellationToken)
    {
        List<RuvProgram> programs = await dbContext.Set<RuvProgram>()
            .Where(p => p.Series != null && p.Movie == null)
            .Where(p => p.Episodes.Any(e => e.TvdbEpisodes.Count > 0))
            .Include(p => p.Episodes)
                .ThenInclude(e => e.TvdbEpisodes)
            .Include(p => p.Episodes)
                .ThenInclude(e => e.DownloadQueueItems)
            .AsSplitQuery()
            .ToListAsync(cancellationToken);

        if (programs.Count == 0)
        {
            return new Result<IReadOnlyList<LibraryFile>>([]);
        }

        Result<IReadOnlyList<Series>> seriesResult = await sonarr.GetSeriesAsync(cancellationToken);
        if (seriesResult.IsFailure)
        {
            return new Result<IReadOnlyList<LibraryFile>>(seriesResult.Error);
        }

        List<LibraryFile> files = [];
        foreach (IGrouping<int, RuvProgram> series in programs.GroupBy(p => p.Series!.TvdbId))
        {
            if (seriesResult.FromResult().FirstOrDefault(s => s.TvdbId == series.Key) is not { } match)
            {
                continue;
            }

            Result<IReadOnlyList<SonarrEpisode>> episodesResult = await sonarr.GetEpisodesAsync(match.Id, cancellationToken);
            if (episodesResult.IsFailure)
            {
                return new Result<IReadOnlyList<LibraryFile>>(episodesResult.Error);
            }

            files.AddRange(FilesOf(match.Id, [.. series.SelectMany(p => p.Episodes)], episodesResult.FromResult()));
        }

        return new Result<IReadOnlyList<LibraryFile>>(files);
    }

    /// <summary>The row to propose for the file, or null when it is left alone or RÚV can't be read.</summary>
    public async Task<LibraryCheckRow?> CheckAsync(LibraryFile file, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(file);

        List<LibraryCheckCandidate> readable = [];
        foreach (RuvEpisode episode in file.Episodes)
        {
            if (await streamInspector.ReadStreamDurationAsync(episode.Uri, cancellationToken) is { } streamSeconds)
            {
                readable.Add(new LibraryCheckCandidate(episode, streamSeconds));
            }
        }

        if (LibraryCheckRule.Choose(readable, file.LibrarySeconds) is not { } chosen
            || LibraryCheckRule.HasDownloadUnderway(chosen.Episode.DownloadQueueItems))
        {
            return null;
        }

        RuvEpisode ruvEpisode = chosen.Episode;
        LibraryCheckLengths lengths = new(ruvEpisode.Duration.TotalSeconds, chosen.StreamSeconds, file.LibrarySeconds);
        bool missingPicture = LibraryCheckRule.HasMissingPicture(
            lengths, file.ReleaseGroup, LibraryCheckRule.IsCutByOldTrimming(ruvEpisode.DownloadQueueItems));

        if (!missingPicture && !LibraryCheckRule.HasLeftoverLength(lengths))
        {
            return null;
        }

        // A file is never replaced by a sharper one's lower-resolution copy; unknown on either side counts as lower.
        StreamFormat format = await streamInspector.ReadStreamFormatAsync(ruvEpisode.Uri, cancellationToken);
        int? libraryRank = file.Dimensions is { } dimensions ? StreamFormat.FromVariant(dimensions, null).ResolutionRank : null;
        if (format.ResolutionRank is not { } ruvRank || libraryRank is not { } fileRank || ruvRank < fileRank)
        {
            return null;
        }

        if (!LibraryCheckRule.NeedsMeasuring(lengths, missingPicture))
        {
            return LibraryCheckRule.Decide(lengths, missingPicture, null) is { } unmeasured
                ? RowOf(file, ruvEpisode, unmeasured, null)
                : null;
        }

        string workFolder = frames.NewWorkFolder();
        try
        {
            if (await MeasureWithFramesAsync(ruvEpisode, workFolder, cancellationToken) is not { } edges
                || LibraryCheckRule.Decide(lengths, missingPicture, edges.Measurements) is not { } finding)
            {
                return null;
            }

            return RowOf(file, ruvEpisode, finding, edges);
        }
        finally
        {
            frames.DeleteFolder(workFolder);
        }
    }

    // A failed picture output fails the whole FFmpeg command, so the stream is measured again without it.
    private async Task<EdgeFrames?> MeasureWithFramesAsync(RuvEpisode episode, string workFolder, CancellationToken cancellationToken)
    {
        try
        {
            return await ffmpeg.MeasureEdgesWithFramesAsync(episode.Uri, workFolder, cancellationToken);
        }
        catch (Exception ex) when (ex is FfmpegProcessException or IOException && !cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Could not take the pictures of {Episode}; measuring it without them", episode.ToString());
        }
        catch (TimeoutException ex) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Could not read RÚV's stream of {Episode}; leaving it out of the library check", episode.ToString());
            return null;
        }

        return await MeasureAsync(episode, cancellationToken) is { } measurements
            ? new EdgeFrames(measurements, WindowFrames.None, WindowFrames.None)
            : null;
    }

    private async Task<EdgeMeasurements?> MeasureAsync(RuvEpisode episode, CancellationToken cancellationToken)
    {
        try
        {
            return await ffmpeg.MeasureEdgesAsync(episode.Uri, cancellationToken);
        }
        catch (Exception ex) when (ex is FfmpegProcessException or TimeoutException && !cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Could not read RÚV's stream of {Episode}; leaving it out of the library check", episode.ToString());
            return null;
        }
    }

    private LibraryCheckRow RowOf(LibraryFile file, RuvEpisode ruvEpisode, LibraryCheckFinding finding, EdgeFrames? edges) => new(
        ruvEpisode.RuvId,
        ruvEpisode.Program.RuvId,
        ruvEpisode.Program.Name,
        ruvEpisode.SeasonEpisodeLabel ?? string.Empty,
        ruvEpisode.Title,
        finding.StartCut,
        finding.EndCut,
        finding.RepairsMissingPicture,
        ruvEpisode.ExpiryDate,
        file.SonarrSeriesId,
        file.SonarrEpisodeIdsOf(ruvEpisode),
        file.EpisodeFileId,
        file.LibrarySeconds,
        finding.StartCut is { } startCut && edges is not null ? Keep(edges.Start, CutFrameTimes.OfStart(startCut)) : null,
        finding.EndCut is { } endCut && edges is not null ? Keep(edges.End, CutFrameTimes.OfEnd(endCut)) : null);

    private CutFrames Keep(WindowFrames window, FrameTimes times) =>
        new(frames.Keep(window.Nearest(times.Removed)), frames.Keep(window.Nearest(times.Kept)));

    private static IEnumerable<LibraryFile> FilesOf(int sonarrSeriesId, List<RuvEpisode> episodes, IReadOnlyList<SonarrEpisode> sonarrEpisodes)
    {
        List<DownloadQueueItem> items = [.. episodes.SelectMany(e => e.DownloadQueueItems)];
        IReadOnlySet<int> misplaced = MisplacedFileOrder.MisplacedEpisodeFileIds(episodes, items, sonarrEpisodes);
        Dictionary<int, SonarrEpisode> byTvdbId = sonarrEpisodes
            .Where(e => e.TvdbId != 0)
            .GroupBy(e => e.TvdbId)
            .ToDictionary(g => g.Key, g => g.First());

        Dictionary<int, (SonarrEpisodeFile File, Dictionary<RuvEpisode, IReadOnlyList<int>> Episodes)> byFile = [];
        foreach (RuvEpisode episode in episodes.Where(e => e.TvdbEpisodes.Count > 0))
        {
            List<SonarrEpisode> linked = [.. episode.TvdbEpisodes
                .Select(link => byTvdbId.GetValueOrDefault(link.TvdbId))
                .OfType<SonarrEpisode>()];

            // Every linked episode must hold the same one file, or there is no single file to compare.
            if (linked.Count != episode.TvdbEpisodes.Count
                || linked.Any(e => !e.HasFile || e.EpisodeFile is null)
                || linked.Select(e => e.EpisodeFile!.Id).Distinct().Count() != 1)
            {
                continue;
            }

            SonarrEpisodeFile file = linked[0].EpisodeFile!;
            if (misplaced.Contains(file.Id))
            {
                continue;
            }

            if (!byFile.TryGetValue(file.Id, out (SonarrEpisodeFile File, Dictionary<RuvEpisode, IReadOnlyList<int>> Episodes) entry))
            {
                entry = (file, []);
                byFile[file.Id] = entry;
            }

            entry.Episodes[episode] = [.. linked.Select(e => e.Id)];
        }

        foreach ((SonarrEpisodeFile file, Dictionary<RuvEpisode, IReadOnlyList<int>> linkedEpisodes) in byFile.Values)
        {
            if (file.MediaInfo?.RunTimeSeconds is not { } seconds)
            {
                continue;
            }

            yield return new LibraryFile(sonarrSeriesId, file.Id, seconds, file.MediaInfo.Dimensions, file.ReleaseGroup, linkedEpisodes);
        }
    }
}

/// <summary>A Sonarr episode file and the RÚV episodes linked to it, each with the Sonarr episodes it names.</summary>
internal sealed class LibraryFile(
    int sonarrSeriesId,
    int episodeFileId,
    int librarySeconds,
    (int Width, int Height)? dimensions,
    string? releaseGroup,
    IReadOnlyDictionary<RuvEpisode, IReadOnlyList<int>> sonarrEpisodeIds)
{
    public int SonarrSeriesId { get; } = sonarrSeriesId;

    public int EpisodeFileId { get; } = episodeFileId;

    public int LibrarySeconds { get; } = librarySeconds;

    public (int Width, int Height)? Dimensions { get; } = dimensions;

    public string? ReleaseGroup { get; } = releaseGroup;

    public IEnumerable<RuvEpisode> Episodes => sonarrEpisodeIds.Keys;

    public IReadOnlyList<int> SonarrEpisodeIdsOf(RuvEpisode episode) => sonarrEpisodeIds[episode];
}
