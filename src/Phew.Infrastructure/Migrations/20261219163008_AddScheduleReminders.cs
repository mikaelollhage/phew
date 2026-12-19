using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Phew.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddScheduleReminders : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<int>(
                name: "CalendarEventId",
                table: "CalendarReminderDeliveries",
                type: "INTEGER",
                nullable: true,
                oldClrType: typeof(int),
                oldType: "INTEGER");

            migrationBuilder.AddColumn<int>(
                name: "ScheduleEventId",
                table: "CalendarReminderDeliveries",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ScheduleMessage",
                table: "CalendarReminderDeliveries",
                type: "TEXT",
                maxLength: 240,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ScheduleOwnerId",
                table: "CalendarReminderDeliveries",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ScheduleTiming",
                table: "CalendarReminderDeliveries",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_CalendarReminderDeliveries_ScheduleEventId_PushSubscriptionId",
                table: "CalendarReminderDeliveries",
                columns: new[] { "ScheduleEventId", "PushSubscriptionId" });

            migrationBuilder.AddCheckConstraint(
                name: "CK_Reminder_Target",
                table: "CalendarReminderDeliveries",
                sql: "(CalendarEventId IS NOT NULL AND ScheduleEventId IS NULL) OR (CalendarEventId IS NULL AND ScheduleEventId IS NOT NULL AND ScheduleOwnerId IS NOT NULL AND ScheduleTiming IS NOT NULL)");

            migrationBuilder.AddForeignKey(
                name: "FK_CalendarReminderDeliveries_ExternalCalendarEvents_ScheduleEventId",
                table: "CalendarReminderDeliveries",
                column: "ScheduleEventId",
                principalTable: "ExternalCalendarEvents",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DELETE FROM CalendarReminderDeliveries WHERE ScheduleEventId IS NOT NULL");
            migrationBuilder.DropForeignKey(
                name: "FK_CalendarReminderDeliveries_ExternalCalendarEvents_ScheduleEventId",
                table: "CalendarReminderDeliveries");

            migrationBuilder.DropIndex(
                name: "IX_CalendarReminderDeliveries_ScheduleEventId_PushSubscriptionId",
                table: "CalendarReminderDeliveries");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Reminder_Target",
                table: "CalendarReminderDeliveries");

            migrationBuilder.DropColumn(
                name: "ScheduleEventId",
                table: "CalendarReminderDeliveries");

            migrationBuilder.DropColumn(
                name: "ScheduleMessage",
                table: "CalendarReminderDeliveries");

            migrationBuilder.DropColumn(
                name: "ScheduleOwnerId",
                table: "CalendarReminderDeliveries");

            migrationBuilder.DropColumn(
                name: "ScheduleTiming",
                table: "CalendarReminderDeliveries");

            migrationBuilder.AlterColumn<int>(
                name: "CalendarEventId",
                table: "CalendarReminderDeliveries",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0,
                oldClrType: typeof(int),
                oldType: "INTEGER",
                oldNullable: true);
        }
    }
}
