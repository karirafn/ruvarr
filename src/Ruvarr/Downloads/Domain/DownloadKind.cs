namespace Ruvarr.Downloads.Domain;

/// <summary>What a download item holds, which decides its completed directory and the service that imports it.</summary>
internal enum DownloadKind
{
    Episode,
    Movie,
}
