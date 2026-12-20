using System.Text.Json.Serialization;

namespace Ruvarr.Settings;

internal sealed record RuvarrSettings(
    string SonarrBaseAddress = "",
    string SonarrApiKey = "",
    string TvdbApiKey = "",
    string TmdbApiKey = "",
    string EpisodeDownloadDirectory = "tv",
    string MovieDownloadDirectory = "movies",
    string RadarrBaseAddress = "",
    string RadarrApiKey = "")
{
    public const string DefaultDownloadsRoot = "/downloads";

    // The root is decided by the container mount, so it comes from deployment configuration, not settings.json.
    [JsonIgnore]
    public string DownloadsRoot { get; init; } = DefaultDownloadsRoot;

    public bool IslTranslationBackfillComplete { get; init; }

    public IReadOnlyList<string> IgnoredChannels { get; init; } = ["Fréttastofa sjónvarps", "Íþróttadeild", "Rás 1", "Sameiginleg markaðsmál", "Rás 2"];

    public IReadOnlyList<string> IgnoredPrograms { get; init; } = ["Fréttir", "Kastljós"];

    public bool IsTvdbConfigured => !string.IsNullOrWhiteSpace(TvdbApiKey);

    public bool IsTmdbConfigured => !string.IsNullOrWhiteSpace(TmdbApiKey);

    public bool IsSonarrConfigured => !string.IsNullOrWhiteSpace(SonarrBaseAddress) && !string.IsNullOrWhiteSpace(SonarrApiKey);

    public bool IsRadarrConfigured => !string.IsNullOrWhiteSpace(RadarrBaseAddress) && !string.IsNullOrWhiteSpace(RadarrApiKey);

    public bool IsReady => IsTvdbConfigured && IsTmdbConfigured && IsSonarrConfigured;

    public string ResolvedEpisodeDownloadDirectory => Path.Join(DownloadsRoot, EpisodeDownloadDirectory);

    public string ResolvedMovieDownloadDirectory => Path.Join(DownloadsRoot, MovieDownloadDirectory);

    public string ResolvedIncompleteDirectory => Path.Join(DownloadsRoot, "incomplete");

    public static RuvarrSettings Empty => new();
}
