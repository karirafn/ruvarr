using System.ComponentModel;
using Ruvarr.Infrastructure.FFmpeg;

namespace Ruvarr.Downloads;

internal static class DownloadFailureReason
{
    public const string DiskFull = "The downloads disk is full";
    public const string EpisodeRemoved = "RÚV no longer serves this episode";
    public const string AccessRefused = "RÚV refused access to this episode";
    public const string Stalled = "The download stalled: no data for 5 minutes";
    public const string SegmentsLost = "Parts of the RÚV stream could not be downloaded";
    public const string FfmpegNotStarted = "FFmpeg could not be started";
    public const string DownloadFailed = "FFmpeg download failed";
    public const string MoveFailed = "Failed to move file to completed directory";

    public const string ExistingFileNotDeleted = "A file with the same name in the completed directory could not be deleted";

    // ENOSPC on Linux.
    private const int NoSpaceHResult = 28;

    public static string ForDownload(Exception ex) => ex switch
    {
        FfmpegProcessException process when process.LastStderrLines.Any(line => line.Contains("No space left on device", StringComparison.Ordinal)) => DiskFull,
        IOException { HResult: NoSpaceHResult } => DiskFull,
        FfmpegProcessException process when HasOpenError(process, "404") => EpisodeRemoved,
        FfmpegProcessException process when HasOpenError(process, "403") => AccessRefused,
        TimeoutException => Stalled,
        FfmpegSegmentLossException => SegmentsLost,
        Win32Exception => FfmpegNotStarted,
        _ => DownloadFailed,
    };

    public static string ForMove(Exception ex) =>
        ex is IOException { HResult: NoSpaceHResult } ? DiskFull : MoveFailed;

    // Both texts sit on one line, so a missing later segment does not read as a removed episode.
    private static bool HasOpenError(FfmpegProcessException ex, string status) =>
        ex.LastStderrLines.Any(line =>
            line.Contains("Error opening input", StringComparison.Ordinal)
            && line.Contains($"Server returned {status}", StringComparison.Ordinal));
}
