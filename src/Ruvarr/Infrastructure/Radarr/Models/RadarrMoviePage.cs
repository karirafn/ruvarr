namespace Ruvarr.Infrastructure.Radarr.Models;

public sealed record class RadarrMoviePage(
    int Page,
    int PageSize,
    int TotalRecords,
    IReadOnlyList<RadarrMovie> Records);