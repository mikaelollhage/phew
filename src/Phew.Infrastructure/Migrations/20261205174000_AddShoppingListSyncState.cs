using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Phew.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddShoppingListSyncState : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ShoppingListSyncClients",
                columns: table => new
                {
                    ClientId = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    LastAcceptedSeq = table.Column<long>(type: "INTEGER", nullable: false),
                    UpdatedAtUtc = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ShoppingListSyncClients", x => x.ClientId);
                });

            migrationBuilder.CreateTable(
                name: "ShoppingListSyncItemMappings",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    ClientId = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    LocalItemId = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    ServerItemId = table.Column<int>(type: "INTEGER", nullable: false),
                    MergedIntoExisting = table.Column<bool>(type: "INTEGER", nullable: false),
                    InitialQuantity = table.Column<decimal>(type: "TEXT", precision: 10, scale: 2, nullable: true),
                    InitialQuantityMax = table.Column<decimal>(type: "TEXT", precision: 10, scale: 2, nullable: true),
                    InitialUnit = table.Column<string>(type: "TEXT", maxLength: 30, nullable: true),
                    InitialName = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    CreatedAtUtc = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ShoppingListSyncItemMappings", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ShoppingListSyncReceipts",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    ClientId = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    OpId = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    Seq = table.Column<long>(type: "INTEGER", nullable: false),
                    OperationType = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    PayloadHash = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    Outcome = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    ServerItemId = table.Column<int>(type: "INTEGER", nullable: true),
                    LocalItemId = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                    MergedIntoExisting = table.Column<bool>(type: "INTEGER", nullable: true),
                    ServerRevision = table.Column<long>(type: "INTEGER", nullable: false),
                    CreatedAtUtc = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ShoppingListSyncReceipts", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ShoppingListSyncStates",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false),
                    DatasetId = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    SyncEpoch = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    ServerRevision = table.Column<long>(type: "INTEGER", nullable: false),
                    UpdatedAtUtc = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ShoppingListSyncStates", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ShoppingListSyncItemMappings_ClientId_LocalItemId",
                table: "ShoppingListSyncItemMappings",
                columns: new[] { "ClientId", "LocalItemId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ShoppingListSyncReceipts_ClientId_OpId",
                table: "ShoppingListSyncReceipts",
                columns: new[] { "ClientId", "OpId" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ShoppingListSyncClients");

            migrationBuilder.DropTable(
                name: "ShoppingListSyncItemMappings");

            migrationBuilder.DropTable(
                name: "ShoppingListSyncReceipts");

            migrationBuilder.DropTable(
                name: "ShoppingListSyncStates");
        }
    }
}
