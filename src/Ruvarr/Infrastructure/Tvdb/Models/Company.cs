using System.Text.Json.Serialization;

namespace Ruvarr.Infrastructure.Tvdb.Models;

public sealed record class Company(
    [property: JsonPropertyName("slug")] string? Slug);
