using Ruvarr.Abstractions;

namespace Ruvarr.Infrastructure.Radarr;

public static class RadarrErrors
{
    public const string AddMovieFailedCode = "Radarr.AddMovieFailed";
    public const string InvalidRootFolderPathCode = "Radarr.InvalidRootFolderPath";
    public const string InvalidQualityProfileIdCode = "Radarr.InvalidQualityProfileId";
    public const string UnreachableCode = "Radarr.Unreachable";

    public static readonly RuvarrError AddMovieFailed = new(AddMovieFailedCode, "Failed to add movie to Radarr.");
    public static readonly RuvarrError InvalidRootFolderPath = new(InvalidRootFolderPathCode, "The specified root folder path is not configured in Radarr.");
    public static readonly RuvarrError InvalidQualityProfileId = new(InvalidQualityProfileIdCode, "The specified quality profile ID is not configured in Radarr.");
    public static readonly RuvarrError Unreachable = new(UnreachableCode, "Could not connect to Radarr.");
}
