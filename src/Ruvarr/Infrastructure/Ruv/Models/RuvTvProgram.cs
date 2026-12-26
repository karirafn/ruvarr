using System.Text.Json.Serialization;

namespace Ruvarr.Infrastructure.Ruv.Models;

internal sealed record class RuvTvProgram(
    [property: JsonPropertyName("id")] int Id,
    [property: JsonPropertyName("title")] string Title,
    [property: JsonPropertyName("foreign_title")] string? ForeignTitle,
    [property: JsonPropertyName("slug")] string? Slug,
    [property: JsonPropertyName("image")] Uri? Image,
    [property: JsonPropertyName("description")] IReadOnlyList<string> Description,
    [property: JsonPropertyName("multiple_episodes")] bool MultipleEpisodes,
    [property: JsonPropertyName("episodes")] IReadOnlyList<RuvTvEpisode> Episodes,
    [property: JsonPropertyName("web_available_episodes")] int WebAvailableEpisodes,
    [property: JsonPropertyName("channel")] string Channel,
    [property: JsonPropertyName("categories")] IReadOnlyList<RuvCategory>? Categories)
{
    private const string FilmCategorySlug = "kvikmyndir";
    private static readonly string[] MovieCategorySlugs = [FilmCategorySlug, "heimildarefni"];

    [JsonIgnore]
    public bool IsMovieCandidate =>
        !MultipleEpisodes && Categories?.Any(x => MovieCategorySlugs.Contains(x.Slug, StringComparer.Ordinal)) == true;

    [JsonIgnore]
    public bool IsFilm =>
        Categories?.Any(x => string.Equals(x.Slug, FilmCategorySlug, StringComparison.Ordinal)) == true;
}
