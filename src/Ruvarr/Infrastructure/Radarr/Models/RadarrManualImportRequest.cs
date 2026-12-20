using System.Text.Json;

namespace Ruvarr.Infrastructure.Radarr.Models;

// One file of Radarr's ManualImportCommand; the movie is named by id so Radarr never parses the file name (ADR 0018).
internal sealed record class RadarrManualImportRequest(
    string Path,
    int MovieId,
    JsonElement Quality,
    JsonElement Languages,
    string ReleaseGroup);