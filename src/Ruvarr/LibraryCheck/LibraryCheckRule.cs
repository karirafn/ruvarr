using Ruvarr.Contracts;
using Ruvarr.Downloads.Domain;
using Ruvarr.Infrastructure.FFmpeg;
using Ruvarr.Programs.Domain;

namespace Ruvarr.LibraryCheck;

/// <summary>What the library check proposes for one library file, from lengths alone and then from RÚV's stream.</summary>
internal static class LibraryCheckRule
{
    private const double MinimumLeftoverSurplus = 1;
    private const double MaximumLeftoverSurplus = 10;
    private const double MinimumMissingPicture = 0.3;
    private const double MaximumMissingPicture = 16;
    private const string RuvReleaseGroup = "RUV";

    // Sonarr reports whole seconds and RÚV's lengths are decimal fractions, so a bound can land a hair outside.
    private const int Decimals = 3;

    /// <summary>The library file runs 1 to 10 s longer than RÚV's listed length, and that length is a real one.</summary>
    public static bool HasLeftoverLength(LibraryCheckLengths lengths)
    {
        ArgumentNullException.ThrowIfNull(lengths);

        // RÚV lists a schedule slot, not the real length, as whole minutes (as in TrimRule).
        if (lengths.ListedSeconds <= 0 || lengths.ListedSeconds % 60 == 0)
        {
            return false;
        }

        double surplus = Math.Round(lengths.LibrarySeconds - lengths.ListedSeconds, Decimals);
        return surplus is >= MinimumLeftoverSurplus and <= MaximumLeftoverSurplus;
    }

    /// <summary>
    /// Ruvarr's own download of the file was cut by the old trimming, which recorded no cuts, and RÚV's stream runs
    /// 0.3 to 16 s longer than the file.
    /// </summary>
    public static bool HasMissingPicture(LibraryCheckLengths lengths, string? releaseGroup, bool cutByOldTrimming)
    {
        ArgumentNullException.ThrowIfNull(lengths);

        if (!cutByOldTrimming || !IsRuvOrNone(releaseGroup))
        {
            return false;
        }

        double missing = Math.Round(lengths.StreamSeconds - lengths.LibrarySeconds, Decimals);
        return missing is >= MinimumMissingPicture and <= MaximumMissingPicture;
    }

    /// <summary>Whether the newest Complete download of the episode never recorded its cuts.</summary>
    public static bool IsCutByOldTrimming(IEnumerable<DownloadQueueItem> items) =>
        items.Where(i => i.Status == DownloadQueueStatus.Complete)
            .MaxBy(i => i.Created) is { StartCut: null, EndCut: null };

    /// <summary>
    /// A download that has not reached the library yet: unfinished, or Complete with its import still unconfirmed.
    /// Exhausted counts, because an episode can have only one unfinished download.
    /// </summary>
    public static bool HasDownloadUnderway(IEnumerable<DownloadQueueItem> items) =>
        items.Any(i => i.Status != DownloadQueueStatus.Complete || i.AwaitingImportSince is not null);

    /// <summary>
    /// The English-subtitled episode the file was downloaded from: the one with the newest Complete download among all
    /// episodes linked to the file. Null when that one is not English-subtitled, or the file is not Ruvarr's.
    /// </summary>
    public static RuvEpisode? EnglishOriginOf(IEnumerable<RuvEpisode> linkedEpisodes, string? releaseGroup)
    {
        ArgumentNullException.ThrowIfNull(linkedEpisodes);

        if (!IsRuvOrNone(releaseGroup))
        {
            return null;
        }

        RuvEpisode? origin = linkedEpisodes
            .Where(e => NewestDownload(e) is not null)
            .MaxBy(NewestDownload);

        return origin is { Program.IsEnglishSubtitled: true } ? origin : null;
    }

    /// <summary>Why the file may be proposed, from lengths alone, or null when nothing speaks for replacing it.</summary>
    public static LibraryCheckReason? ReasonFor(LibraryCheckLengths lengths, bool missingPicture)
    {
        if (missingPicture)
        {
            return LibraryCheckReason.MissingPicture;
        }

        return HasLeftoverLength(lengths) ? LibraryCheckReason.Leftovers : null;
    }

    /// <summary>Whether RÚV's stream must be measured: the trimming rule could cut it.</summary>
    public static bool NeedsMeasuring(LibraryCheckLengths lengths)
    {
        ArgumentNullException.ThrowIfNull(lengths);

        return TrimRule.Gate(lengths.ListedSeconds, lengths.StreamSeconds).SkipReason is null;
    }

    /// <summary>The proposal for the file, or null when it is left alone: leftovers count only when the stream has a cut.</summary>
    public static LibraryCheckFinding? Decide(LibraryCheckLengths lengths, LibraryCheckReason reason, EdgeMeasurements? measurements)
    {
        ArgumentNullException.ThrowIfNull(lengths);

        TrimDecision? decision = measurements is null
            ? null
            : TrimRule.Decide(lengths.ListedSeconds, lengths.StreamSeconds, measurements);

        return reason == LibraryCheckReason.Leftovers && decision is not { CutsAnything: true }
            ? null
            : new LibraryCheckFinding(decision?.StartCut, decision?.EndCut, reason);
    }

    /// <summary>
    /// Of several RÚV episodes linked to one library file: the one with the newest Complete download, otherwise the
    /// one whose stream length is closest to the file's.
    /// </summary>
    public static LibraryCheckCandidate? Choose(IReadOnlyCollection<LibraryCheckCandidate> candidates, int librarySeconds)
    {
        ArgumentNullException.ThrowIfNull(candidates);

        return candidates
            .Where(c => NewestDownload(c.Episode) is not null)
            .MaxBy(c => NewestDownload(c.Episode))
            ?? candidates.MinBy(c => Math.Abs(c.StreamSeconds - librarySeconds));
    }

    private static DateTime? NewestDownload(RuvEpisode episode) => episode.DownloadQueueItems
        .Where(i => i.Status == DownloadQueueStatus.Complete)
        .Max(i => (DateTime?)(i.Downloaded ?? i.Created));

    private static bool IsRuvOrNone(string? releaseGroup) =>
        string.IsNullOrWhiteSpace(releaseGroup) || string.Equals(releaseGroup, RuvReleaseGroup, StringComparison.OrdinalIgnoreCase);
}

/// <summary>RÚV's listed length, RÚV's stream length and the library file's run time, in seconds.</summary>
internal sealed record LibraryCheckLengths(double ListedSeconds, double StreamSeconds, int LibrarySeconds);

/// <summary>A cut is null when that end is left as it is.</summary>
internal sealed record LibraryCheckFinding(double? StartCut, double? EndCut, LibraryCheckReason Reason);

/// <summary>A RÚV episode linked to a library file, with the length of its readable stream.</summary>
internal sealed record LibraryCheckCandidate(RuvEpisode Episode, double StreamSeconds);
