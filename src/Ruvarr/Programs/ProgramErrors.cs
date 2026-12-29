using Ruvarr.Abstractions;

namespace Ruvarr.Programs;

public static class ProgramErrors
{
    public const string ProgramNotFoundCode = "Programs.NotFound";
    public const string EpisodeNotFoundCode = "Episodes.NotFound";

    public static RuvarrError ProgramNotFound => new(
        ProgramNotFoundCode,
        "Program not found.");

    public static RuvarrError ProgramNotMatched => new(
        "Programs.NotMatched",
        "Program is not matched.");

    public static RuvarrError EpisodeNotFound => new(
        EpisodeNotFoundCode,
        "Episode not found.");

    public static RuvarrError ProgramEpisodeCountMismatch => new(
        "Programs.EpisodeCountMismatch",
        "Program episode count does not match TVDB episode count");

    public static RuvarrError UnparsableEpisodeTitle => new(
        "Episodes.UnparsableTitle",
        "Episode titles must be on start with 'Þáttur' followed by an integer for them to be parsable.");

    public static RuvarrError TvdbSeriesIdOutOfRange => new(
        "Programs.TvdbSeriesIdOutOfRange",
        "TVDB series ID must be between 1 and 10,000,000.");

    public static RuvarrError TmdbMovieIdOutOfRange => new(
        "Programs.TmdbMovieIdOutOfRange",
        "TMDB movie ID must be between 1 and 10,000,000.");

    public static RuvarrError SeasonUndetermined => new(
        "Episodes.SeasonUndetermined",
        "TVDB has multiple seasons. Failed to determine which season the RÚV episodes are from.");

    public static RuvarrError ManualSeasonsEmpty => new(
        "Programs.ManualSeasons.Empty",
        "Choose at least one season.");

    public static RuvarrError ManualSeasonNotInSeries => new(
        "Programs.ManualSeasons.NotInSeries",
        "Each season must be one of the TVDB series' regular seasons.");

    public static RuvarrError ManualSeasonsRequireSeries => new(
        "Programs.ManualSeasons.NoSeries",
        "Seasons can only be set on a program matched to a TVDB series.");

    public static RuvarrError DownloadRunning => new(
        "Programs.DownloadRunning",
        "A download of this program is running. Try again when it has finished.");

    public static RuvarrError TooManyTvdbIds => new(
        "Episodes.TooManyTvdbIds",
        "Cannot match more than 10 TVDB episodes at once.");
}