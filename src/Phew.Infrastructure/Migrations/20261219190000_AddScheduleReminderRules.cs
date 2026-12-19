using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Phew.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddScheduleReminderRules : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "ScheduleRuleId",
                table: "CalendarReminderDeliveries",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "ScheduleReminderRules",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    OwnerId = table.Column<int>(type: "INTEGER", nullable: false),
                    SourceId = table.Column<int>(type: "INTEGER", nullable: false),
                    PushSubscriptionId = table.Column<int>(type: "INTEGER", nullable: false),
                    Code = table.Column<string>(type: "TEXT", nullable: false),
                    Subject = table.Column<string>(type: "TEXT", nullable: false),
                    Weekday = table.Column<int>(type: "INTEGER", nullable: true),
                    Timing = table.Column<int>(type: "INTEGER", nullable: false),
                    LocalTime = table.Column<TimeOnly>(type: "TEXT", nullable: true),
                    Message = table.Column<string>(type: "TEXT", nullable: true),
                    Active = table.Column<bool>(type: "INTEGER", nullable: false),
                    CreatedAt = table.Column<long>(type: "INTEGER", nullable: false),
                    UpdatedAt = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ScheduleReminderRules", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ScheduleReminderRules_CalendarSources_SourceId",
                        column: x => x.SourceId,
                        principalTable: "CalendarSources",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_ScheduleReminderRules_FamilyMembers_OwnerId",
                        column: x => x.OwnerId,
                        principalTable: "FamilyMembers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_ScheduleReminderRules_PushSubscriptions_PushSubscriptionId",
                        column: x => x.PushSubscriptionId,
                        principalTable: "PushSubscriptions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_CalendarReminderDeliveries_ScheduleRuleId_ScheduleEventId",
                table: "CalendarReminderDeliveries",
                columns: new[] { "ScheduleRuleId", "ScheduleEventId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ScheduleReminderRules_OwnerId",
                table: "ScheduleReminderRules",
                column: "OwnerId");

            migrationBuilder.CreateIndex(
                name: "IX_ScheduleReminderRules_PushSubscriptionId",
                table: "ScheduleReminderRules",
                column: "PushSubscriptionId");

            migrationBuilder.CreateIndex(
                name: "IX_ScheduleReminderRules_SourceId_OwnerId_Code",
                table: "ScheduleReminderRules",
                columns: new[] { "SourceId", "OwnerId", "Code" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ScheduleReminderRules");

            migrationBuilder.DropIndex(
                name: "IX_CalendarReminderDeliveries_ScheduleRuleId_ScheduleEventId",
                table: "CalendarReminderDeliveries");

            migrationBuilder.DropColumn(
                name: "ScheduleRuleId",
                table: "CalendarReminderDeliveries");
        }
    }
}
