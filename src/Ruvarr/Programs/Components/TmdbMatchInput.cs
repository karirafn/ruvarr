using Ruvarr.Contracts;

namespace Ruvarr.Programs.Components;

/// <summary>What the Match dialog needs to search TMDB instead of TVDB.</summary>
public sealed record TmdbMatchInput(string SearchText, int? RuvRuntimeMinutes, int? CurrentTmdbId)
{
    /// <summary>
    /// A movie candidate or a program already matched to TMDB is matched to a movie; any other program to a TVDB
    /// series. The search text is the foreign name when RÚV gives one, as the automatic TMDB lookup searches.
    /// </summary>
    public static TmdbMatchInput? For(ProgramSummary program)
    {
        ArgumentNullException.ThrowIfNull(program);

        if (!program.IsMovieCandidate && !program.IsMovieMatch)
        {
            return null;
        }

        string searchText = string.IsNullOrWhiteSpace(program.ForeignName) ? program.ProgramName : program.ForeignName;
        return new TmdbMatchInput(searchText, program.RuvRuntimeMinutes, program.TmdbMovieId);
    }
}
