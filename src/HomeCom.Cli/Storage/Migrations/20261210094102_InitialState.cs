using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HomeCom.Cli.Storage.Migrations
{
    /// <inheritdoc />
    public partial class InitialState : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "Credentials",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false),
                    EncryptedTokens = table.Column<byte[]>(type: "BLOB", nullable: false),
                    RefreshPending = table.Column<bool>(type: "INTEGER", nullable: false),
                    ExternalKey = table.Column<bool>(type: "INTEGER", nullable: false),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Credentials", x => x.Id);
                }
            );

            migrationBuilder.CreateTable(
                name: "PendingLogins",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false),
                    EncryptedSession = table.Column<byte[]>(type: "BLOB", nullable: false),
                    ExternalKey = table.Column<bool>(type: "INTEGER", nullable: false),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PendingLogins", x => x.Id);
                }
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(name: "Credentials");

            migrationBuilder.DropTable(name: "PendingLogins");
        }
    }
}
