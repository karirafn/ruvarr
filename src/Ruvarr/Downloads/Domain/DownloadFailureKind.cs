namespace Ruvarr.Downloads.Domain;

internal enum DownloadFailureKind
{
    Unclassified,
    SonarrCannotSeeDownloadFolder,
    RadarrCannotSeeDownloadFolder,
}
