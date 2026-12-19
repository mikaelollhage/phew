using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Phew.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddCalendarArchitectureAndPersonalProfiles : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "DefaultCalendarVisibility",
                table: "FamilyMembers",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "CalendarSourceId",
                table: "CalendarEvents",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "OwnerFamilyMemberId",
                table: "CalendarEvents",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "Visibility",
                table: "CalendarEvents",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.CreateTable(
                name: "CalendarSources",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Provider = table.Column<int>(type: "INTEGER", nullable: false),
                    OwnershipScope = table.Column<int>(type: "INTEGER", nullable: false),
                    OwnerFamilyMemberId = table.Column<int>(type: "INTEGER", nullable: true),
                    ExternalCalendarId = table.Column<string>(type: "TEXT", maxLength: 256, nullable: true),
                    DisplayName = table.Column<string>(type: "TEXT", maxLength: 120, nullable: false),
                    ColorKey = table.Column<string>(type: "TEXT", maxLength: 32, nullable: true),
                    IsEnabled = table.Column<bool>(type: "INTEGER", nullable: false, defaultValue: true),
                    DefaultVisibility = table.Column<int>(type: "INTEGER", nullable: false, defaultValue: 0),
                    SyncStatus = table.Column<int>(type: "INTEGER", nullable: false, defaultValue: 0),
                    LastSyncedAtUtc = table.Column<long>(type: "INTEGER", nullable: true),
                    LastSyncError = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: true),
                    SyncMetadataJson = table.Column<string>(type: "TEXT", maxLength: 4000, nullable: true),
                    ProviderAccountHint = table.Column<string>(type: "TEXT", maxLength: 200, nullable: true),
                    CreatedAt = table.Column<long>(type: "INTEGER", nullable: false),
                    UpdatedAt = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CalendarSources", x => x.Id);
                    table.CheckConstraint("CK_CalendarSources_OwnershipScope", "(OwnershipScope = 0 AND OwnerFamilyMemberId IS NULL) OR (OwnershipScope = 1 AND OwnerFamilyMemberId IS NOT NULL)");
                    table.CheckConstraint("CK_CalendarSources_SharedFamilyProvider", "Provider <> 4 OR OwnershipScope = 0");
                    table.ForeignKey(
                        name: "FK_CalendarSources_FamilyMembers_OwnerFamilyMemberId",
                        column: x => x.OwnerFamilyMemberId,
                        principalTable: "FamilyMembers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ExternalCalendarEvents",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    CalendarSourceId = table.Column<int>(type: "INTEGER", nullable: false),
                    ExternalEventId = table.Column<string>(type: "TEXT", maxLength: 256, nullable: false),
                    ExternalSeriesMasterId = table.Column<string>(type: "TEXT", maxLength: 256, nullable: true),
                    Title = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    Description = table.Column<string>(type: "TEXT", maxLength: 4000, nullable: true),
                    StartUtc = table.Column<long>(type: "INTEGER", nullable: false),
                    EndUtc = table.Column<long>(type: "INTEGER", nullable: false),
                    AllDayStartDate = table.Column<DateOnly>(type: "TEXT", nullable: true),
                    AllDayEndDateExclusive = table.Column<DateOnly>(type: "TEXT", nullable: true),
                    TimeZoneId = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false, defaultValue: "Europe/Stockholm"),
                    IsAllDay = table.Column<bool>(type: "INTEGER", nullable: false, defaultValue: false),
                    Location = table.Column<string>(type: "TEXT", maxLength: 200, nullable: true),
                    IsCancelled = table.Column<bool>(type: "INTEGER", nullable: false, defaultValue: false),
                    IsDeletedAtProvider = table.Column<bool>(type: "INTEGER", nullable: false, defaultValue: false),
                    RecurrenceRule = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true),
                    ProviderRecurrenceReference = table.Column<string>(type: "TEXT", maxLength: 256, nullable: true),
                    ProviderETag = table.Column<string>(type: "TEXT", maxLength: 256, nullable: true),
                    IsProviderPrivate = table.Column<bool>(type: "INTEGER", nullable: false, defaultValue: false),
                    VisibilityOverride = table.Column<int>(type: "INTEGER", nullable: true),
                    OwnerFamilyMemberId = table.Column<int>(type: "INTEGER", nullable: true),
                    LastSyncedAtUtc = table.Column<long>(type: "INTEGER", nullable: false),
                    CreatedAt = table.Column<long>(type: "INTEGER", nullable: false),
                    UpdatedAt = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ExternalCalendarEvents", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ExternalCalendarEvents_CalendarSources_CalendarSourceId",
                        column: x => x.CalendarSourceId,
                        principalTable: "CalendarSources",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_ExternalCalendarEvents_FamilyMembers_OwnerFamilyMemberId",
                        column: x => x.OwnerFamilyMemberId,
                        principalTable: "FamilyMembers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateTable(
                name: "ExternalCalendarEventParticipants",
                columns: table => new
                {
                    ExternalCalendarEventId = table.Column<int>(type: "INTEGER", nullable: false),
                    FamilyMemberId = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ExternalCalendarEventParticipants", x => new { x.ExternalCalendarEventId, x.FamilyMemberId });
                    table.ForeignKey(
                        name: "FK_ExternalCalendarEventParticipants_ExternalCalendarEvents_ExternalCalendarEventId",
                        column: x => x.ExternalCalendarEventId,
                        principalTable: "ExternalCalendarEvents",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_ExternalCalendarEventParticipants_FamilyMembers_FamilyMemberId",
                        column: x => x.FamilyMemberId,
                        principalTable: "FamilyMembers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_CalendarEvents_CalendarSourceId",
                table: "CalendarEvents",
                column: "CalendarSourceId");

            migrationBuilder.CreateIndex(
                name: "IX_CalendarEvents_OwnerFamilyMemberId",
                table: "CalendarEvents",
                column: "OwnerFamilyMemberId");

            migrationBuilder.CreateIndex(
                name: "IX_CalendarSources_Household_Provider_ExternalCalendarId",
                table: "CalendarSources",
                columns: new[] { "Provider", "ExternalCalendarId" },
                unique: true,
                filter: "\"OwnerFamilyMemberId\" IS NULL AND \"ExternalCalendarId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_CalendarSources_IsEnabled",
                table: "CalendarSources",
                column: "IsEnabled");

            migrationBuilder.CreateIndex(
                name: "IX_CalendarSources_OwnerFamilyMemberId",
                table: "CalendarSources",
                column: "OwnerFamilyMemberId");

            migrationBuilder.CreateIndex(
                name: "IX_CalendarSources_OwnershipScope_OwnerFamilyMemberId",
                table: "CalendarSources",
                columns: new[] { "OwnershipScope", "OwnerFamilyMemberId" });

            migrationBuilder.CreateIndex(
                name: "IX_CalendarSources_Personal_Provider_ExternalCalendarId",
                table: "CalendarSources",
                columns: new[] { "Provider", "OwnerFamilyMemberId", "ExternalCalendarId" },
                unique: true,
                filter: "\"OwnerFamilyMemberId\" IS NOT NULL AND \"ExternalCalendarId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_CalendarSources_Provider",
                table: "CalendarSources",
                column: "Provider");

            migrationBuilder.CreateIndex(
                name: "IX_ExternalCalendarEventParticipants_FamilyMemberId",
                table: "ExternalCalendarEventParticipants",
                column: "FamilyMemberId");

            migrationBuilder.CreateIndex(
                name: "IX_ExternalCalendarEvents_CalendarSourceId_ExternalEventId",
                table: "ExternalCalendarEvents",
                columns: new[] { "CalendarSourceId", "ExternalEventId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ExternalCalendarEvents_OwnerFamilyMemberId",
                table: "ExternalCalendarEvents",
                column: "OwnerFamilyMemberId");

            migrationBuilder.CreateIndex(
                name: "IX_ExternalCalendarEvents_Source_ActiveState",
                table: "ExternalCalendarEvents",
                columns: new[] { "CalendarSourceId", "IsCancelled", "IsDeletedAtProvider" });

            migrationBuilder.CreateIndex(
                name: "IX_ExternalCalendarEvents_StartUtc_EndUtc",
                table: "ExternalCalendarEvents",
                columns: new[] { "StartUtc", "EndUtc" });

            migrationBuilder.AddForeignKey(
                name: "FK_CalendarEvents_CalendarSources_CalendarSourceId",
                table: "CalendarEvents",
                column: "CalendarSourceId",
                principalTable: "CalendarSources",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            migrationBuilder.AddForeignKey(
                name: "FK_CalendarEvents_FamilyMembers_OwnerFamilyMemberId",
                table: "CalendarEvents",
                column: "OwnerFamilyMemberId",
                principalTable: "FamilyMembers",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_CalendarEvents_CalendarSources_CalendarSourceId",
                table: "CalendarEvents");

            migrationBuilder.DropForeignKey(
                name: "FK_CalendarEvents_FamilyMembers_OwnerFamilyMemberId",
                table: "CalendarEvents");

            migrationBuilder.DropTable(
                name: "ExternalCalendarEventParticipants");

            migrationBuilder.DropTable(
                name: "ExternalCalendarEvents");

            migrationBuilder.DropTable(
                name: "CalendarSources");

            migrationBuilder.DropIndex(
                name: "IX_CalendarEvents_CalendarSourceId",
                table: "CalendarEvents");

            migrationBuilder.DropIndex(
                name: "IX_CalendarEvents_OwnerFamilyMemberId",
                table: "CalendarEvents");

            migrationBuilder.DropColumn(
                name: "DefaultCalendarVisibility",
                table: "FamilyMembers");

            migrationBuilder.DropColumn(
                name: "CalendarSourceId",
                table: "CalendarEvents");

            migrationBuilder.DropColumn(
                name: "OwnerFamilyMemberId",
                table: "CalendarEvents");

            migrationBuilder.DropColumn(
                name: "Visibility",
                table: "CalendarEvents");
        }
    }
}
