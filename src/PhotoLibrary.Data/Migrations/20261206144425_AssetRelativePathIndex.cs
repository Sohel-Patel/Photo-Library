using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PhotoLibrary.Data.Migrations
{
    /// <inheritdoc />
    public partial class AssetRelativePathIndex : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "IX_Assets_RelativePath",
                table: "Assets",
                column: "RelativePath");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Assets_RelativePath",
                table: "Assets");
        }
    }
}
