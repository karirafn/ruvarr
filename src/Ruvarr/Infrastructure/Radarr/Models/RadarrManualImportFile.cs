using System.Text.Json;

namespace Ruvarr.Infrastructure.Radarr.Models;

// The fields of Radarr's ManualImportResource that the import needs. Quality and languages are kept as Radarr
// sent them, because Ruvarr hands them back unchanged in the ManualImport command.
internal sealed record class RadarrManualImportFile(
    string Path,
    JsonElement Quality,
    JsonElement Languages);