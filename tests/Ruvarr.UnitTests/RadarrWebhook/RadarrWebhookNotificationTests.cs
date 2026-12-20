using System.Text.Json;

using Ruvarr.Abstractions;
using Ruvarr.Infrastructure.Radarr.Models;
using Ruvarr.RadarrWebhook;
using Ruvarr.UnitTests.Infrastructure.Radarr;

using Shouldly;

namespace Ruvarr.UnitTests.RadarrWebhook;

public sealed class RadarrWebhookNotificationTests
{
    private static readonly Uri CallbackUrl = new("http://localhost:9999/api/radarr/webhook");

    private static readonly string[] EnabledTriggers =
        ["onDownload", "onUpgrade", "onRename", "onMovieFileDelete", "onMovieDelete"];

    private static JsonElement WebhookSchema()
    {
        using JsonDocument schema = JsonDocument.Parse(RadarrFixtures.Load(RadarrFixtures.NotificationSchemaWebhook));
        return schema.RootElement.EnumerateArray()
            .Single(x => x.GetProperty("implementation").GetString() == "Webhook")
            .Clone();
    }

    private static JsonElement Serialize(RadarrNotification notification) =>
        JsonSerializer.SerializeToElement(notification, RuvarrJson.Default);

    [Fact]
    public void For_UsesImplementationAndConfigContractFromRadarrSchema()
    {
        // Arrange
        JsonElement schema = WebhookSchema();

        // Act
        RadarrNotification notification = RadarrWebhookNotification.For(CallbackUrl);

        // Assert
        notification.Name.ShouldBe("Ruvarr");
        notification.Implementation.ShouldBe(schema.GetProperty("implementation").GetString());
        notification.ConfigContract.ShouldBe(schema.GetProperty("configContract").GetString());
    }

    [Fact]
    public void For_SendsOnlyFieldsDeclaredByRadarrSchema()
    {
        // Arrange
        HashSet<string?> schemaFields = [.. WebhookSchema().GetProperty("fields").EnumerateArray()
            .Select(f => f.GetProperty("name").GetString())];

        // Act
        RadarrNotification notification = RadarrWebhookNotification.For(CallbackUrl);

        // Assert
        notification.Fields.ShouldAllBe(f => schemaFields.Contains(f.Name));
    }

    [Fact]
    public void For_SetsUrlFieldToCallbackUrl()
    {
        // Act
        RadarrNotification notification = RadarrWebhookNotification.For(CallbackUrl);

        // Assert
        notification.Fields.Single(f => f.Name == "url").Value!.Value.GetString().ShouldBe(CallbackUrl.AbsoluteUri);
    }

    [Fact]
    public void For_SetsMethodFieldToTheSchemaValueForPost()
    {
        // Arrange
        int postValue = WebhookSchema().GetProperty("fields").EnumerateArray()
            .Single(f => f.GetProperty("name").GetString() == "method")
            .GetProperty("selectOptions").EnumerateArray()
            .Single(o => o.GetProperty("name").GetString() == "POST")
            .GetProperty("value").GetInt32();

        // Act
        RadarrNotification notification = RadarrWebhookNotification.For(CallbackUrl);

        // Assert
        notification.Fields.Single(f => f.Name == "method").Value!.Value.GetInt32().ShouldBe(postValue);
    }

    [Fact]
    public void For_SendsEveryTriggerFlagInRadarrSchema()
    {
        // Arrange
        string[] schemaTriggers = [.. WebhookSchema().EnumerateObject()
            .Where(p => p.Value.ValueKind is JsonValueKind.True or JsonValueKind.False)
            .Where(p => !p.Name.StartsWith("supports", StringComparison.Ordinal))
            .Select(p => p.Name)];

        // Act
        JsonElement json = Serialize(RadarrWebhookNotification.For(CallbackUrl));

        // Assert
        schemaTriggers.ShouldNotBeEmpty();
        schemaTriggers.Where(name => !json.TryGetProperty(name, out JsonElement _)).ShouldBeEmpty();
    }

    [Fact]
    public void For_EnablesOnlyFileAndMovieDeleteTriggers()
    {
        // Act
        JsonElement json = Serialize(RadarrWebhookNotification.For(CallbackUrl));

        // Assert
        foreach (JsonProperty property in json.EnumerateObject().Where(p => p.Value.ValueKind is JsonValueKind.True or JsonValueKind.False))
        {
            property.Value.GetBoolean().ShouldBe(EnabledTriggers.Contains(property.Name), property.Name);
        }
    }

    [Fact]
    public void IsRegisteredAt_IsTrue_ForNotificationRadarrStoredFromOurDefinition()
    {
        // Arrange
        RadarrNotification stored = StoredNotification();

        // Act
        bool result = RadarrWebhookNotification.IsRegisteredAt(stored, CallbackUrl);

        // Assert
        result.ShouldBeTrue();
    }

    [Fact]
    public void IsRegisteredAt_IsFalse_WhenUrlDiffers()
    {
        // Arrange
        RadarrNotification stored = StoredNotification();

        // Act
        bool result = RadarrWebhookNotification.IsRegisteredAt(stored, new Uri("http://10.0.0.9:8080/api/radarr/webhook"));

        // Assert
        result.ShouldBeFalse();
    }

    [Fact]
    public void IsRegisteredAt_IsFalse_WhenATriggerDiffers()
    {
        // Arrange
        RadarrNotification stored = StoredNotification() with { OnGrab = true };

        // Act
        bool result = RadarrWebhookNotification.IsRegisteredAt(stored, CallbackUrl);

        // Assert
        result.ShouldBeFalse();
    }

    [Fact]
    public void IsRegisteredAt_IsFalse_WhenMethodIsNotPost()
    {
        // Arrange
        RadarrNotification stored = StoredNotification();
        stored = stored with
        {
            Fields = [.. stored.Fields.Select(f => f.Name == "method" ? f with { Value = JsonSerializer.SerializeToElement(2) } : f)],
        };

        // Act
        bool result = RadarrWebhookNotification.IsRegisteredAt(stored, CallbackUrl);

        // Assert
        result.ShouldBeFalse();
    }

    private static RadarrNotification StoredNotification() =>
        JsonSerializer.Deserialize<IReadOnlyList<RadarrNotification>>(
            RadarrFixtures.Load(RadarrFixtures.NotificationList), RuvarrJson.Default)!.Single();
}