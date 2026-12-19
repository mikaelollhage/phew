using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Phew.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddRecurringExpenses : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "RecurringExpenseRules",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Name = table.Column<string>(type: "TEXT", maxLength: 150, nullable: false),
                    MerchantId = table.Column<int>(type: "INTEGER", nullable: true),
                    MerchantName = table.Column<string>(type: "TEXT", maxLength: 150, nullable: true),
                    ExpectedAmount = table.Column<decimal>(type: "TEXT", precision: 18, scale: 2, nullable: false),
                    CurrencyCode = table.Column<string>(type: "TEXT", maxLength: 3, nullable: false, defaultValue: "SEK"),
                    CategoryId = table.Column<int>(type: "INTEGER", nullable: false),
                    StartDate = table.Column<string>(type: "TEXT", nullable: false),
                    EndDate = table.Column<string>(type: "TEXT", nullable: true),
                    Frequency = table.Column<int>(type: "INTEGER", nullable: false),
                    Interval = table.Column<int>(type: "INTEGER", nullable: false, defaultValue: 1),
                    PreferredDayOfMonth = table.Column<int>(type: "INTEGER", nullable: true),
                    Notes = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: true),
                    Status = table.Column<int>(type: "INTEGER", nullable: false, defaultValue: 0),
                    GenerationMode = table.Column<int>(type: "INTEGER", nullable: false, defaultValue: 0),
                    LastProcessedScheduledDate = table.Column<string>(type: "TEXT", nullable: true),
                    CreatedAt = table.Column<long>(type: "INTEGER", nullable: false),
                    UpdatedAt = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RecurringExpenseRules", x => x.Id);
                    table.ForeignKey(
                        name: "FK_RecurringExpenseRules_ExpenseCategories_CategoryId",
                        column: x => x.CategoryId,
                        principalTable: "ExpenseCategories",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_RecurringExpenseRules_Merchants_MerchantId",
                        column: x => x.MerchantId,
                        principalTable: "Merchants",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateTable(
                name: "RecurringExpenseOccurrences",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    RecurringRuleId = table.Column<int>(type: "INTEGER", nullable: false),
                    ScheduledDate = table.Column<string>(type: "TEXT", nullable: false),
                    Status = table.Column<int>(type: "INTEGER", nullable: false, defaultValue: 0),
                    ExpectedAmount = table.Column<decimal>(type: "TEXT", precision: 18, scale: 2, nullable: false),
                    ResolvedAmount = table.Column<decimal>(type: "TEXT", precision: 18, scale: 2, nullable: true),
                    ResolvedDate = table.Column<string>(type: "TEXT", nullable: true),
                    ResolvedCategoryId = table.Column<int>(type: "INTEGER", nullable: true),
                    ResolvedMerchantId = table.Column<int>(type: "INTEGER", nullable: true),
                    ResolvedMerchantName = table.Column<string>(type: "TEXT", maxLength: 150, nullable: true),
                    ResolvedNotes = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: true),
                    ExpenseId = table.Column<int>(type: "INTEGER", nullable: true),
                    CreatedAt = table.Column<long>(type: "INTEGER", nullable: false),
                    UpdatedAt = table.Column<long>(type: "INTEGER", nullable: false),
                    ConfirmedAt = table.Column<long>(type: "INTEGER", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RecurringExpenseOccurrences", x => x.Id);
                    table.ForeignKey(
                        name: "FK_RecurringExpenseOccurrences_RecurringExpenseRules_RecurringRuleId",
                        column: x => x.RecurringRuleId,
                        principalTable: "RecurringExpenseRules",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_RecurringExpenseOccurrences_ExpenseCategories_ResolvedCategoryId",
                        column: x => x.ResolvedCategoryId,
                        principalTable: "ExpenseCategories",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_RecurringExpenseOccurrences_Merchants_ResolvedMerchantId",
                        column: x => x.ResolvedMerchantId,
                        principalTable: "Merchants",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_RecurringExpenseOccurrences_Expenses_ExpenseId",
                        column: x => x.ExpenseId,
                        principalTable: "Expenses",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Expenses_RecurringRuleId",
                table: "Expenses",
                column: "RecurringRuleId");

            migrationBuilder.CreateIndex(
                name: "IX_RecurringExpenseRules_CategoryId",
                table: "RecurringExpenseRules",
                column: "CategoryId");

            migrationBuilder.CreateIndex(
                name: "IX_RecurringExpenseRules_MerchantId",
                table: "RecurringExpenseRules",
                column: "MerchantId");

            migrationBuilder.CreateIndex(
                name: "IX_RecurringExpenseRules_Status_StartDate",
                table: "RecurringExpenseRules",
                columns: new[] { "Status", "StartDate" });

            migrationBuilder.CreateIndex(
                name: "IX_RecurringExpenseOccurrences_ExpenseId",
                table: "RecurringExpenseOccurrences",
                column: "ExpenseId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_RecurringExpenseOccurrences_RuleId_ScheduledDate",
                table: "RecurringExpenseOccurrences",
                columns: new[] { "RecurringRuleId", "ScheduledDate" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_RecurringExpenseOccurrences_Status_ScheduledDate",
                table: "RecurringExpenseOccurrences",
                columns: new[] { "Status", "ScheduledDate" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "RecurringExpenseOccurrences");

            migrationBuilder.DropTable(
                name: "RecurringExpenseRules");

            migrationBuilder.DropIndex(
                name: "IX_Expenses_RecurringRuleId",
                table: "Expenses");
        }
    }
}
