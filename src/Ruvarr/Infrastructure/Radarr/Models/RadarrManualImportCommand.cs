namespace Ruvarr.Infrastructure.Radarr.Models;

internal sealed record class RadarrManualImportCommand(IEnumerable<RadarrManualImportRequest> Files, string ImportMode = "Move")
{
    public string Name { get; } = "ManualImport";
}