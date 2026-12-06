using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PhotoLibrary.Data.Migrations
{
    /// <inheritdoc />
    public partial class TrashPurge : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "PurgeRequestedAtUtc",
                table: "Assets",
                type: "TEXT",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Assets_PurgeRequestedAtUtc",
                table: "Assets",
                column: "PurgeRequestedAtUtc");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Assets_PurgeRequestedAtUtc",
                table: "Assets");

            migrationBuilder.DropColumn(
                name: "PurgeRequestedAtUtc",
                table: "Assets");
        }
    }
}
