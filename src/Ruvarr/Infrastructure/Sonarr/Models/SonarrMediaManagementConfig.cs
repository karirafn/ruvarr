namespace Ruvarr.Infrastructure.Sonarr.Models;

internal sealed record class SonarrMediaManagementConfig(string? RecycleBin)
{
    // Sonarr deletes a replaced file for good when no recycle bin folder is set.
    public bool IsRecycleBinSet => !string.IsNullOrWhiteSpace(RecycleBin);
}
