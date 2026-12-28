using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PhotoLibrary.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddAdminRecoveryCode : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "RecoveryCodeCreatedAtUtc",
                table: "AspNetUsers",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "RecoveryCodeHash",
                table: "AspNetUsers",
                type: "TEXT",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "RecoveryFailedCount",
                table: "AspNetUsers",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<DateTime>(
                name: "RecoveryLockoutEndUtc",
                table: "AspNetUsers",
                type: "TEXT",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "RecoveryCodeCreatedAtUtc",
                table: "AspNetUsers");

            migrationBuilder.DropColumn(
                name: "RecoveryCodeHash",
                table: "AspNetUsers");

            migrationBuilder.DropColumn(
                name: "RecoveryFailedCount",
                table: "AspNetUsers");

            migrationBuilder.DropColumn(
                name: "RecoveryLockoutEndUtc",
                table: "AspNetUsers");
        }
    }
}
