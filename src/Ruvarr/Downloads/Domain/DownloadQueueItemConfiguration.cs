using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Ruvarr.Downloads.Domain;

internal sealed class DownloadQueueItemConfiguration : IEntityTypeConfiguration<DownloadQueueItem>
{
    public void Configure(EntityTypeBuilder<DownloadQueueItem> builder)
    {
        builder.ToTable("download_queue");

        builder.Property<int>("id");
        builder.HasKey("id");

        builder.Property<int>("episode_id");

        // Declared explicitly because EF drops its conventional foreign-key index once another index
        // starts with the same column, and the filtered index below does not cover Complete rows.
        builder.HasIndex("episode_id");

        // An episode has at most one unfinished item, so Retry and Dismiss can resolve it by episode alone.
        builder.HasIndex(["episode_id"], "ix_download_queue_episode_id_unfinished")
            .IsUnique()
            .HasFilter("\"status\" <> 'Complete'")
            .HasDatabaseName("ix_download_queue_episode_id_unfinished");

        builder.Property(x => x.Created)
            .IsRequired();

        builder.Property(x => x.Status)
            .HasConversion<string>()
            .IsRequired();

        builder.Property(x => x.FileName)
            .HasColumnName("file_name");

        builder.Property(x => x.RetryCount)
            .HasColumnName("retry_count")
            .HasDefaultValue(0)
            .IsRequired();

        builder.Property(x => x.NextRetryAt)
            .HasColumnName("next_retry_at");

        builder.Property(x => x.AwaitingImportSince)
            .HasColumnName("awaiting_import_since");

        builder.Property(x => x.IsRepair)
            .HasColumnName("is_repair")
            .HasDefaultValue(false)
            .IsRequired();

        // No model default: EF would write the default for an explicit false. The migration sets true for old rows.
        builder.Property(x => x.ImportUntrimmed)
            .HasColumnName("import_untrimmed")
            .IsRequired();

        builder.Property(x => x.MoverRedownloadQueuedAt)
            .HasColumnName("mover_redownload_queued_at");

        builder.Property(x => x.TakerRedownloadQueuedAt)
            .HasColumnName("taker_redownload_queued_at");

        builder.Property(x => x.Surplus)
            .HasColumnName("surplus_seconds");

        builder.Property(x => x.StartCut)
            .HasColumnName("start_cut_seconds");

        builder.Property(x => x.EndCut)
            .HasColumnName("end_cut_seconds");

        builder.Property(x => x.FailureReason)
            .HasColumnName("failure_reason")
            .HasMaxLength(512);

        builder.Property(x => x.FailureKind)
            .HasColumnName("failure_kind")
            .HasConversion<string>()
            .HasDefaultValue(DownloadFailureKind.Unclassified)
            .IsRequired();

        builder.HasMany(x => x.ImportedEpisodes)
            .WithOne()
            .HasForeignKey("download_queue_id")
            .IsRequired()
            .OnDelete(DeleteBehavior.Cascade);

        // Loaded with every item, so replacing or clearing the records deletes the stored rows.
        builder.Navigation(x => x.ImportedEpisodes)
            .AutoInclude();

        builder.Metadata
            .FindNavigation(nameof(DownloadQueueItem.ImportedEpisodes))?
            .SetPropertyAccessMode(PropertyAccessMode.Field);
    }
}