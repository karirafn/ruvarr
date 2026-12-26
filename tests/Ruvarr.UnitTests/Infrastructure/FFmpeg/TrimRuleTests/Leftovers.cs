using Ruvarr.Infrastructure.FFmpeg;

namespace Ruvarr.UnitTests.Infrastructure.FFmpeg.TrimRuleTests;

internal static class Leftovers
{
    // A still picture cut at 2 s after a silence, and a scene cut at 6 s at the end of the last silence.
    public static EdgeMeasurements AtBothEnds { get; } = new(
        StartSceneCuts: [2.0],
        StartSilences: [new Silence(1.5, 2.5)],
        StartMotion: 0.1,
        EndSceneCuts: [6.0],
        EndSilences: [new Silence(5.0, 6.1)]);
}
