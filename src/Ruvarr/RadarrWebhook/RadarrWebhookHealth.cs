namespace Ruvarr.RadarrWebhook;

// In-memory like JobOutcomeNotifier: a still-failing registration re-fails within one
// reconcile interval after a restart, and the startup reconcile re-probes anyway.
internal sealed class RadarrWebhookHealth
{
    private readonly Lock _lock = new();
    private RadarrWebhookReconcileOutcome? _lastOutcome;
    private Uri? _registeredCallbackUrl;

    public RadarrWebhookReconcileOutcome? LastOutcome
    {
        get { lock (_lock) { return _lastOutcome; } }
    }

    // The URL of the last successful registration; survives later failures so the reconcile can
    // tell whether Radarr's entry still points at Ruvarr.
    public Uri? RegisteredCallbackUrl
    {
        get { lock (_lock) { return _registeredCallbackUrl; } }
    }

    public void Record(RadarrWebhookReconcileOutcome outcome)
    {
        ArgumentNullException.ThrowIfNull(outcome);

        lock (_lock)
        {
            _lastOutcome = outcome;
            if (outcome.Status == RadarrWebhookStatus.Registered)
            {
                _registeredCallbackUrl = outcome.CallbackUrl;
            }
        }
    }
}