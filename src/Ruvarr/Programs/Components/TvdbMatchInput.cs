using Ruvarr.Contracts;

namespace Ruvarr.Programs.Components;

/// <summary>
/// What the Match dialog needs to search TVDB. <c>FallbackSearchText</c> is searched when <c>SearchText</c> finds
/// nothing; null means no second search. <c>Current</c> is the series the program is matched to, listed whatever the
/// search finds.
/// </summary>
public sealed record TvdbMatchInput(string SearchText, string? FallbackSearchText, TvdbSeriesSuggestion? Current)
{
    public static TvdbMatchInput For(ProgramSummary program)
    {
        ArgumentNullException.ThrowIfNull(program);

        return For(program.ProgramName, program.ForeignName, program.TvdbSeriesId, program.SeriesName);
    }

    /// <summary>
    /// Searches the RÚV name first, then the foreign name, as the automatic TVDB lookup does. A blank foreign name, or
    /// one equal to the RÚV name, gives one search.
    /// </summary>
    public static TvdbMatchInput For(string ruvName, string? foreignName, int? currentTvdbSeriesId, string? currentSeriesName)
    {
        ArgumentNullException.ThrowIfNull(ruvName);

        string? foreign = foreignName?.Trim();
        string? fallback = string.IsNullOrEmpty(foreign) || string.Equals(foreign, ruvName.Trim(), StringComparison.Ordinal)
            ? null
            : foreign;
        TvdbSeriesSuggestion? current = currentTvdbSeriesId is int id && currentSeriesName is not null
            ? new TvdbSeriesSuggestion(id, currentSeriesName, Year: null)
            : null;
        return new TvdbMatchInput(ruvName, fallback, current);
    }
}
