using Ruvarr.RadarrFolderCheck;
using Ruvarr.RadarrWebhook;
using Ruvarr.SonarrFolderCheck;
using Ruvarr.SonarrWebhook;

namespace Ruvarr.Dashboard.Queries.GetNeedsAttention;

public sealed record NeedsAttentionList(IReadOnlyList<NeedsAttentionItem> Items)
{
    public bool IsAllClear => Items.Count == 0;
}

public abstract record NeedsAttentionItem
{
    private protected NeedsAttentionItem()
    {
    }

    public abstract bool IsFailing { get; }
}

public sealed record JobFailingItem(PipelineJob Job, JobFailureInfo Failure) : NeedsAttentionItem
{
    public override bool IsFailing => true;
}

public sealed record EpisodeSyncStalledItem(TimeSpan StalledFor, StallReason Reason, int UpstreamRefreshFailureCount) : NeedsAttentionItem
{
    public override bool IsFailing => true;
}

public sealed record SonarrWebhookFailingItem(SonarrWebhookStatus Status, IReadOnlyList<Uri> TriedUrls) : NeedsAttentionItem
{
    public override bool IsFailing => true;
}

public sealed record SonarrFolderCheckFailingItem(SonarrFolderCheckResult Check) : NeedsAttentionItem
{
    public override bool IsFailing => true;
}

public sealed record RadarrWebhookFailingItem(RadarrWebhookStatus Status, IReadOnlyList<Uri> TriedUrls) : NeedsAttentionItem
{
    public override bool IsFailing => true;
}

public sealed record RadarrFolderCheckFailingItem(RadarrFolderCheckResult Check) : NeedsAttentionItem
{
    public override bool IsFailing => true;
}

public sealed record DownloadExhaustedItem(string EpisodeRuvId, string EpisodeName, int Tries) : NeedsAttentionItem
{
    public override bool IsFailing => true;
}

public sealed record DownloadRetryingItem(string EpisodeRuvId, string EpisodeName, DateTime? NextRetryAtUtc) : NeedsAttentionItem
{
    public override bool IsFailing => false;
}

public sealed record UnmatchedEpisodesItem(int ProgramRuvId, string ProgramName, int EpisodeCount) : NeedsAttentionItem
{
    public override bool IsFailing => false;
}
