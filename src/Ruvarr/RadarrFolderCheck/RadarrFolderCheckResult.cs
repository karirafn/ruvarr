namespace Ruvarr.RadarrFolderCheck;

public sealed record RadarrFolderCheckResult(RadarrFolderCheckStatus Status, string Folder, DateTimeOffset CheckedAt);
