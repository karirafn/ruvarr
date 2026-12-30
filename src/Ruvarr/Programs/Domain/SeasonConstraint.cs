using System.Collections.Immutable;

using Ruvarr.Infrastructure.Tvdb.Models;

namespace Ruvarr.Programs.Domain;

internal enum MatchVerdict
{
    Kept,
    Rejected,
}

/// <summary>
/// The rule season-constrained translation matching uses to pick among a RÚV episode's title candidates:
/// strict (declared seasons only) for manual seasons or a year-named program in a year-numbered series,
/// preferred otherwise.
/// </summary>
internal sealed record SeasonConstraint
{
    public const int YearSeasonThreshold = 1900;

    private readonly ImmutableSortedSet<int> _declaredSeasons;

    private SeasonConstraint(ImmutableSortedSet<int> declaredSeasons, bool isStrict)
    {
        _declaredSeasons = declaredSeasons;
        IsStrict = isStrict;
    }

    /// <summary>The program's declared seasons; empty when it declares none.</summary>
    public IReadOnlySet<int> DeclaredSeasons => _declaredSeasons;

    public bool IsStrict { get; }

    public static SeasonConstraint Resolve(int declaredSeason, IEnumerable<int> seriesSeasonNumbers)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(declaredSeason);
        ArgumentNullException.ThrowIfNull(seriesSeasonNumbers);

        bool isStrict = declaredSeason >= YearSeasonThreshold
            && seriesSeasonNumbers.Any(s => s >= YearSeasonThreshold);

        ImmutableSortedSet<int> declaredSeasons = declaredSeason > 0 ? [declaredSeason] : [];

        return new SeasonConstraint(declaredSeasons, isStrict);
    }

    /// <summary>A user's assertion about which seasons the program belongs to is never second-guessed.</summary>
    public static SeasonConstraint StrictTo(ManualSeasons manualSeasons)
    {
        ArgumentNullException.ThrowIfNull(manualSeasons);

        return new SeasonConstraint([.. manualSeasons.Numbers], isStrict: true);
    }

    public Episode? Select(IReadOnlyCollection<Episode> candidates)
    {
        ArgumentNullException.ThrowIfNull(candidates);

        if (TryNarrowToDeclaredSeasons(candidates, out List<Episode> inDeclaredSeasons))
        {
            return SingleOrNone(inDeclaredSeasons);
        }

        // Falling back across seasons is only safe when the title points at one season; spread over
        // several, a recurring title cannot tell which one this program is.
        return candidates.Select(x => x.SeasonNumber).Distinct().Count() == 1
            ? SingleOrNone(candidates)
            : null;
    }

    /// <summary>
    /// <see cref="Select"/>, and when that finds no episode, the only candidate still in play that aired on
    /// <paramref name="firstRunDate"/>.
    /// </summary>
    public Episode? SelectByAirDate(IReadOnlyCollection<Episode> candidates, DateOnly firstRunDate)
    {
        ArgumentNullException.ThrowIfNull(candidates);

        if (Select(candidates) is { } selected)
        {
            return selected;
        }

        return SingleOrNone([.. InPlay(candidates).Where(x => x.AiredDate() == firstRunDate)]);
    }

    /// <summary>Whether an episode in this season can be linked at all: a strict constraint allows only the declared seasons.</summary>
    public bool Allows(Episode episode)
    {
        ArgumentNullException.ThrowIfNull(episode);

        return !IsStrict || _declaredSeasons.Contains(episode.SeasonNumber);
    }

    /// <summary>
    /// Whether <paramref name="episode"/>, chosen by its air date, is among the title candidates
    /// <see cref="SelectByAirDate"/> chooses from. Without title candidates, only <see cref="Allows"/> decides.
    /// </summary>
    public bool AllowsAmong(IReadOnlyCollection<Episode> titleCandidates, Episode episode)
    {
        ArgumentNullException.ThrowIfNull(titleCandidates);
        ArgumentNullException.ThrowIfNull(episode);

        return titleCandidates.Count == 0
            ? Allows(episode)
            : InPlay(titleCandidates).Any(x => x.Id == episode.Id);
    }

    /// <summary>
    /// The candidate to offer for a manual match when the title points at exactly one episode, and that episode sits
    /// outside the declared seasons; <c>null</c> when the program declares no season, a candidate sits in a declared
    /// season, or the title is ambiguous.
    /// </summary>
    public Episode? SuggestOutsideDeclaredSeason(IReadOnlyCollection<Episode> candidates)
    {
        ArgumentNullException.ThrowIfNull(candidates);

        if (_declaredSeasons.Count == 0 || candidates.Any(x => _declaredSeasons.Contains(x.SeasonNumber)))
        {
            return null;
        }

        return SingleOrNone(candidates);
    }

    public MatchVerdict Judge(TvdbEpisode currentLink, IReadOnlyCollection<Episode> candidates)
    {
        ArgumentNullException.ThrowIfNull(currentLink);
        ArgumentNullException.ThrowIfNull(candidates);

        if (IsStrict)
        {
            return _declaredSeasons.Contains(currentLink.SeasonNumber) ? MatchVerdict.Kept : MatchVerdict.Rejected;
        }

        Episode? selected = Select(candidates);

        return selected is not null && selected.Id != currentLink.TvdbId
            ? MatchVerdict.Rejected
            : MatchVerdict.Kept;
    }

    public bool Equals(SeasonConstraint? other) =>
        other is not null && IsStrict == other.IsStrict && _declaredSeasons.SequenceEqual(other._declaredSeasons);

    public override int GetHashCode()
    {
        HashCode hash = new();
        hash.Add(IsStrict);
        foreach (int season in _declaredSeasons)
        {
            hash.Add(season);
        }

        return hash.ToHashCode();
    }

    private IReadOnlyCollection<Episode> InPlay(IReadOnlyCollection<Episode> candidates) =>
        TryNarrowToDeclaredSeasons(candidates, out List<Episode> inDeclaredSeasons) ? inDeclaredSeasons : candidates;

    private bool TryNarrowToDeclaredSeasons(IReadOnlyCollection<Episode> candidates, out List<Episode> inDeclaredSeasons)
    {
        inDeclaredSeasons = [.. candidates.Where(x => _declaredSeasons.Contains(x.SeasonNumber))];

        return IsStrict || inDeclaredSeasons.Count > 0;
    }

    private static Episode? SingleOrNone(IReadOnlyCollection<Episode> candidates) =>
        candidates.Count == 1 ? candidates.First() : null;
}
