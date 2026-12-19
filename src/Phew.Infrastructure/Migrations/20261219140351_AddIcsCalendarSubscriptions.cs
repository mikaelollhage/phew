using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Phew.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddIcsCalendarSubscriptions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_ExternalCalendarAccounts_ExternalProvider",
                table: "ExternalCalendarAccounts");

            migrationBuilder.AddColumn<int>(
                name: "ConsecutiveFailureCount",
                table: "ExternalCalendars",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<long>(
                name: "LastSyncAttemptAtUtc",
                table: "ExternalCalendars",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "LastSyncOutcomeMessage",
                table: "ExternalCalendars",
                type: "TEXT",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "NextScheduledSyncAtUtc",
                table: "ExternalCalendars",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "SyncIntervalMinutes",
                table: "ExternalCalendars",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "SubscriptionType",
                table: "CalendarSources",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.CreateIndex(
                name: "IX_ExternalCalendars_NextScheduledSyncAtUtc",
                table: "ExternalCalendars",
                column: "NextScheduledSyncAtUtc");

            migrationBuilder.AddCheckConstraint(
                name: "CK_ExternalCalendarAccounts_ExternalProvider",
                table: "ExternalCalendarAccounts",
                sql: "Provider IN (1, 2, 3, 5)");

            migrationBuilder.CreateIndex(
                name: "IX_CalendarSources_SubscriptionType_IsEnabled",
                table: "CalendarSources",
                columns: new[] { "SubscriptionType", "IsEnabled" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_ExternalCalendars_NextScheduledSyncAtUtc",
                table: "ExternalCalendars");

            migrationBuilder.DropCheckConstraint(
                name: "CK_ExternalCalendarAccounts_ExternalProvider",
                table: "ExternalCalendarAccounts");

            migrationBuilder.DropIndex(
                name: "IX_CalendarSources_SubscriptionType_IsEnabled",
                table: "CalendarSources");

            migrationBuilder.DropColumn(
                name: "ConsecutiveFailureCount",
                table: "ExternalCalendars");

            migrationBuilder.DropColumn(
                name: "LastSyncAttemptAtUtc",
                table: "ExternalCalendars");

            migrationBuilder.DropColumn(
                name: "LastSyncOutcomeMessage",
                table: "ExternalCalendars");

            migrationBuilder.DropColumn(
                name: "NextScheduledSyncAtUtc",
                table: "ExternalCalendars");

            migrationBuilder.DropColumn(
                name: "SyncIntervalMinutes",
                table: "ExternalCalendars");

            migrationBuilder.DropColumn(
                name: "SubscriptionType",
                table: "CalendarSources");

            migrationBuilder.AddCheckConstraint(
                name: "CK_ExternalCalendarAccounts_ExternalProvider",
                table: "ExternalCalendarAccounts",
                sql: "Provider IN (1, 2, 3)");
        }
    }
}
