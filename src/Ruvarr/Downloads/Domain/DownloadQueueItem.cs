using Ruvarr.Abstractions;
using Ruvarr.Contracts;
using Ruvarr.Downloads.Events;
using Ruvarr.Infrastructure.Ruv;
using Ruvarr.Programs.Domain;

namespace Ruvarr.Downloads.Domain;

internal sealed class DownloadQueueItem
{
    private readonly List<IDomainEvent> _domainEvents = [];
    private readonly List<ImportedEpisode> _importedEpisodes = [];

    private DownloadQueueItem()
    {
    }

    public IReadOnlyList<IDomainEvent> DomainEvents => _domainEvents;

    public void ClearDomainEvents() => _domainEvents.Clear();

    public required RuvEpisode Episode { get; init; }

    public required DateTime Created { get; init; }

    public DateTime? Downloaded { get; private set; }

    public string? FileName { get; private set; }

    public DownloadQueueStatus Status { get; private set; } = DownloadQueueStatus.Pending;

    public int RetryCount { get; private set; }

    public DateTime? NextRetryAt { get; private set; }

    public string? FailureReason { get; private set; }

    public DownloadFailureKind FailureKind { get; private set; } = DownloadFailureKind.Unclassified;

    // Sonarr and Radarr run an accepted ManualImport command later, so it is not yet an import (ADR 0018).
    public DateTime? AwaitingImportSince { get; private set; }

    public IReadOnlyList<ImportedEpisode> ImportedEpisodes => _importedEpisodes.AsReadOnly();

    // A repair downloads an episode again because its file sits under another episode's number in Sonarr,
    // so Sonarr reporting the episode downloaded says nothing about this item.
    public bool IsRepair { get; private init; }

    // False only for a library check replacement of a file with leftovers: the library file plays as it is, so a new
    // download is worth importing only once trimmed.
    public bool ImportUntrimmed { get; private init; } = true;

    // Set on a misplaced file's item once its mover or taker was queued, so each is queued at most once.
    public DateTime? MoverRedownloadQueuedAt { get; private set; }

    public DateTime? TakerRedownloadQueuedAt { get; private set; }

    // Seconds RÚV's stream ran beyond its listed length; null when the playlist couldn't be read or trimming never ran.
    public double? Surplus { get; private set; }

    // Seconds removed from each end of the file: 0 when trimming ran and cut nothing, null when it never ran.
    public double? StartCut { get; private set; }

    public double? EndCut { get; private set; }

    // 0 or null at both ends covers every way trimming can end without a cut: skipped, nothing found, failed.
    public bool IsUntrimmed => (StartCut ?? 0) == 0 && (EndCut ?? 0) == 0;

    // A program that holds a TMDB match is in the movie pipeline whatever its candidacy (ADR 0019).
    public DownloadKind Kind => Episode.Program.Movie is null ? DownloadKind.Episode : DownloadKind.Movie;

    public string? CompletedFileName => Status is DownloadQueueStatus.Failed or DownloadQueueStatus.Exhausted
        ? FileName
        : null;

    public bool CanRetry => Status is DownloadQueueStatus.Failed or DownloadQueueStatus.Exhausted;

    public bool CanDismiss => Status is DownloadQueueStatus.Failed or DownloadQueueStatus.Exhausted;

    // Its file may still reach the library without anyone acting; an Exhausted item needs a manual retry first.
    public bool IsUnderway =>
        Status is DownloadQueueStatus.Pending or DownloadQueueStatus.Downloading or DownloadQueueStatus.Failed
        || AwaitingImportSince is not null;

    private bool IsWaiting => Status is DownloadQueueStatus.Pending or DownloadQueueStatus.Failed or DownloadQueueStatus.Exhausted;

    public bool IsSuperseded => CanDismiss && !IsRepair && IsDownloadedInSonarrOrRadarr;

    public bool IsDownloadedInSonarrOrRadarr => Kind == DownloadKind.Movie
        ? Episode.Program.Movie!.RadarrStatus == RadarrMovieStatus.Downloaded
        : Episode.SonarrStatus == SonarrEpisodeStatus.Downloaded;

    public static DownloadQueueItem Create(RuvEpisode episode) => Queued(new()
    {
        Episode = episode,
        Created = DateTime.UtcNow,
    });

    public static DownloadQueueItem CreateRepair(RuvEpisode episode) => Queued(new()
    {
        Episode = episode,
        Created = DateTime.UtcNow,
        IsRepair = true,
    });

    // A library replacement is a repair: Sonarr already holds a file for the episode, so its Downloaded status
    // neither supersedes the item nor confirms its import.
    public static DownloadQueueItem CreateLibraryReplacement(RuvEpisode episode, bool importUntrimmed) => Queued(new()
    {
        Episode = episode,
        Created = DateTime.UtcNow,
        IsRepair = true,
        ImportUntrimmed = importUntrimmed,
    });

    private static DownloadQueueItem Queued(DownloadQueueItem item)
    {
        item._domainEvents.Add(new DownloadQueuedEvent(item));
        return item;
    }

    public void MarkMoverRedownloadQueued() => MoverRedownloadQueuedAt ??= DateTime.UtcNow;

    public void MarkTakerRedownloadQueued() => TakerRedownloadQueuedAt ??= DateTime.UtcNow;

    // The caller checks the file system: the recorded name locates a finished file even after a re-match
    // changed what ToFilename returns, so it is kept while that file is still in the completed directory.
    public void MarkDownloading(bool recordedFileExists = false, StreamFormat? format = null)
    {
        if (!(recordedFileExists && FileName is not null))
        {
            FileName = Episode.ToFilename(format ?? StreamFormat.Unknown);
        }

        Status = DownloadQueueStatus.Downloading;
        _domainEvents.Add(new DownloadStartedEvent(this));
    }

    public void RecordTrim(double? surplus, double startCut, double endCut)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(startCut);
        ArgumentOutOfRangeException.ThrowIfNegative(endCut);

        Surplus = surplus;
        StartCut = startCut;
        EndCut = endCut;
    }

    public void DiscardUntrimmed()
    {
        if (Status is not DownloadQueueStatus.Downloading || ImportUntrimmed || !IsUntrimmed)
        {
            throw new InvalidOperationException("Only a Downloading item that must not import an untrimmed file can be discarded.");
        }

        _domainEvents.Add(new DownloadDiscardedEvent(this));
    }

    public void Discard()
    {
        if (Status is not DownloadQueueStatus.Downloading)
        {
            throw new InvalidOperationException("Only a Downloading item can be discarded.");
        }

        _domainEvents.Add(new DownloadDiscardedEvent(this));
    }

    public void MarkImportRequested() => MarkImportRequested([]);

    public void MarkImportRequested(IReadOnlyList<ImportedEpisode> importedEpisodes)
    {
        ArgumentNullException.ThrowIfNull(importedEpisodes);

        if (Status is not DownloadQueueStatus.Downloading)
        {
            throw new InvalidOperationException("Only Downloading items can have their import requested.");
        }

        AwaitingImportSince = DateTime.UtcNow;
        _importedEpisodes.Clear();
        _importedEpisodes.AddRange(importedEpisodes);
    }

    public void ClearAwaitingImport() => AwaitingImportSince = null;

    public void MarkDownloaded()
    {
        Downloaded = DateTime.UtcNow;
        Status = DownloadQueueStatus.Complete;
        _domainEvents.Add(new DownloadCompletedEvent(this));
    }

    public void MarkFailed(string reason, DownloadFailureKind kind = DownloadFailureKind.Unclassified)
    {
        FailureReason = reason;
        FailureKind = kind;
        AwaitingImportSince = null;
        _importedEpisodes.Clear();
        RetryCount++;

        if (RetryCount <= RetrySchedule.MaxRetries)
        {
            Status = DownloadQueueStatus.Failed;
            NextRetryAt = RetrySchedule.ComputeNextRetry(RetryCount, Episode.ExpiryDate);
        }
        else
        {
            Status = DownloadQueueStatus.Exhausted;
            NextRetryAt = null;
        }

        _domainEvents.Add(new DownloadFailedEvent(this));
    }

    public void RequeueForRetry()
    {
        if (Status is not DownloadQueueStatus.Failed)
        {
            throw new InvalidOperationException("Only Failed items can be automatically requeued for retry.");
        }

        if (NextRetryAt is null || NextRetryAt > DateTime.UtcNow)
        {
            throw new InvalidOperationException("Item is not yet due for retry.");
        }

        Status = DownloadQueueStatus.Pending;
        NextRetryAt = null;
        FailureReason = null;
        FailureKind = DownloadFailureKind.Unclassified;
        _domainEvents.Add(new DownloadRetryScheduledEvent(this));
    }

    public void RetryNow()
    {
        if (!CanRetry)
        {
            throw new InvalidOperationException("Only Failed or Exhausted items can be manually retried.");
        }

        // RetryCount is deliberately preserved, not reset. A manual retry that immediately re-fails
        // should land on the correct backoff rung (or remain Exhausted if the budget is spent), rather
        // than resetting the bounded-backoff budget and allowing unlimited retry cycles.
        Status = DownloadQueueStatus.Pending;
        NextRetryAt = null;
        FailureReason = null;
        FailureKind = DownloadFailureKind.Unclassified;
        _domainEvents.Add(new DownloadRetryScheduledEvent(this));
    }

    public void Dismiss()
    {
        if (!CanDismiss)
        {
            throw new InvalidOperationException("Only Failed or Exhausted items can be dismissed.");
        }

        _domainEvents.Add(new DownloadDismissedEvent(this, Kind));
    }

    // A waiting download of an episode whose match the user removed would fetch a file Sonarr is never asked to
    // import, so Pending is dismissed too; a running download is left to end on its own.
    public void DismissForRemovedMatch()
    {
        if (!IsWaiting)
        {
            throw new InvalidOperationException("Only Pending, Failed or Exhausted items can be dismissed for a removed match.");
        }

        _domainEvents.Add(new DownloadDismissedEvent(this, Kind));
    }

    // Two items can record the same file name; the name stays only with the one whose file it is.
    public void ClearFileName() => FileName = null;

    public void DismissForPlainVersion()
    {
        if (!Episode.Program.IsEnglishSubtitled)
        {
            throw new InvalidOperationException("Only items of an English-subtitled version can be dismissed for the plain version.");
        }

        if (!IsWaiting)
        {
            throw new InvalidOperationException("Only Pending, Failed or Exhausted items can be dismissed for the plain version.");
        }

        _domainEvents.Add(new DownloadDismissedEvent(this, Kind));
    }

    public void MarkInterrupted()
    {
        if (Status is not DownloadQueueStatus.Downloading)
        {
            throw new InvalidOperationException("Only Downloading items can be marked as interrupted.");
        }

        // A shutdown is not a download failure — the retry budget (RetryCount, NextRetryAt,
        // FailureReason) is intentionally left unchanged. The item resumes as Pending,
        // which the processor's existing query re-selects on next startup.
        Status = DownloadQueueStatus.Pending;
        _domainEvents.Add(new DownloadInterruptedEvent(this));
    }
}