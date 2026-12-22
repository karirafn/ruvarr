namespace Ruvarr.Infrastructure.FFmpeg;

internal static partial class FfmpegSegmentLossParser
{
    private const string SkippedSegmentMarker = "failed too many times, skipping";
    private const string PrematureEndMarker = "Stream ends prematurely";

    public static bool IsSegmentLoss(string line) =>
        line.Contains(SkippedSegmentMarker, StringComparison.Ordinal)
        || line.Contains(PrematureEndMarker, StringComparison.Ordinal);
}
