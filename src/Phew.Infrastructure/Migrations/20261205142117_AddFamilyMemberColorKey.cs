using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Phew.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddFamilyMemberColorKey : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ColorKey",
                table: "FamilyMembers",
                type: "TEXT",
                maxLength: 32,
                nullable: false,
                defaultValue: "sage");

            migrationBuilder.Sql("""
                WITH OrderedMembers AS (
                    SELECT Id, (ROW_NUMBER() OVER (ORDER BY Id ASC) - 1) % 12 AS ColorIndex
                    FROM FamilyMembers
                )
                UPDATE FamilyMembers
                SET ColorKey = CASE (
                    SELECT ColorIndex FROM OrderedMembers WHERE OrderedMembers.Id = FamilyMembers.Id
                )
                    WHEN 0 THEN 'sage'
                    WHEN 1 THEN 'lavender'
                    WHEN 2 THEN 'dusty-blue'
                    WHEN 3 THEN 'terracotta'
                    WHEN 4 THEN 'ochre'
                    WHEN 5 THEN 'rose'
                    WHEN 6 THEN 'teal'
                    WHEN 7 THEN 'slate'
                    WHEN 8 THEN 'raspberry'
                    WHEN 9 THEN 'olive'
                    WHEN 10 THEN 'indigo'
                    WHEN 11 THEN 'turquoise'
                    ELSE 'sage'
                END;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ColorKey",
                table: "FamilyMembers");
        }
    }
}
