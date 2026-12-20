namespace Ruvarr.Infrastructure.Radarr.Models;

// The fields of Radarr's RootFolderResource that the add dialog needs.
public sealed record class RadarrRootFolder(int Id, string Path);
