namespace Ruvarr.LibraryCheck;

/// <summary>
/// The pictures of the current library check's cuts, one JPEG per frame named by its
/// <see cref="LibraryCheckFrameId"/>. A frame is kept only while its row is in the current results.
/// </summary>
internal sealed class LibraryCheckFrames(string directory, ILogger<LibraryCheckFrames> logger)
{
    public static readonly string DefaultDirectory = Path.Combine("data", "library-check-frames");

    private const string Extension = ".jpg";

    /// <summary>A path, not yet created, for the frames FFmpeg writes while one file is measured.</summary>
    public string NewWorkFolder() => Path.Combine(directory, $"work-{Guid.NewGuid():N}");

    /// <summary>Moves a frame into the store, or returns null when there is none or it can't be moved.</summary>
    public LibraryCheckFrameId? Keep(string? frame)
    {
        if (frame is null)
        {
            return null;
        }

        LibraryCheckFrameId id = LibraryCheckFrameId.New();
        try
        {
            File.Move(frame, PathOf(id));
            return id;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Could not keep the picture {Frame} of a library check cut; showing the cut without it", frame);
            return null;
        }
    }

    public string PathOf(LibraryCheckFrameId id) => Path.Combine(directory, id + Extension);

    public void Delete(IEnumerable<LibraryCheckFrameId> ids)
    {
        ArgumentNullException.ThrowIfNull(ids);

        foreach (LibraryCheckFrameId id in ids)
        {
            Try(() => File.Delete(PathOf(id)));
        }
    }

    public void DeleteFolder(string folder) => Try(() =>
    {
        if (Directory.Exists(folder))
        {
            Directory.Delete(folder, recursive: true);
        }
    });

    /// <summary>Deletes every frame and work folder.</summary>
    public void Clear() => DeleteFolder(directory);

    // A frame left behind is removed by the next Clear, so a failed delete must not stop a check or startup.
    private void Try(Action delete)
    {
        try
        {
            delete();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Could not delete library check pictures under {Directory}", directory);
        }
    }
}
