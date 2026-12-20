using Quartz;

using Ruvarr.RadarrWebhook;
using Ruvarr.RadarrWebhook.Jobs;

using Shouldly;

namespace Ruvarr.UnitTests.RadarrWebhook.Jobs;

public sealed class RadarrWebhookReconcileJobTests
{
    [Fact]
    public void ModeFrom_IsReprobe_ForReprobeTriggerData()
    {
        // Act
        RadarrWebhookReconcileMode mode = RadarrWebhookReconcileJob.ModeFrom(RadarrWebhookReconcileJob.ReprobeData());

        // Assert
        mode.ShouldBe(RadarrWebhookReconcileMode.Reprobe);
    }

    [Fact]
    public void ModeFrom_IsKeepRegistered_ForScheduledTrigger()
    {
        // Act
        RadarrWebhookReconcileMode mode = RadarrWebhookReconcileJob.ModeFrom(new JobDataMap());

        // Assert
        mode.ShouldBe(RadarrWebhookReconcileMode.KeepRegistered);
    }
}