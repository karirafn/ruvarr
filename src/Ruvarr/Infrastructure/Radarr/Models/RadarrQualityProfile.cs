namespace Ruvarr.Infrastructure.Radarr.Models;

// The fields of Radarr's QualityProfileResource that the add dialog needs.
public sealed record class RadarrQualityProfile(int Id, string Name);
