using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Ruvarr.Programs.Domain;

internal sealed class RuvProgramConfiguration : IEntityTypeConfiguration<RuvProgram>
{
    public void Configure(EntityTypeBuilder<RuvProgram> builder)
    {
        builder.ToTable("programs", t =>
            t.HasCheckConstraint("ck_programs_slug_format", "slug IS NULL OR slug GLOB '[a-z0-9-]*'"));

        builder.Property<int>("id");
        builder.HasKey("id");

        builder.HasIndex(x => x.RuvId)
            .IsUnique();

        builder.Property(x => x.RuvId)
            .IsRequired();

        builder.Property(x => x.Channel)
            .HasMaxLength(64)
            .IsUnicode(true)
            .IsFixedLength(false)
            .IsRequired();

        builder.Property(x => x.Name)
            .HasMaxLength(256)
            .IsUnicode(true)
            .IsFixedLength(false)
            .IsRequired();

        builder.Property(x => x.ForeignName)
            .HasMaxLength(256)
            .IsUnicode(true)
            .IsFixedLength(false);

        builder.Property(x => x.Slug)
            .HasMaxLength(256)
            .IsUnicode(false);

        builder.Property(x => x.Description)
            .HasMaxLength(4096)
            .IsUnicode(true)
            .IsFixedLength(false);

        builder.Property(x => x.ImageUrl)
            .HasMaxLength(2048)
            .HasConversion<string?>();

        builder.Property(x => x.IsMovieCandidate)
            .IsRequired();

        builder.Property(x => x.IsFilm)
            .IsRequired();

        builder.Property(x => x.IsMonitored)
            .IsRequired();

        builder.Property(x => x.HasMissingEpisodes)
            .IsRequired();

        builder.Property(x => x.MatchRecheckRequested)
            .IsRequired();

        // A row written without the column, such as by an older image after a rollback, is not left unmatched.
        builder.Property(x => x.IsLeftUnmatched)
            .HasDefaultValue(false)
            .IsRequired();

        builder.Property(x => x.ManualSeasons)
            .HasMaxLength(256)
            .IsUnicode(false)
            .HasConversion(x => x!.ToStorage(), x => ManualSeasons.FromStorage(x));

        builder.HasMany(x => x.Episodes)
            .WithOne(x => x.Program)
            .HasForeignKey("program_id")
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne(x => x.Series)
            .WithMany(x => x.Programs)
            .HasForeignKey("series_id");

        builder.HasOne(x => x.Movie)
            .WithMany(x => x.Programs)
            .HasForeignKey("movie_id");

        builder.Navigation(x => x.Episodes)
            .AutoInclude();

        builder.Metadata
            .FindNavigation(nameof(RuvProgram.Episodes))?
            .SetPropertyAccessMode(PropertyAccessMode.Field);

        builder.Navigation(x => x.Series)
            .AutoInclude();

        builder.Navigation(x => x.Movie)
            .AutoInclude();
    }
}