using NSubstitute;

using Ruvarr.Abstractions;
using Ruvarr.Infrastructure.Radarr;
using Ruvarr.Infrastructure.Radarr.Models;
using Ruvarr.Settings;
using Ruvarr.SonarrWebhook;
using Ruvarr.RadarrWebhook;
using Ruvarr.Testing.Logging;
using Ruvarr.Testing.Time;

using Shouldly;

namespace Ruvarr.UnitTests.RadarrWebhook.RadarrWebhookReconcilerTests;

public sealed class ReconcileAsync
{
    private static readonly DateTimeOffset Now = new(2026, 11, 10, 12, 0, 0, TimeSpan.Zero);
    private static readonly Uri RadarrBaseAddress = new("http://radarr:7878/");
    private static readonly Uri FirstCandidate = new("http://172.17.0.5:8080/api/radarr/webhook");
    private static readonly Uri SecondCandidate = new("http://ruvarr:8080/api/radarr/webhook");

    private readonly ISettingsStore _settingsStore = Substitute.For<ISettingsStore>();
    private readonly IRadarrClient _radarr = Substitute.For<IRadarrClient>();
    private readonly ICallbackUrlCandidates _candidates = Substitute.For<ICallbackUrlCandidates>();
    private readonly RadarrWebhookHealth _health = new();
    private readonly IDomainEventBroadcaster _broadcaster = Substitute.For<IDomainEventBroadcaster>();
    private readonly RecordingLogger<RadarrWebhookReconciler> _logger = new();

    public ReconcileAsync()
    {
        _settingsStore.Current.Returns(new RuvarrSettings(RadarrBaseAddress: RadarrBaseAddress.AbsoluteUri, RadarrApiKey: "key"));
        _candidates.Discover(RadarrBaseAddress, "/api/radarr/webhook").Returns([FirstCandidate, SecondCandidate]);
        GivenRadarrHasNotifications();
        _radarr.TestNotificationAsync(Arg.Any<RadarrNotification>(), Arg.Any<CancellationToken>()).Returns(RuvarrResult.Success);
        _radarr.CreateNotificationAsync(Arg.Any<RadarrNotification>(), Arg.Any<CancellationToken>()).Returns(RuvarrResult.Success);
        _radarr.UpdateNotificationAsync(Arg.Any<int>(), Arg.Any<RadarrNotification>(), Arg.Any<CancellationToken>()).Returns(RuvarrResult.Success);
    }

    private RadarrWebhookReconciler CreateSut() =>
        new(_settingsStore, _radarr, _candidates, _health, _broadcaster, new FixedTimeProvider(Now), _logger);

    private void GivenRadarrHasNotifications(params RadarrNotification[] notifications) =>
        _radarr.GetNotificationsAsync(Arg.Any<CancellationToken>())
            .Returns(new Result<IReadOnlyList<RadarrNotification>>(notifications));

    private void GivenCandidateFailsTest(Uri candidate) =>
        _radarr.TestNotificationAsync(Arg.Is<RadarrNotification>(n => RadarrWebhookNotification.IsRegisteredAt(n, candidate)), Arg.Any<CancellationToken>())
            .Returns(RuvarrResult.Failure(ApiClientErrors.RequestFailed));

    private static RadarrNotification Registered(Uri callbackUrl, int id = 4) =>
        RadarrWebhookNotification.For(callbackUrl) with { Id = id };

    private static bool IsFor(RadarrNotification notification, Uri callbackUrl) =>
        RadarrWebhookNotification.IsRegisteredAt(notification, callbackUrl);

    [Fact]
    public async Task CreatesNotificationWithFirstCandidateThatPassesRadarrTest()
    {
        // Arrange
        GivenCandidateFailsTest(FirstCandidate);

        // Act
        await CreateSut().ReconcileAsync(RadarrWebhookReconcileMode.KeepRegistered, TestContext.Current.CancellationToken);

        // Assert
        await _radarr.Received(1).CreateNotificationAsync(Arg.Is<RadarrNotification>(n => IsFor(n, SecondCandidate)), Arg.Any<CancellationToken>());
        RadarrWebhookReconcileOutcome outcome = _health.LastOutcome.ShouldNotBeNull();
        outcome.Status.ShouldBe(RadarrWebhookStatus.Registered);
        outcome.CallbackUrl.ShouldBe(SecondCandidate);
        outcome.AttemptedAt.ShouldBe(Now);
    }

    [Fact]
    public async Task TestsCandidatesInDiscoveryOrderAndStopsAtFirstPass()
    {
        // Act
        await CreateSut().ReconcileAsync(RadarrWebhookReconcileMode.KeepRegistered, TestContext.Current.CancellationToken);

        // Assert
        await _radarr.Received(1).TestNotificationAsync(Arg.Is<RadarrNotification>(n => IsFor(n, FirstCandidate)), Arg.Any<CancellationToken>());
        await _radarr.DidNotReceive().TestNotificationAsync(Arg.Is<RadarrNotification>(n => IsFor(n, SecondCandidate)), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task DoesNothing_WhenRegisteredNotificationIsUnchanged()
    {
        // Arrange
        await CreateSut().ReconcileAsync(RadarrWebhookReconcileMode.KeepRegistered, TestContext.Current.CancellationToken);
        GivenRadarrHasNotifications(Registered(FirstCandidate));
        _radarr.ClearReceivedCalls();

        // Act
        await CreateSut().ReconcileAsync(RadarrWebhookReconcileMode.KeepRegistered, TestContext.Current.CancellationToken);

        // Assert
        await _radarr.DidNotReceive().TestNotificationAsync(Arg.Any<RadarrNotification>(), Arg.Any<CancellationToken>());
        await _radarr.DidNotReceive().CreateNotificationAsync(Arg.Any<RadarrNotification>(), Arg.Any<CancellationToken>());
        await _radarr.DidNotReceive().UpdateNotificationAsync(Arg.Any<int>(), Arg.Any<RadarrNotification>(), Arg.Any<CancellationToken>());
        _health.LastOutcome!.Status.ShouldBe(RadarrWebhookStatus.Registered);
    }

    [Fact]
    public async Task RestoresNotificationWhoseTriggersDrifted()
    {
        // Arrange
        await CreateSut().ReconcileAsync(RadarrWebhookReconcileMode.KeepRegistered, TestContext.Current.CancellationToken);
        GivenRadarrHasNotifications(Registered(FirstCandidate, id: 9) with { OnGrab = true });

        // Act
        await CreateSut().ReconcileAsync(RadarrWebhookReconcileMode.KeepRegistered, TestContext.Current.CancellationToken);

        // Assert
        await _radarr.Received(1).UpdateNotificationAsync(9, Arg.Is<RadarrNotification>(n => IsFor(n, FirstCandidate)), Arg.Any<CancellationToken>());
        _health.LastOutcome!.Status.ShouldBe(RadarrWebhookStatus.Registered);
    }

    [Fact]
    public async Task RestoresNotificationWhoseUrlDrifted()
    {
        // Arrange
        await CreateSut().ReconcileAsync(RadarrWebhookReconcileMode.KeepRegistered, TestContext.Current.CancellationToken);
        GivenRadarrHasNotifications(Registered(new Uri("http://edited-by-user/"), id: 9));

        // Act
        await CreateSut().ReconcileAsync(RadarrWebhookReconcileMode.KeepRegistered, TestContext.Current.CancellationToken);

        // Assert
        await _radarr.Received(1).UpdateNotificationAsync(9, Arg.Is<RadarrNotification>(n => IsFor(n, FirstCandidate)), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task RecreatesDeletedNotification()
    {
        // Arrange
        await CreateSut().ReconcileAsync(RadarrWebhookReconcileMode.KeepRegistered, TestContext.Current.CancellationToken);
        _radarr.ClearReceivedCalls();

        // Act
        await CreateSut().ReconcileAsync(RadarrWebhookReconcileMode.KeepRegistered, TestContext.Current.CancellationToken);

        // Assert
        await _radarr.Received(1).CreateNotificationAsync(Arg.Is<RadarrNotification>(n => IsFor(n, FirstCandidate)), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Reprobe_UpdatesUrl_WhenAddressChanged()
    {
        // Arrange — registered at the bridge IP of the previous deploy; this process has never reconciled.
        GivenRadarrHasNotifications(Registered(new Uri("http://172.17.0.9:8080/api/radarr/webhook"), id: 3));

        // Act
        await CreateSut().ReconcileAsync(RadarrWebhookReconcileMode.Reprobe, TestContext.Current.CancellationToken);

        // Assert
        await _radarr.Received(1).UpdateNotificationAsync(3, Arg.Is<RadarrNotification>(n => IsFor(n, FirstCandidate)), Arg.Any<CancellationToken>());
        _health.LastOutcome!.CallbackUrl.ShouldBe(FirstCandidate);
    }

    // Radarr validates name uniqueness on test; testing a second "Ruvarr" without the existing id fails every candidate.
    [Fact]
    public async Task TestsCandidatesAsTheExistingNotification_WhenOneExists()
    {
        // Arrange
        GivenRadarrHasNotifications(Registered(new Uri("http://172.17.0.9:8080/api/radarr/webhook"), id: 3));

        // Act
        await CreateSut().ReconcileAsync(RadarrWebhookReconcileMode.Reprobe, TestContext.Current.CancellationToken);

        // Assert
        await _radarr.Received(1).TestNotificationAsync(Arg.Is<RadarrNotification>(n => n.Id == 3 && IsFor(n, FirstCandidate)), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Reprobe_TestsCandidatesEvenWhenRegisteredNotificationIsUnchanged()
    {
        // Arrange
        await CreateSut().ReconcileAsync(RadarrWebhookReconcileMode.KeepRegistered, TestContext.Current.CancellationToken);
        GivenRadarrHasNotifications(Registered(FirstCandidate));
        _radarr.ClearReceivedCalls();

        // Act
        await CreateSut().ReconcileAsync(RadarrWebhookReconcileMode.Reprobe, TestContext.Current.CancellationToken);

        // Assert
        await _radarr.Received(1).TestNotificationAsync(Arg.Is<RadarrNotification>(n => IsFor(n, FirstCandidate)), Arg.Any<CancellationToken>());
        await _radarr.DidNotReceive().UpdateNotificationAsync(Arg.Any<int>(), Arg.Any<RadarrNotification>(), Arg.Any<CancellationToken>());
        _health.LastOutcome!.Status.ShouldBe(RadarrWebhookStatus.Registered);
    }

    [Fact]
    public async Task RecordsRadarrUnreachable_WhenNotificationsCannotBeListed()
    {
        // Arrange
        _radarr.GetNotificationsAsync(Arg.Any<CancellationToken>())
            .Returns(new Result<IReadOnlyList<RadarrNotification>>(ApiClientErrors.RequestFailed));

        // Act
        await CreateSut().ReconcileAsync(RadarrWebhookReconcileMode.KeepRegistered, TestContext.Current.CancellationToken);

        // Assert
        _health.LastOutcome!.Status.ShouldBe(RadarrWebhookStatus.RadarrUnreachable);
        await _radarr.DidNotReceive().CreateNotificationAsync(Arg.Any<RadarrNotification>(), Arg.Any<CancellationToken>());
        _logger.Entries.ShouldContain(e => e.Level == LogLevel.Warning && e.Message.Contains("unreachable", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task RecordsCallbackUnreachableWithTriedUrls_WhenNoCandidatePassesTest()
    {
        // Arrange
        GivenCandidateFailsTest(FirstCandidate);
        GivenCandidateFailsTest(SecondCandidate);

        // Act
        await CreateSut().ReconcileAsync(RadarrWebhookReconcileMode.KeepRegistered, TestContext.Current.CancellationToken);

        // Assert
        RadarrWebhookReconcileOutcome outcome = _health.LastOutcome.ShouldNotBeNull();
        outcome.Status.ShouldBe(RadarrWebhookStatus.CallbackUnreachable);
        outcome.TriedUrls.ShouldBe([FirstCandidate, SecondCandidate]);
        await _radarr.DidNotReceive().CreateNotificationAsync(Arg.Any<RadarrNotification>(), Arg.Any<CancellationToken>());
        _logger.Entries.ShouldContain(e => e.Level == LogLevel.Warning && e.Message.Contains(SecondCandidate.AbsoluteUri, StringComparison.Ordinal));
    }

    [Fact]
    public async Task RecordsRadarrUnreachable_WhenCreateFails()
    {
        // Arrange
        _radarr.CreateNotificationAsync(Arg.Any<RadarrNotification>(), Arg.Any<CancellationToken>())
            .Returns(RuvarrResult.Failure(ApiClientErrors.RequestFailed));

        // Act
        await CreateSut().ReconcileAsync(RadarrWebhookReconcileMode.KeepRegistered, TestContext.Current.CancellationToken);

        // Assert
        _health.LastOutcome!.Status.ShouldBe(RadarrWebhookStatus.RadarrUnreachable);
    }

    [Fact]
    public async Task LaterSuccessClearsFailure()
    {
        // Arrange
        _radarr.GetNotificationsAsync(Arg.Any<CancellationToken>())
            .Returns(
                new Result<IReadOnlyList<RadarrNotification>>(ApiClientErrors.RequestFailed),
                new Result<IReadOnlyList<RadarrNotification>>([]));
        await CreateSut().ReconcileAsync(RadarrWebhookReconcileMode.KeepRegistered, TestContext.Current.CancellationToken);

        // Act
        await CreateSut().ReconcileAsync(RadarrWebhookReconcileMode.KeepRegistered, TestContext.Current.CancellationToken);

        // Assert
        _health.LastOutcome!.Status.ShouldBe(RadarrWebhookStatus.Registered);
    }

    [Fact]
    public async Task RecordsNotConfiguredWithoutCallingRadarr_WhenRadarrIsNotConfigured()
    {
        // Arrange
        _settingsStore.Current.Returns(RuvarrSettings.Empty);

        // Act
        await CreateSut().ReconcileAsync(RadarrWebhookReconcileMode.Reprobe, TestContext.Current.CancellationToken);

        // Assert
        _health.LastOutcome!.Status.ShouldBe(RadarrWebhookStatus.NotConfigured);
        await _radarr.DidNotReceive().GetNotificationsAsync(Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PublishesReconciledEvent(bool succeeds)
    {
        // Arrange
        if (!succeeds)
        {
            _radarr.GetNotificationsAsync(Arg.Any<CancellationToken>())
                .Returns(new Result<IReadOnlyList<RadarrNotification>>(ApiClientErrors.RequestFailed));
        }

        // Act
        await CreateSut().ReconcileAsync(RadarrWebhookReconcileMode.KeepRegistered, TestContext.Current.CancellationToken);

        // Assert
        _broadcaster.Received(1).Publish(Arg.Any<RadarrWebhookReconciledEvent>());
    }
}