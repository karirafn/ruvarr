
namespace Ruvarr.Infrastructure.FFmpeg;

internal interface IFfmpegService
{
    Task DownloadAsync(Uri uri, string filepath, string title, IProgress<FfmpegProgressData>? progress = null, CancellationToken cancellationToken = default);

    /// <exception cref="TimeoutException">Embedding ran longer than its time limit.</exception>
    Task EmbedSubtitlesAsync(string filepath, Uri subtitles, CancellationToken cancellationToken = default);

    /// <summary>Measures silences, scene cuts and the motion before a start candidate in the first and last 8 s.</summary>
    /// <exception cref="TimeoutException">A command ran longer than its time limit.</exception>
    /// <exception cref="FfmpegProcessException">FFmpeg or ffprobe exited with a non-zero code.</exception>
    Task<EdgeMeasurements> MeasureEdgesAsync(string filepath, CancellationToken cancellationToken = default);

    /// <summary>Measures the same as the file overload, fetching only the first and last 8 s of a stream.</summary>
    /// <exception cref="TimeoutException">A command ran longer than its time limit.</exception>
    /// <exception cref="FfmpegProcessException">FFmpeg or ffprobe exited with a non-zero code.</exception>
    Task<EdgeMeasurements> MeasureEdgesAsync(Uri stream, CancellationToken cancellationToken = default);

    /// <summary>
    /// Measures the same as the stream overload and writes the pictures of both windows, at most 208 px wide, as
    /// JPEG files under <paramref name="framesDirectory"/>.
    /// </summary>
    /// <exception cref="TimeoutException">A command ran longer than its time limit.</exception>
    /// <exception cref="FfmpegProcessException">FFmpeg or ffprobe exited with a non-zero code.</exception>
    /// <exception cref="IOException">The frames directory could not be written or read.</exception>
    Task<EdgeFrames> MeasureEdgesWithFramesAsync(Uri stream, string framesDirectory, CancellationToken cancellationToken = default);

    /// <summary>
    /// Cuts <paramref name="startCut"/> seconds from the start and the end from <paramref name="endCut"/> seconds
    /// before it, so every stream starts at zero (ADR 0020). A cut of 0 leaves that edge. A file that can't be cut
    /// this way, or whose result fails the check, stays as it was.
    /// </summary>
    Task<TrimOutcome> TrimAsync(string filepath, double startCut, double endCut, CancellationToken cancellationToken = default);
}