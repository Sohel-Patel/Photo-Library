using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PhotoLibrary.Data.Migrations
{
    /// <inheritdoc />
    public partial class TimelineIndexes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "IX_Assets_OwnerId_DeletedAtUtc_TakenAtLocal",
                table: "Assets",
                columns: new[] { "OwnerId", "DeletedAtUtc", "TakenAtLocal" });

            migrationBuilder.CreateIndex(
                name: "IX_Assets_ThumbStatus_Type_UploadedAtUtc",
                table: "Assets",
                columns: new[] { "ThumbStatus", "Type", "UploadedAtUtc" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Assets_OwnerId_DeletedAtUtc_TakenAtLocal",
                table: "Assets");

            migrationBuilder.DropIndex(
                name: "IX_Assets_ThumbStatus_Type_UploadedAtUtc",
                table: "Assets");
        }
    }
}
