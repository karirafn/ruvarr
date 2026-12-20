using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ruvarr.Migrations
{
    /// <inheritdoc />
    public partial class AddMovieRadarrStatus : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Every movie starts Not tracked, so the first Radarr read that sees it Missing raises MovieMissingEvent.
            migrationBuilder.AddColumn<string>(
                name: "radarr_status",
                table: "movies",
                type: "TEXT",
                nullable: false,
                defaultValue: "NotTracked");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "radarr_status",
                table: "movies");
        }
    }
}
