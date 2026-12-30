using Ruvarr.Abstractions;
using Ruvarr.Downloads.Events;
using Ruvarr.Infrastructure.FFmpeg;

namespace Ruvarr.Downloads.Notifiers;

internal sealed class DownloadProgressNotifier(IDomainEventBroadcaster broadcaster, TimeProvider timeProvider)
{
    private const int BufferSize = 5;

    private readonly Lock _lock = new();
    private readonly (long Bytes, DateTimeOffset Timestamp)[] _buffer = new (long, DateTimeOffset)[BufferSize];
    private int _bufferIndex;
    private int _bufferCount;

    private bool _isDownloading;
    private bool _isFinishing;
    private string? _programName;
    private string? _episodeTitle;
    private string? _seasonEpisodeLabel;
    private string? _downloadName;
    private long _bytesDownloaded;
    private double? _streamSeconds;
    private long? _totalSize;
    private DateTimeOffset? _lastDownloadedAt;
    private int _completedLast7Days;
    private int _failedCount;

    public bool IsDownloading
    {
        get { lock (_lock) { return _isDownloading; } }
    }

    // Set once the file has arrived; CompleteDownload keeps it, because the import still runs after it.
    public bool IsFinishing
    {
        get { lock (_lock) { return _isFinishing; } }
    }

    public string? ProgramName
    {
        get { lock (_lock) { return _programName; } }
    }

    public string? EpisodeTitle
    {
        get { lock (_lock) { return _episodeTitle; } }
    }

    public string? SeasonEpisodeLabel
    {
        get { lock (_lock) { return _seasonEpisodeLabel; } }
    }

    public string? DownloadName
    {
        get { lock (_lock) { return _downloadName; } }
    }

    public long BytesDownloaded
    {
        get { lock (_lock) { return _bytesDownloaded; } }
    }

    public long? TotalSize
    {
        get { lock (_lock) { return _totalSize; } }
    }

    public DateTimeOffset? LastDownloadedAt
    {
        get { lock (_lock) { return _lastDownloadedAt; } }
    }

    public int CompletedLast7Days
    {
        get { lock (_lock) { return _completedLast7Days; } }
    }

    public int FailedCount
    {
        get { lock (_lock) { return _failedCount; } }
    }

    public double? RateBytesPerSecond
    {
        get
        {
            lock (_lock)
            {
                return CalculateRate();
            }
        }
    }

    public TimeSpan? EstimatedRemaining
    {
        get
        {
            lock (_lock)
            {
                if (_totalSize is null)
                {
                    return null;
                }

                double? rate = CalculateRate();
                if (rate is null or <= 0)
                {
                    return null;
                }

                long remaining = _totalSize.Value - _bytesDownloaded;
                if (remaining <= 0)
                {
                    return TimeSpan.Zero;
                }

                return TimeSpan.FromSeconds(remaining / rate.Value);
            }
        }
    }

    public void StartDownload(
        string programName, string episodeTitle, string? seasonEpisodeLabel,
        string downloadName, double? streamSeconds)
    {
        lock (_lock)
        {
            _isDownloading = true;
            _isFinishing = false;
            _programName = programName;
            _episodeTitle = episodeTitle;
            _seasonEpisodeLabel = seasonEpisodeLabel;
            _downloadName = downloadName;
            _streamSeconds = streamSeconds;
            _totalSize = null;
            _bytesDownloaded = 0;
            _bufferIndex = 0;
            _bufferCount = 0;
        }

        broadcaster.Publish(new DownloadProgressUpdatedEvent());
    }

    public void ReportProgress(FfmpegProgressData data)
    {
        lock (_lock)
        {
            _bytesDownloaded = data.BytesDownloaded;
            _totalSize = EstimateTotalSize(data) ?? _totalSize;
            if (_totalSize < data.BytesDownloaded)
            {
                _totalSize = data.BytesDownloaded;
            }

            _buffer[_bufferIndex] = (data.BytesDownloaded, timeProvider.GetUtcNow());
            _bufferIndex = (_bufferIndex + 1) % BufferSize;
            if (_bufferCount < BufferSize)
            {
                _bufferCount++;
            }
        }

        broadcaster.Publish(new DownloadProgressUpdatedEvent());
    }

    public void FinishDownload()
    {
        lock (_lock)
        {
            _isFinishing = true;
        }

        broadcaster.Publish(new DownloadProgressUpdatedEvent());
    }

    public void CompleteDownload()
    {
        lock (_lock)
        {
            _isDownloading = false;
            _lastDownloadedAt = timeProvider.GetUtcNow();
            _completedLast7Days++;
            _programName = null;
            _episodeTitle = null;
            _seasonEpisodeLabel = null;
            _downloadName = null;
            _bytesDownloaded = 0;
            _streamSeconds = null;
            _totalSize = null;
            _bufferIndex = 0;
            _bufferCount = 0;
        }

        broadcaster.Publish(new DownloadProgressUpdatedEvent());
    }

    public void FailDownload()
    {
        lock (_lock)
        {
            _isDownloading = false;
            _isFinishing = false;
            _failedCount++;
            _programName = null;
            _episodeTitle = null;
            _seasonEpisodeLabel = null;
            _downloadName = null;
            _bytesDownloaded = 0;
            _streamSeconds = null;
            _totalSize = null;
            _bufferIndex = 0;
            _bufferCount = 0;
        }

        broadcaster.Publish(new DownloadProgressUpdatedEvent());
    }

    public void SetStatistics(DateTimeOffset? lastDownloadedAt, int completedLast7Days, int failedCount)
    {
        lock (_lock)
        {
            _lastDownloadedAt = lastDownloadedAt;
            _completedLast7Days = completedLast7Days;
            _failedCount = failedCount;
        }
    }

    // RÚV segments vary in size, but the share of running time written stays close to the share of bytes.
    private long? EstimateTotalSize(FfmpegProgressData data) =>
        _streamSeconds > 0 && data.Time > TimeSpan.Zero && data.BytesDownloaded > 0
            ? (long)Math.Floor(data.BytesDownloaded * _streamSeconds.Value / data.Time.TotalSeconds)
            : null;

    private double? CalculateRate()
    {
        if (_bufferCount < 2)
        {
            return null;
        }

        int oldestIndex = _bufferCount < BufferSize
            ? 0
            : _bufferIndex;

        int newestIndex = (_bufferIndex - 1 + BufferSize) % BufferSize;

        (long Bytes, DateTimeOffset Timestamp) oldest = _buffer[oldestIndex];
        (long Bytes, DateTimeOffset Timestamp) newest = _buffer[newestIndex];

        double elapsed = (newest.Timestamp - oldest.Timestamp).TotalSeconds;
        if (elapsed <= 0)
        {
            return null;
        }

        return (newest.Bytes - oldest.Bytes) / elapsed;
    }
}
