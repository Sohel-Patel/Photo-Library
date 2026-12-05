using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PhotoLibrary.Data.Migrations
{
    /// <inheritdoc />
    public partial class ThumbVersion : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "ThumbVersion",
                table: "Assets",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ThumbVersion",
                table: "Assets");
        }
    }
}
