
namespace Ruvarr.Infrastructure.FFmpeg;

internal interface IFfmpegService
{
    Task DownloadAsync(Uri uri, string filepath, string title, IProgress<FfmpegProgressData>? progress = null, CancellationToken cancellationToken = default);

    /// <exception cref="TimeoutException">Embedding ran longer than its time limit.</exception>
    Task EmbedSubtitlesAsync(string filepath, Uri subtitles, CancellationToken cancellationToken = default);

    Task<TimeSpan?> DetectTrimPointAsync(string filepath, CancellationToken cancellationToken = default);

    Task TrimStartAsync(string filepath, TimeSpan trimPoint, CancellationToken cancellationToken = default);
}