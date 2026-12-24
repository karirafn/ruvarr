using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ruvarr.Migrations;

/// <inheritdoc />
public partial class AddImportedEpisodes : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "imported_episodes",
            columns: table => new
            {
                id = table.Column<int>(type: "INTEGER", nullable: false)
                    .Annotation("Sqlite:Autoincrement", true),
                tvdb_id = table.Column<int>(type: "INTEGER", nullable: false),
                season_number = table.Column<int>(type: "INTEGER", nullable: false),
                episode_number = table.Column<int>(type: "INTEGER", nullable: false),
                download_queue_id = table.Column<int>(type: "INTEGER", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_imported_episodes", x => x.id);
                table.ForeignKey(
                    name: "fk_imported_episodes_download_queue_download_queue_id",
                    column: x => x.download_queue_id,
                    principalTable: "download_queue",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "ix_imported_episodes_download_queue_id",
            table: "imported_episodes",
            column: "download_queue_id");

        // Links were never renumbered before this table existed, so each episode's stored numbers are the
        // ones its newest Complete item was imported under. Created is ISO-8601 text, so it sorts by time.
        migrationBuilder.Sql(
            """
            WITH newest_complete AS (
                SELECT id, episode_id,
                       ROW_NUMBER() OVER (PARTITION BY episode_id ORDER BY created DESC, id DESC) AS position
                FROM download_queue
                WHERE status = 'Complete'
            )
            INSERT INTO imported_episodes (download_queue_id, tvdb_id, season_number, episode_number)
            SELECT newest_complete.id, tvdb_episodes.tvdb_id, tvdb_episodes.season_number, tvdb_episodes.episode_number
            FROM newest_complete
            JOIN tvdb_episodes ON tvdb_episodes.episode_id = newest_complete.episode_id
            WHERE newest_complete.position = 1
            ORDER BY newest_complete.id, tvdb_episodes.id;
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "imported_episodes");
    }
}
