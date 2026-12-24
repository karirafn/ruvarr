using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Ruvarr.Programs.Domain;

internal sealed class TmdbMovieConfiguration : IEntityTypeConfiguration<TmdbMovie>
{
    public void Configure(EntityTypeBuilder<TmdbMovie> builder)
    {
        builder.ToTable("movies");

        builder.Property<int>("id");
        builder.HasKey("id");

        builder.HasIndex(x => x.TmdbId)
            .IsUnique();

        builder.Property(x => x.TmdbId)
            .IsRequired();

        builder.Property(x => x.Name)
            .HasMaxLength(256)
            .IsUnicode(true)
            .IsFixedLength(false);

        builder.Property(x => x.Year)
            .IsRequired();

        builder.Property(x => x.RadarrStatus)
            .HasConversion<string>()
            .IsRequired();

        builder.Property(x => x.IsInRadarr)
            .IsRequired();

        builder.HasMany(x => x.Programs)
            .WithOne(x => x.Movie);

        builder.Metadata
            .FindNavigation(nameof(TvdbSeries.Programs))?
            .SetPropertyAccessMode(PropertyAccessMode.Field);
    }
}