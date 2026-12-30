using Ruvarr.Contracts;

namespace Ruvarr.Programs.Domain;

/// <summary>
/// Which version of a program to download when RÚV publishes it both plain and with burned-in English subtitles.
/// Every episode passed in needs its program, TVDB links and download items loaded.
/// </summary>
internal static class VersionPreference
{
    /// <summary>
    /// The available plain version of <paramref name="episode"/> to download in its place; <c>null</c> when the
    /// episode is plain itself or none is available.
    /// </summary>
    public static RuvEpisode? PlainVersionFor(RuvEpisode episode, IEnumerable<RuvEpisode> candidates)
    {
        ArgumentNullException.ThrowIfNull(episode);
        ArgumentNullException.ThrowIfNull(candidates);

        IEnumerable<RuvEpisode> available = candidates.Where(x => x.IsPlainVersionOf(episode) && IsAvailable(x));

        return episode.Program.Movie is null
            ? available.MinBy(x => x.FirstRun)
            : available.MaxBy(x => x.FirstRun);
    }

    /// <summary>Whether a plain version of <paramref name="episode"/> is already being downloaded or imported.</summary>
    public static bool IsPlainVersionUnderway(RuvEpisode episode, IEnumerable<RuvEpisode> candidates)
    {
        ArgumentNullException.ThrowIfNull(episode);
        ArgumentNullException.ThrowIfNull(candidates);

        return candidates
            .Where(x => x.IsPlainVersionOf(episode))
            .SelectMany(x => x.DownloadQueueItems)
            .Any(x => x.IsUnderway);
    }

    /// <summary>The episode to download for a movie: its newest first run, plain while a plain version is available.</summary>
    public static RuvEpisode? ForMovie(IReadOnlyCollection<RuvEpisode> movieEpisodes)
    {
        ArgumentNullException.ThrowIfNull(movieEpisodes);

        return movieEpisodes.Where(x => !x.Program.IsEnglishSubtitled && IsAvailable(x)).MaxBy(x => x.FirstRun)
            ?? movieEpisodes.MaxBy(x => x.FirstRun);
    }

    private static bool IsAvailable(RuvEpisode plain) =>
        plain.DownloadQueueItems.All(x => x.Status != DownloadQueueStatus.Exhausted);
}
