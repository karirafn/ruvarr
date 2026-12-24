namespace Ruvarr.Programs.Queries.GetProgram;

// Sonarr routes a series page at /series/:titleSlug; Radarr routes a movie page at /movie/:titleSlug, where a
// movie's titleSlug is its TMDB id. A base address with a URL base keeps that path, with or without a trailing '/'.
internal static class ArrLinks
{
    public static Uri? SonarrSeries(string baseAddress, string titleSlug) =>
        Join(baseAddress, $"series/{Uri.EscapeDataString(titleSlug)}");

    public static Uri? RadarrMovie(string baseAddress, int tmdbId) =>
        Join(baseAddress, $"movie/{tmdbId}");

    private static Uri? Join(string baseAddress, string path)
    {
        if (!Uri.TryCreate(baseAddress, UriKind.Absolute, out Uri? baseUri)
            || (baseUri.Scheme != Uri.UriSchemeHttp && baseUri.Scheme != Uri.UriSchemeHttps))
        {
            return null;
        }

        return new Uri($"{baseUri.GetLeftPart(UriPartial.Path).TrimEnd('/')}/{path}");
    }
}
