using System.Text.Json.Serialization;

namespace Ruvarr.Infrastructure.Ruv.Models;

internal sealed record class RuvCategory(
    [property: JsonPropertyName("slug")] string? Slug);
