using System.Text.Json.Serialization;

namespace Ruvarr.Infrastructure.Tvdb.Models;

public sealed record class SeriesNetworks(
    [property: JsonPropertyName("originalNetwork")] Company? OriginalNetwork,
    [property: JsonPropertyName("latestNetwork")] Company? LatestNetwork)
{
    private const string RuvSlug = "ruv";

    public bool IsRuv => (OriginalNetwork ?? LatestNetwork)?.Slug == RuvSlug;
}
