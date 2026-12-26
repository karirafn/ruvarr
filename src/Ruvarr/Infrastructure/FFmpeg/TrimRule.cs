namespace Ruvarr.Infrastructure.FFmpeg;

/// <summary>
/// Decides which leftovers to cut from the measurements of a file's edges. A missed cut is acceptable and a
/// wrong cut is not, so RÚV's listed length gates and bounds every cut.
/// </summary>
internal static class TrimRule
{
    public const double WindowSeconds = 8;

    private const double MinimumStreamSeconds = 16;
    private const double MinimumSurplus = 1;
    private const double MaximumSurplus = 10;
    private const double SurplusSlack = 0.5;
    private const double MinimumStartCut = 0.15;
    private const double SilencePreSlack = 0.5;
    private const double SilencePostSlack = 1.0;
    private const double MaximumStillMotion = 1.0;
    private const double EndSceneCutReach = 0.3;
    private const double LatestEndSceneCut = 7.85;

    // EXTINF sums are decimal fractions, so a listed surplus of exactly 1 or 10 s can land a hair outside.
    private const int SurplusDecimals = 3;

    /// <summary>The first check, which needs no measurements: a skip reason means nothing is cut.</summary>
    public static TrimDecision Gate(double listedSeconds, double? streamSeconds)
    {
        if (streamSeconds is not { } stream)
        {
            return TrimDecision.Skip(null, TrimSkipReason.UnknownStreamLength);
        }

        double surplus = Math.Round(stream - listedSeconds, SurplusDecimals);

        if (stream < MinimumStreamSeconds)
        {
            return TrimDecision.Skip(surplus, TrimSkipReason.StreamTooShort);
        }

        if (listedSeconds <= 0)
        {
            return TrimDecision.Skip(surplus, TrimSkipReason.NoListedLength);
        }

        // RÚV lists a schedule slot, not the real length, as whole minutes.
        if (listedSeconds % 60 == 0)
        {
            return TrimDecision.Skip(surplus, TrimSkipReason.ListedLengthIsWholeMinutes);
        }

        if (surplus is < MinimumSurplus or > MaximumSurplus)
        {
            return TrimDecision.Skip(surplus, TrimSkipReason.SurplusOutOfRange);
        }

        return new TrimDecision(surplus, null, null, null);
    }

    public static TrimDecision Decide(double listedSeconds, double? streamSeconds, EdgeMeasurements measurements)
    {
        ArgumentNullException.ThrowIfNull(measurements);

        TrimDecision gate = Gate(listedSeconds, streamSeconds);
        if (gate.SkipReason is not null || gate.Surplus is not { } surplus)
        {
            return gate;
        }

        double limit = surplus + SurplusSlack;
        double? startCut = FindStartCut(measurements, limit);
        double? endCut = FindEndCut(measurements, limit);

        if (startCut + endCut > limit)
        {
            return TrimDecision.Skip(surplus, TrimSkipReason.CutsExceedSurplus);
        }

        return startCut is null && endCut is null
            ? TrimDecision.Skip(surplus, TrimSkipReason.NoLeftoverFound)
            : new TrimDecision(surplus, startCut, endCut, null);
    }

    /// <summary>The scene cut the start cut would be made at, before the surplus and motion checks.</summary>
    public static double? FindStartCandidate(IReadOnlyList<Silence> silences, IReadOnlyList<double> sceneCuts)
    {
        ArgumentNullException.ThrowIfNull(silences);
        ArgumentNullException.ThrowIfNull(sceneCuts);

        if (silences.Count == 0)
        {
            return null;
        }

        Silence first = silences[0];
        double from = Math.Max(0, first.Start - SilencePreSlack);
        double to = first.End + SilencePostSlack;

        foreach (double cut in sceneCuts)
        {
            if (cut >= MinimumStartCut && cut >= from && cut <= to)
            {
                return cut;
            }
        }

        return null;
    }

    private static double? FindStartCut(EdgeMeasurements measurements, double limit)
    {
        if (FindStartCandidate(measurements.StartSilences, measurements.StartSceneCuts) is not { } cut
            || cut > limit)
        {
            return null;
        }

        // A moving picture before the cut is the show itself; a leftover ends on a still picture.
        return measurements.StartMotion is { } motion && motion <= MaximumStillMotion ? cut : null;
    }

    private static double? FindEndCut(EdgeMeasurements measurements, double limit)
    {
        for (int i = measurements.EndSilences.Count - 1; i >= 0; i--)
        {
            double silenceEnd = measurements.EndSilences[i].End;
            List<double> near = [.. measurements.EndSceneCuts
                .Where(cut => Math.Abs(cut - silenceEnd) <= EndSceneCutReach && cut < LatestEndSceneCut)];

            if (near.Count == 0)
            {
                continue;
            }

            double nearest = near.MinBy(cut => Math.Abs(cut - silenceEnd));
            double length = Math.Round(WindowSeconds - nearest, SurplusDecimals);
            return length > limit ? null : length;
        }

        return null;
    }
}
