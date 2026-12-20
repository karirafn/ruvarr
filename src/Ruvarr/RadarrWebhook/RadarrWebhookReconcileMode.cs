namespace Ruvarr.RadarrWebhook;

internal enum RadarrWebhookReconcileMode
{
    // Leave a registration that still matches the last registered URL alone.
    KeepRegistered,

    // Re-test the callback candidates even when the registration looks intact, because Ruvarr's
    // address may have changed (container restart) or Radarr moved (settings saved).
    Reprobe,
}