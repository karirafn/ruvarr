using Ruvarr.Contracts;

namespace Ruvarr.Programs.Components;

/// <summary>
/// What the Match dialog needs to search TMDB instead of TVDB. <c>FallbackSearchText</c> is searched when
/// <c>SearchText</c> finds nothing; null means no second search.
/// </summary>
public sealed record TmdbMatchInput(string SearchText, string? FallbackSearchText, int? RuvRuntimeMinutes, int? CurrentTmdbId)
{
    /// <summary>
    /// A movie candidate or a program already matched to TMDB is matched to a movie; any other program to a TVDB
    /// series.
    /// </summary>
    public static TmdbMatchInput? For(ProgramSummary program)
    {
        ArgumentNullException.ThrowIfNull(program);

        if (!program.IsMovieCandidate && !program.IsMovieMatch)
        {
            return null;
        }

        return For(program.ProgramName, program.ForeignName, program.RuvRuntimeMinutes, program.TmdbMovieId);
    }

    /// <summary>
    /// Searches the foreign name first, as the automatic TMDB lookup does, and the RÚV name when that finds nothing:
    /// RÚV's foreign name is not always a title. A blank foreign name, or one equal to the RÚV name, gives one search.
    /// </summary>
    public static TmdbMatchInput For(string ruvName, string? foreignName, int? ruvRuntimeMinutes, int? currentTmdbId)
    {
        ArgumentNullException.ThrowIfNull(ruvName);

        string? foreign = foreignName?.Trim();
        return string.IsNullOrEmpty(foreign) || string.Equals(foreign, ruvName.Trim(), StringComparison.Ordinal)
            ? new TmdbMatchInput(ruvName, null, ruvRuntimeMinutes, currentTmdbId)
            : new TmdbMatchInput(foreign, ruvName, ruvRuntimeMinutes, currentTmdbId);
    }
}
