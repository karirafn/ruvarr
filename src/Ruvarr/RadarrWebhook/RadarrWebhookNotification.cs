using System.Text.Json;

using Ruvarr.Infrastructure.Radarr.Models;

namespace Ruvarr.RadarrWebhook;

// The Webhook entry Ruvarr keeps registered in Radarr's Connect settings. Names and value
// encodings are pinned against GET api/v3/notification/schema from a real Radarr v7.
internal static class RadarrWebhookNotification
{
    internal const string Name = "Ruvarr";

    private const string Implementation = "Webhook";
    private const string ConfigContract = "WebhookSettings";
    private const string UrlField = "url";
    private const string MethodField = "method";
    private const int PostMethod = 1;

    // OnMovieFileDeleteForUpgrade stays off: an upgrade already delivers Download.
    internal static RadarrNotification For(Uri callbackUrl)
    {
        ArgumentNullException.ThrowIfNull(callbackUrl);

        return new RadarrNotification
        {
            Name = Name,
            Implementation = Implementation,
            ConfigContract = ConfigContract,
            Fields =
            [
                new RadarrNotificationField(UrlField, JsonSerializer.SerializeToElement(callbackUrl.AbsoluteUri)),
                new RadarrNotificationField(MethodField, JsonSerializer.SerializeToElement(PostMethod)),
            ],
            OnDownload = true,
            OnUpgrade = true,
            OnRename = true,
            OnMovieFileDelete = true,
            OnMovieDelete = true,
        };
    }

    internal static bool IsRuvarr(RadarrNotification notification)
    {
        ArgumentNullException.ThrowIfNull(notification);

        return notification.Name == Name;
    }

    internal static bool IsRegisteredAt(RadarrNotification notification, Uri callbackUrl)
    {
        ArgumentNullException.ThrowIfNull(notification);

        RadarrNotification expected = For(callbackUrl);

        // Fields and tags are compared separately; record equality covers name, contract and every trigger flag.
        bool sameDefinition = notification with { Id = null, Fields = expected.Fields, Tags = expected.Tags } == expected;

        return sameDefinition
            && FieldValue(notification, UrlField) is { ValueKind: JsonValueKind.String } url
            && url.GetString() == callbackUrl.AbsoluteUri
            && FieldValue(notification, MethodField) is { ValueKind: JsonValueKind.Number } method
            && method.TryGetInt32(out int methodValue)
            && methodValue == PostMethod;
    }

    private static JsonElement? FieldValue(RadarrNotification notification, string name) =>
        notification.Fields.FirstOrDefault(f => f.Name == name)?.Value;
}