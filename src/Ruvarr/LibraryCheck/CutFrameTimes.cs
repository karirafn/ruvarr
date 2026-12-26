using Ruvarr.Infrastructure.FFmpeg;

namespace Ruvarr.LibraryCheck;

/// <summary>
/// When, in its 8 s window, each picture of a proposed cut is taken. A time past the window's end gives the
/// window's last frame (<see cref="WindowFrames.Nearest"/>).
/// </summary>
internal static class CutFrameTimes
{
    private const double BeforeStartCut = 0.6;
    private const double AfterStartCut = 0.7;
    private const double BeforeEndCut = 0.9;
    private const double AfterEndCut = 0.8;

    /// <summary>The removed picture is before a start cut of <paramref name="cut"/> seconds, the kept one after it.</summary>
    public static FrameTimes OfStart(double cut) =>
        new(Removed: Math.Max(0, cut - BeforeStartCut), Kept: cut + AfterStartCut);

    /// <summary>
    /// The kept picture is before an end cut of <paramref name="cut"/> seconds, the removed one after it. The end
    /// window holds the last <see cref="TrimRule.WindowSeconds"/>, so the cut lies that much minus the cut into it.
    /// </summary>
    public static FrameTimes OfEnd(double cut)
    {
        double cutPoint = TrimRule.WindowSeconds - cut;
        return new FrameTimes(Removed: cutPoint + AfterEndCut, Kept: Math.Max(0, cutPoint - BeforeEndCut));
    }
}

/// <summary>Seconds from the start of a window.</summary>
internal sealed record FrameTimes(double Removed, double Kept);
