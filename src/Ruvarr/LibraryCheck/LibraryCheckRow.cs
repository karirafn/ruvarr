namespace Ruvarr.LibraryCheck;

/// <summary>
/// One library file the check proposes to replace, with what it compared, so a confirmation can see whether the
/// file changed since. An end with no cut has no frames.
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
    int LibrarySeconds,
    CutFrames? StartFrames = null,
    CutFrames? EndFrames = null)
{
    public IEnumerable<LibraryCheckFrameId> FrameIds =>
        (StartFrames?.Ids ?? []).Concat(EndFrames?.Ids ?? []);
}
