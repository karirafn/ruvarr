using System.Reflection;
using System.Text;

using Shouldly;

namespace Ruvarr.UnitTests.Infrastructure.Radarr;

// Captured from a real Radarr v7.0.3 (lscr.io/linuxserver/radarr): GET api/v3/notification/schema
// (Webhook entry), GET api/v3/notification after creating the Ruvarr webhook, the body Radarr POSTs
// to a webhook on "Test", and the body it POSTs when a movie is deleted.
internal static class RadarrFixtures
{
    public const string NotificationSchemaWebhook = "notification-schema-webhook.json";
    public const string NotificationList = "notification-list.json";
    public const string WebhookTestPayload = "webhook-test-payload.json";
    public const string WebhookMovieDeletePayload = "webhook-movie-delete-payload.json";

    public static string Load(string filename)
    {
        Assembly assembly = Assembly.GetExecutingAssembly();
        string resourceName = $"Ruvarr.UnitTests.Infrastructure.Radarr.Fixtures.{filename}";
        using Stream? stream = assembly.GetManifestResourceStream(resourceName);
        stream.ShouldNotBeNull($"Embedded resource '{resourceName}' not found in assembly.");
        using StreamReader reader = new(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }
}