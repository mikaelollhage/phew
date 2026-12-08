using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Phew.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddTodoItemAssignedFamilyMember : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "AssignedFamilyMemberId",
                table: "TodoItems",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_TodoItems_AssignedFamilyMemberId",
                table: "TodoItems",
                column: "AssignedFamilyMemberId");

            migrationBuilder.AddForeignKey(
                name: "FK_TodoItems_FamilyMembers_AssignedFamilyMemberId",
                table: "TodoItems",
                column: "AssignedFamilyMemberId",
                principalTable: "FamilyMembers",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_TodoItems_FamilyMembers_AssignedFamilyMemberId",
                table: "TodoItems");

            migrationBuilder.DropIndex(
                name: "IX_TodoItems_AssignedFamilyMemberId",
                table: "TodoItems");

            migrationBuilder.DropColumn(
                name: "AssignedFamilyMemberId",
                table: "TodoItems");
        }
    }
}
