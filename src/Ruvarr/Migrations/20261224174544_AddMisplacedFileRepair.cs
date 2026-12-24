using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ruvarr.Migrations;

/// <inheritdoc />
public partial class AddMisplacedFileRepair : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>(
            name: "is_repair",
            table: "download_queue",
            type: "INTEGER",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<DateTime>(
            name: "mover_redownload_queued_at",
            table: "download_queue",
            type: "TEXT",
            nullable: true);

        migrationBuilder.AddColumn<DateTime>(
            name: "taker_redownload_queued_at",
            table: "download_queue",
            type: "TEXT",
            nullable: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "is_repair",
            table: "download_queue");

        migrationBuilder.DropColumn(
            name: "mover_redownload_queued_at",
            table: "download_queue");

        migrationBuilder.DropColumn(
            name: "taker_redownload_queued_at",
            table: "download_queue");
    }
}
