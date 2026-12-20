using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ruvarr.Migrations
{
    /// <inheritdoc />
    public partial class AddMovieYearAndClearMovieMatches : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "year",
                table: "movies",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            // Matches made before the title-and-runtime rule are cleared so every TMDB match comes from that rule;
            // the lookup job re-derives them. Resetting the lookup state makes each program due at once.
            migrationBuilder.Sql(
                "UPDATE programs SET movie_id = NULL, matched = NULL, next_lookup = NULL, lookup_count = 0 WHERE movie_id IS NOT NULL;");

            // No movie is referenced any more, so this also removes every row still holding the placeholder year 0.
            migrationBuilder.Sql(
                "DELETE FROM movies WHERE id NOT IN (SELECT movie_id FROM programs WHERE movie_id IS NOT NULL);");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "year",
                table: "movies");
        }
    }
}
