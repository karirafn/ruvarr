using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ruvarr.Migrations;

/// <inheritdoc />
public partial class AddDownloadTrimValues : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<double>(
            name: "end_cut_seconds",
            table: "download_queue",
            type: "REAL",
            nullable: true);

        migrationBuilder.AddColumn<double>(
            name: "start_cut_seconds",
            table: "download_queue",
            type: "REAL",
            nullable: true);

        migrationBuilder.AddColumn<double>(
            name: "surplus_seconds",
            table: "download_queue",
            type: "REAL",
            nullable: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "end_cut_seconds",
            table: "download_queue");

        migrationBuilder.DropColumn(
            name: "start_cut_seconds",
            table: "download_queue");

        migrationBuilder.DropColumn(
            name: "surplus_seconds",
            table: "download_queue");
    }
}
