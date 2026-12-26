namespace Ruvarr.LibraryCheck;

/// <summary>
/// One library file the check proposes to replace, with what it compared, so a confirmation can see whether the
/// file changed since.
/// </summary>
internal sealed record LibraryCheckRow(
    string EpisodeRuvId,
    int ProgramRuvId,
    string ProgramName,
    string Label,
    string Title,
    double? StartCut,
    double? EndCut,
    bool RepairsMissingPicture,
    DateOnly? ExpiryDate,
    int SonarrSeriesId,
    IReadOnlyList<int> SonarrEpisodeIds,
    int EpisodeFileId,
    int LibrarySeconds);
