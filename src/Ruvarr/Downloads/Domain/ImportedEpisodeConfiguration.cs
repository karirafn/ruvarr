using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Ruvarr.Downloads.Domain;

internal sealed class ImportedEpisodeConfiguration : IEntityTypeConfiguration<ImportedEpisode>
{
    public void Configure(EntityTypeBuilder<ImportedEpisode> builder)
    {
        builder.ToTable("imported_episodes");

        builder.Property<int>("id");
        builder.HasKey("id");
    }
}
