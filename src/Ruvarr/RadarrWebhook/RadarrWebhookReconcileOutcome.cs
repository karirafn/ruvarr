namespace Ruvarr.RadarrWebhook;

internal sealed record RadarrWebhookReconcileOutcome
{
    private RadarrWebhookReconcileOutcome(
        RadarrWebhookStatus status,
        Uri? callbackUrl,
        IReadOnlyList<Uri> triedUrls,
        DateTimeOffset attemptedAt)
    {
        Status = status;
        CallbackUrl = callbackUrl;
        TriedUrls = triedUrls;
        AttemptedAt = attemptedAt;
    }

    public RadarrWebhookStatus Status { get; }

    public Uri? CallbackUrl { get; }

    public IReadOnlyList<Uri> TriedUrls { get; }

    public DateTimeOffset AttemptedAt { get; }

    public static RadarrWebhookReconcileOutcome NotConfigured(DateTimeOffset attemptedAt) =>
        new(RadarrWebhookStatus.NotConfigured, null, [], attemptedAt);

    public static RadarrWebhookReconcileOutcome Registered(Uri callbackUrl, DateTimeOffset attemptedAt) =>
        new(RadarrWebhookStatus.Registered, callbackUrl ?? throw new ArgumentNullException(nameof(callbackUrl)), [], attemptedAt);

    public static RadarrWebhookReconcileOutcome RadarrUnreachable(DateTimeOffset attemptedAt) =>
        new(RadarrWebhookStatus.RadarrUnreachable, null, [], attemptedAt);

    public static RadarrWebhookReconcileOutcome CallbackUnreachable(IReadOnlyList<Uri> triedUrls, DateTimeOffset attemptedAt) =>
        new(RadarrWebhookStatus.CallbackUnreachable, null, triedUrls ?? throw new ArgumentNullException(nameof(triedUrls)), attemptedAt);
}