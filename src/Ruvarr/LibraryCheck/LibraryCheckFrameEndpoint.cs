namespace Ruvarr.LibraryCheck;

internal static class LibraryCheckFrameEndpoint
{
    internal const string Path = "/library-check/frames";

    internal static string UrlOf(LibraryCheckFrameId id) => $"{Path}/{id}";

    // Unauthenticated like the rest of the UI (docs/adr/0016). The file path is built only from an identifier
    // found in the current results, never from the request.
    internal static IEndpointRouteBuilder MapLibraryCheckFrames(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet($"{Path}/{{id}}", Get).AllowAnonymous();

        return endpoints;
    }

    private static IResult Get(string id, LibraryCheckService checks, LibraryCheckFrames frames)
    {
        if (!LibraryCheckFrameId.TryParse(id, out LibraryCheckFrameId frameId)
            || !checks.Current.Rows.SelectMany(r => r.FrameIds).Contains(frameId))
        {
            return Results.NotFound();
        }

        try
        {
            // Opened here, not by Results.PhysicalFile, so a frame deleted meanwhile is a 404 and not a 500.
#pragma warning disable CA2000 // The file result disposes the stream once it is sent.
            return Results.File(File.OpenRead(frames.PathOf(frameId)), "image/jpeg");
#pragma warning restore CA2000
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return Results.NotFound();
        }
    }
}
