using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Phew.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddOfflineMutationReceipts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "OfflineMutationReceipts",
                columns: table => new
                {
                    Module = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    OperationId = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false),
                    EntityId = table.Column<int>(type: "INTEGER", nullable: false),
                    RestoreGeneration = table.Column<long>(type: "INTEGER", nullable: false),
                    CreatedAt = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OfflineMutationReceipts", x => new { x.Module, x.OperationId });
                });

            migrationBuilder.CreateIndex(
                name: "IX_OfflineMutationReceipts_CreatedAt",
                table: "OfflineMutationReceipts",
                column: "CreatedAt");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "OfflineMutationReceipts");
        }
    }
}
