namespace Ruvarr.Infrastructure.FFmpeg;

/// <summary>The measurements of a stream's edges and the pictures decoded while measuring them.</summary>
internal sealed record EdgeFrames(EdgeMeasurements Measurements, WindowFrames Start, WindowFrames End);

/// <summary>
/// The JPEG files of one <see cref="TrimRule.WindowSeconds"/> window, one every <see cref="Interval"/> seconds
/// from the window's start, in time order.
/// </summary>
internal sealed record WindowFrames(IReadOnlyList<string> Paths)
{
    public const double Interval = 0.1;

    public static WindowFrames None { get; } = new([]);

    /// <summary>The frame nearest the time, or the window's last frame for a time past its end.</summary>
    public string? Nearest(double seconds)
    {
        if (Paths.Count == 0)
        {
            return null;
        }

        int index = (int)Math.Round(Math.Max(0, seconds) / Interval, MidpointRounding.AwayFromZero);
        return Paths[Math.Min(index, Paths.Count - 1)];
    }
}
