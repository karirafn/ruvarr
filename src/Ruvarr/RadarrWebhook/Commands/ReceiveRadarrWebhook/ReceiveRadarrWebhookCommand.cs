namespace Ruvarr.RadarrWebhook.Commands.ReceiveRadarrWebhook;

// The subset of Radarr's webhook payload Ruvarr reads. Only used to pick the movie whose status is
// refreshed; nothing in it is stored.
internal sealed record ReceiveRadarrWebhookCommand(string? EventType, RadarrWebhookMovie? Movie);

internal sealed record RadarrWebhookMovie(int? TmdbId);