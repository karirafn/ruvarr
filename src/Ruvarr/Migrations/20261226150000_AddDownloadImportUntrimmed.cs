using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ruvarr.Migrations;

/// <inheritdoc />
public partial class AddDownloadImportUntrimmed : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // Every existing item imports an untrimmed file, as it did before the column existed.
        migrationBuilder.AddColumn<bool>(
            name: "import_untrimmed",
            table: "download_queue",
            type: "INTEGER",
            nullable: false,
            defaultValue: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "import_untrimmed",
            table: "download_queue");
    }
}
