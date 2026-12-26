namespace Ruvarr.Infrastructure.FFmpeg;

internal enum TrimSkipReason
{
    UnknownStreamLength,
    StreamTooShort,
    NoListedLength,
    ListedLengthIsWholeMinutes,
    SurplusOutOfRange,
    NoLeftoverFound,
    CutsExceedSurplus,
}

/// <summary>A cut is null when that edge is not cut; <see cref="SkipReason"/> is set when neither is.</summary>
internal sealed record TrimDecision(double? Surplus, double? StartCut, double? EndCut, TrimSkipReason? SkipReason)
{
    public bool CutsAnything => StartCut is not null || EndCut is not null;

    public static TrimDecision Skip(double? surplus, TrimSkipReason reason) => new(surplus, null, null, reason);
}
