namespace Ruvarr.Infrastructure.FFmpeg;

internal sealed record FrameMotion(double Time, double Ydif);

internal static class MotionMedian
{
    // signalstats compares each frame with the one before, so the first frame of a window has nothing to compare.
    private const double CutMargin = 0.02;
    private const int MinimumFrames = 3;

    /// <summary>The median YDIF of the frames shown before <paramref name="cut"/>, or null with too few frames to tell.</summary>
    public static double? Before(IReadOnlyList<FrameMotion> frames, double cut)
    {
        ArgumentNullException.ThrowIfNull(frames);

        List<double> values = [.. frames
            .Skip(1)
            .Where(frame => frame.Time < cut - CutMargin)
            .Select(frame => frame.Ydif)
            .Order()];

        if (values.Count < MinimumFrames)
        {
            return null;
        }

        int middle = values.Count / 2;
        return values.Count % 2 == 1
            ? values[middle]
            : (values[middle - 1] + values[middle]) / 2;
    }
}
