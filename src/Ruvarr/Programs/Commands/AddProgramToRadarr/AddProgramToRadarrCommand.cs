namespace Ruvarr.Programs.Commands.AddProgramToRadarr;

public sealed record AddProgramToRadarrCommand(int RuvId, int QualityProfileId, string RootFolderPath);
