using System.Net;
using System.Text.Json;

using Microsoft.Extensions.Logging.Abstractions;

using Ruvarr.Abstractions;
using Ruvarr.Infrastructure.Radarr;
using Ruvarr.Infrastructure.Radarr.Models;
using Ruvarr.UnitTests.Infrastructure.Sonarr.SonarrClientTests;

using Shouldly;

namespace Ruvarr.UnitTests.Infrastructure.Radarr.RadarrClientTests;

public sealed class Notifications
{
    private static readonly RadarrNotification Notification = new()
    {
        Id = 7,
        Name = "Ruvarr",
        Implementation = "Webhook",
        ConfigContract = "WebhookSettings",
        Fields = [new RadarrNotificationField("url", JsonSerializer.SerializeToElement("http://10.0.0.5:8080/api/radarr/webhook"))],
        OnDownload = true,
    };

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000", Justification = "HttpClient disposal is not needed for an in-memory handler")]
    private static RadarrClient CreateSut(RecordingHttpMessageHandler handler) =>
        new(NullLogger<RadarrClient>.Instance, new HttpClient(handler) { BaseAddress = new Uri("http://radarr.local") });

    [Fact]
    public async Task GetNotificationsAsync_ParsesRadarrResponse()
    {
        // Arrange
        using RecordingHttpMessageHandler handler = new(HttpStatusCode.OK, RadarrFixtures.Load(RadarrFixtures.NotificationList));
        RadarrClient sut = CreateSut(handler);

        // Act
        Result<IReadOnlyList<RadarrNotification>> result = await sut.GetNotificationsAsync(TestContext.Current.CancellationToken);

        // Assert
        handler.Path.ShouldBe("/api/v3/notification");
        result.IsSuccess.ShouldBeTrue();
        RadarrNotification notification = result.FromResult().ShouldHaveSingleItem();
        notification.Id.ShouldBe(1);
        notification.Name.ShouldBe("Ruvarr");
        notification.Implementation.ShouldBe("Webhook");
        notification.OnDownload.ShouldBeTrue();
        notification.OnMovieDelete.ShouldBeTrue();
        notification.OnMovieFileDelete.ShouldBeTrue();
        notification.OnGrab.ShouldBeFalse();
        notification.Fields.Single(f => f.Name == "url").Value!.Value.GetString()
            .ShouldBe("http://localhost:9999/api/radarr/webhook");
    }

    [Fact]
    public async Task GetNotificationsAsync_ReturnsFailure_WhenRadarrFails()
    {
        // Arrange
        using RecordingHttpMessageHandler handler = new(HttpStatusCode.Unauthorized);
        RadarrClient sut = CreateSut(handler);

        // Act
        Result<IReadOnlyList<RadarrNotification>> result = await sut.GetNotificationsAsync(TestContext.Current.CancellationToken);

        // Assert
        result.IsFailure.ShouldBeTrue();
    }

    [Fact]
    public async Task TestNotificationAsync_PostsNotificationToTestEndpoint()
    {
        // Arrange
        using RecordingHttpMessageHandler handler = new(HttpStatusCode.OK);
        RadarrClient sut = CreateSut(handler);

        // Act
        RuvarrResult result = await sut.TestNotificationAsync(Notification, TestContext.Current.CancellationToken);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        handler.Method.ShouldBe(HttpMethod.Post);
        handler.Path.ShouldBe("/api/v3/notification/test");
        using JsonDocument body = JsonDocument.Parse(handler.RequestBody!);
        body.RootElement.GetProperty("implementation").GetString().ShouldBe("Webhook");
        body.RootElement.GetProperty("onDownload").GetBoolean().ShouldBeTrue();
        body.RootElement.GetProperty("fields")[0].GetProperty("value").GetString()
            .ShouldBe("http://10.0.0.5:8080/api/radarr/webhook");
    }

    // Radarr 7 answered a test against a refused callback with 500; like Sonarr it can also answer 400
    // for a rejected response. Both mean the test did not pass.
    [Theory]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task TestNotificationAsync_ReturnsFailure_WhenRadarrRejectsTest(HttpStatusCode statusCode)
    {
        // Arrange
        using RecordingHttpMessageHandler handler = new(statusCode);
        RadarrClient sut = CreateSut(handler);

        // Act
        RuvarrResult result = await sut.TestNotificationAsync(Notification, TestContext.Current.CancellationToken);

        // Assert
        result.IsFailure.ShouldBeTrue();
    }

    [Fact]
    public async Task TestNotificationAsync_ReturnsFailure_WhenRadarrIsUnreachable()
    {
        // Arrange
        using RecordingHttpMessageHandler handler = new(HttpStatusCode.OK) { ThrowOnSend = new HttpRequestException("refused") };
        RadarrClient sut = CreateSut(handler);

        // Act
        RuvarrResult result = await sut.TestNotificationAsync(Notification, TestContext.Current.CancellationToken);

        // Assert
        result.IsFailure.ShouldBeTrue();
    }

    [Fact]
    public async Task CreateNotificationAsync_PostsNotification()
    {
        // Arrange
        using RecordingHttpMessageHandler handler = new(HttpStatusCode.Created);
        RadarrClient sut = CreateSut(handler);

        // Act
        RuvarrResult result = await sut.CreateNotificationAsync(Notification with { Id = null }, TestContext.Current.CancellationToken);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        handler.Method.ShouldBe(HttpMethod.Post);
        handler.Path.ShouldBe("/api/v3/notification");
        using JsonDocument body = JsonDocument.Parse(handler.RequestBody!);
        body.RootElement.TryGetProperty("id", out _).ShouldBeFalse();
    }

    [Fact]
    public async Task CreateNotificationAsync_ReturnsFailure_WhenRadarrRejects()
    {
        // Arrange
        using RecordingHttpMessageHandler handler = new(HttpStatusCode.BadRequest);
        RadarrClient sut = CreateSut(handler);

        // Act
        RuvarrResult result = await sut.CreateNotificationAsync(Notification, TestContext.Current.CancellationToken);

        // Assert
        result.IsFailure.ShouldBeTrue();
    }

    [Fact]
    public async Task UpdateNotificationAsync_PutsNotificationById()
    {
        // Arrange
        using RecordingHttpMessageHandler handler = new(HttpStatusCode.Accepted);
        RadarrClient sut = CreateSut(handler);

        // Act
        RuvarrResult result = await sut.UpdateNotificationAsync(7, Notification, TestContext.Current.CancellationToken);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        handler.Method.ShouldBe(HttpMethod.Put);
        handler.Path.ShouldBe("/api/v3/notification/7");
        using JsonDocument body = JsonDocument.Parse(handler.RequestBody!);
        body.RootElement.GetProperty("id").GetInt32().ShouldBe(7);
    }
}