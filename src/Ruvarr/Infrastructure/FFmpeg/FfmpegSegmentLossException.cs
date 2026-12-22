namespace Ruvarr.Infrastructure.FFmpeg;

// CA1032: the parameterless and message-only constructors would allow an exception without a count.
// S3871: it never crosses the assembly boundary; callers catch it as Exception.
#pragma warning disable CA1032, S3871
internal sealed class FfmpegSegmentLossException : Exception
#pragma warning restore CA1032, S3871
{
    public FfmpegSegmentLossException(int skippedSegmentLineCount)
        : base($"FFmpeg exited with code 0 but reported {skippedSegmentLineCount} lost stream segment line(s)")
    {
        SkippedSegmentLineCount = skippedSegmentLineCount;
    }

    public int SkippedSegmentLineCount { get; }
}
