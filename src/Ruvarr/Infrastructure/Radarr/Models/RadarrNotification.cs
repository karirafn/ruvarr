using System.Text.Json;
using System.Text.Json.Serialization;

namespace Ruvarr.Infrastructure.Radarr.Models;

// Radarr's NotificationResource (api/v3/notification). Field values are polymorphic
// (string, number, list) depending on the field type in the notification schema.
internal sealed record RadarrNotification
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? Id { get; init; }

    public required string Name { get; init; }

    public required string Implementation { get; init; }

    public required string ConfigContract { get; init; }

    public required IReadOnlyList<RadarrNotificationField> Fields { get; init; }

    public IReadOnlyList<int> Tags { get; init; } = [];

    public bool OnGrab { get; init; }

    public bool OnDownload { get; init; }

    public bool OnUpgrade { get; init; }

    public bool OnRename { get; init; }

    public bool OnMovieAdded { get; init; }

    public bool OnMovieDelete { get; init; }

    public bool OnMovieFileDelete { get; init; }

    public bool OnMovieFileDeleteForUpgrade { get; init; }

    public bool OnHealthIssue { get; init; }

    public bool IncludeHealthWarnings { get; init; }

    public bool OnHealthRestored { get; init; }

    public bool OnApplicationUpdate { get; init; }

    public bool OnManualInteractionRequired { get; init; }
}

internal sealed record RadarrNotificationField(string Name, JsonElement? Value);