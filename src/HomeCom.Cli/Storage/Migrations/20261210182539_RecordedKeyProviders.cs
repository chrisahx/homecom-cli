using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HomeCom.Cli.Storage.Migrations
{
    /// <inheritdoc />
    public partial class RecordedKeyProviders : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.RenameColumn(
                name: "ExternalKey",
                table: "PendingLogins",
                newName: "KeyProvider"
            );

            migrationBuilder.RenameColumn(
                name: "ExternalKey",
                table: "Credentials",
                newName: "KeyProvider"
            );

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ExpiresAt",
                table: "PendingLogins",
                type: "TEXT",
                nullable: true
            );

            migrationBuilder.AddColumn<string>(
                name: "FileKeyLocation",
                table: "PendingLogins",
                type: "TEXT",
                nullable: true
            );

            migrationBuilder.AddColumn<string>(
                name: "FileKeyLocation",
                table: "Credentials",
                type: "TEXT",
                nullable: true
            );

            migrationBuilder.CreateTable(
                name: "KeyCleanups",
                columns: table => new
                {
                    Id = table
                        .Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    KeyProvider = table.Column<int>(type: "INTEGER", nullable: false),
                    FileKeyLocation = table.Column<string>(type: "TEXT", nullable: true),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_KeyCleanups", x => x.Id);
                }
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(name: "KeyCleanups");

            migrationBuilder.DropColumn(name: "ExpiresAt", table: "PendingLogins");

            migrationBuilder.DropColumn(name: "FileKeyLocation", table: "PendingLogins");

            migrationBuilder.DropColumn(name: "FileKeyLocation", table: "Credentials");

            migrationBuilder.RenameColumn(
                name: "KeyProvider",
                table: "PendingLogins",
                newName: "ExternalKey"
            );

            migrationBuilder.RenameColumn(
                name: "KeyProvider",
                table: "Credentials",
                newName: "ExternalKey"
            );
        }
    }
}
