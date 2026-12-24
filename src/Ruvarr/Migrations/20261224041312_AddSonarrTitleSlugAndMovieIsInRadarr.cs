using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ruvarr.Migrations;

/// <inheritdoc />
public partial class AddSonarrTitleSlugAndMovieIsInRadarr : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "sonarr_title_slug",
            table: "series",
            type: "TEXT",
            unicode: false,
            maxLength: 256,
            nullable: true);

        migrationBuilder.AddColumn<bool>(
            name: "is_in_radarr",
            table: "movies",
            type: "INTEGER",
            nullable: false,
            defaultValue: false);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "sonarr_title_slug",
            table: "series");

        migrationBuilder.DropColumn(
            name: "is_in_radarr",
            table: "movies");
    }
}
