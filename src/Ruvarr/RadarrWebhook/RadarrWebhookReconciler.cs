using Ruvarr.Abstractions;
using Ruvarr.Infrastructure.Radarr;
using Ruvarr.Infrastructure.Radarr.Models;
using Ruvarr.Settings;
using Ruvarr.SonarrWebhook;

namespace Ruvarr.RadarrWebhook;

internal sealed class RadarrWebhookReconciler(
    ISettingsStore settingsStore,
    IRadarrClient radarr,
    ICallbackUrlCandidates callbackUrlCandidates,
    RadarrWebhookHealth health,
    IDomainEventBroadcaster broadcaster,
    TimeProvider timeProvider,
    ILogger<RadarrWebhookReconciler> logger)
{
    public async Task ReconcileAsync(RadarrWebhookReconcileMode mode, CancellationToken cancellationToken)
    {
        RadarrWebhookReconcileOutcome outcome = await DetermineOutcomeAsync(mode, cancellationToken);
        health.Record(outcome);
        broadcaster.Publish(new RadarrWebhookReconciledEvent());
    }

    private async Task<RadarrWebhookReconcileOutcome> DetermineOutcomeAsync(RadarrWebhookReconcileMode mode, CancellationToken cancellationToken)
    {
        DateTimeOffset now = timeProvider.GetUtcNow();
        RuvarrSettings settings = settingsStore.Current;

        if (!settings.IsRadarrConfigured || !Uri.TryCreate(settings.RadarrBaseAddress, UriKind.Absolute, out Uri? radarrBaseAddress))
        {
            logger.LogDebug("Skipping Radarr webhook reconcile: Radarr is not configured");
            return RadarrWebhookReconcileOutcome.NotConfigured(now);
        }

        Result<IReadOnlyList<RadarrNotification>> notifications = await radarr.GetNotificationsAsync(cancellationToken);
        if (notifications.IsFailure)
        {
            logger.LogWarning(
                "Radarr webhook registration failed: Radarr is unreachable ({ErrorCode}); retrying on the next reconcile",
                notifications.Error.Code);
            return RadarrWebhookReconcileOutcome.RadarrUnreachable(now);
        }

        RadarrNotification? existing = notifications.FromResult().FirstOrDefault(RadarrWebhookNotification.IsRuvarr);
        Uri? registeredUrl = health.RegisteredCallbackUrl;

        if (mode == RadarrWebhookReconcileMode.KeepRegistered
            && existing is not null
            && registeredUrl is not null
            && RadarrWebhookNotification.IsRegisteredAt(existing, registeredUrl))
        {
            return RadarrWebhookReconcileOutcome.Registered(registeredUrl, now);
        }

        // Radarr answered the list call, so a failed test means Radarr could not reach the candidate.
        // Radarr 7 answers an unreachable candidate with 500 and a validation failure with 400, so status
        // codes are not used. Candidates are tested as the existing entry because Radarr's test also
        // checks the name is unique.
        IReadOnlyList<Uri> candidates = callbackUrlCandidates.Discover(radarrBaseAddress, RadarrWebhookEndpoint.Path);
        List<Uri> tried = [];
        Uri? callbackUrl = null;
        foreach (Uri candidate in candidates)
        {
            tried.Add(candidate);
            RuvarrResult test = await radarr.TestNotificationAsync(RadarrWebhookNotification.For(candidate) with { Id = existing?.Id }, cancellationToken);
            if (test.IsSuccess)
            {
                callbackUrl = candidate;
                break;
            }
        }

        if (callbackUrl is null)
        {
            logger.LogWarning(
                "Radarr webhook registration failed: Radarr could not reach Ruvarr at any of {TriedUrls}; retrying on the next reconcile",
                string.Join(", ", tried.Select(u => u.AbsoluteUri)));
            return RadarrWebhookReconcileOutcome.CallbackUnreachable(tried, now);
        }

        if (existing is not null && RadarrWebhookNotification.IsRegisteredAt(existing, callbackUrl))
        {
            return RadarrWebhookReconcileOutcome.Registered(callbackUrl, now);
        }

        RadarrNotification desired = RadarrWebhookNotification.For(callbackUrl);
        RuvarrResult saved = existing?.Id is int id
            ? await radarr.UpdateNotificationAsync(id, desired, cancellationToken)
            : await radarr.CreateNotificationAsync(desired, cancellationToken);

        if (saved.IsFailure)
        {
            logger.LogWarning(
                "Radarr webhook registration failed: Radarr is unreachable or refused to save the notification ({ErrorCode}); retrying on the next reconcile",
                saved.Error.Code);
            return RadarrWebhookReconcileOutcome.RadarrUnreachable(now);
        }

        logger.LogInformation(
            "Radarr webhook {Action} with callback URL {CallbackUrl}",
            existing is null ? "registered" : "restored",
            callbackUrl.AbsoluteUri);
        return RadarrWebhookReconcileOutcome.Registered(callbackUrl, now);
    }
}