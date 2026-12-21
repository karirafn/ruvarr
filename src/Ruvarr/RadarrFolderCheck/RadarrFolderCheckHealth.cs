namespace Ruvarr.RadarrFolderCheck;

// In-memory like SonarrFolderCheckHealth: the check runs at startup, so a restart loses nothing that matters.
internal sealed class RadarrFolderCheckHealth
{
    private readonly Lock _lock = new();
    private RadarrFolderCheckResult? _lastResult;

    // Null until a check has run while Radarr is configured, which reads as Unknown.
    public RadarrFolderCheckResult? LastResult
    {
        get { lock (_lock) { return _lastResult; } }
    }

    public RadarrFolderCheckStatus Status => LastResult?.Status ?? RadarrFolderCheckStatus.Unknown;

    public void Record(RadarrFolderCheckResult result)
    {
        ArgumentNullException.ThrowIfNull(result);

        lock (_lock)
        {
            _lastResult = result;
        }
    }

    public void Clear()
    {
        lock (_lock)
        {
            _lastResult = null;
        }
    }
}
