using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Phew.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddExternalCalendarAccountFoundation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_CalendarSources_Household_Provider_ExternalCalendarId",
                table: "CalendarSources");

            migrationBuilder.DropIndex(
                name: "IX_CalendarSources_Personal_Provider_ExternalCalendarId",
                table: "CalendarSources");

            migrationBuilder.AddColumn<int>(
                name: "ExternalCalendarAccountId",
                table: "CalendarSources",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "ExternalCalendarAccounts",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Provider = table.Column<int>(type: "INTEGER", nullable: false),
                    DisplayName = table.Column<string>(type: "TEXT", maxLength: 120, nullable: false),
                    ExternalAccountIdentifier = table.Column<string>(type: "TEXT", maxLength: 256, nullable: false),
                    AccountHint = table.Column<string>(type: "TEXT", maxLength: 200, nullable: true),
                    OwnerFamilyMemberId = table.Column<int>(type: "INTEGER", nullable: true),
                    IsHouseholdAccount = table.Column<bool>(type: "INTEGER", nullable: false, defaultValue: false),
                    ConnectionStatus = table.Column<int>(type: "INTEGER", nullable: false, defaultValue: 0),
                    CreatedAt = table.Column<long>(type: "INTEGER", nullable: false),
                    UpdatedAt = table.Column<long>(type: "INTEGER", nullable: false),
                    LastSuccessfulSyncAt = table.Column<long>(type: "INTEGER", nullable: true),
                    LastErrorAt = table.Column<long>(type: "INTEGER", nullable: true),
                    LastErrorCode = table.Column<int>(type: "INTEGER", nullable: true),
                    LastErrorMessage = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ExternalCalendarAccounts", x => x.Id);
                    table.CheckConstraint("CK_ExternalCalendarAccounts_ExternalProvider", "Provider IN (1, 2, 3)");
                    table.CheckConstraint("CK_ExternalCalendarAccounts_Ownership", "(IsHouseholdAccount = 1 AND OwnerFamilyMemberId IS NULL) OR (IsHouseholdAccount = 0 AND OwnerFamilyMemberId IS NOT NULL)");
                    table.ForeignKey(
                        name: "FK_ExternalCalendarAccounts_FamilyMembers_OwnerFamilyMemberId",
                        column: x => x.OwnerFamilyMemberId,
                        principalTable: "FamilyMembers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ExternalCalendarAccountTokens",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    ExternalCalendarAccountId = table.Column<int>(type: "INTEGER", nullable: false),
                    EncryptedAccessToken = table.Column<string>(type: "TEXT", maxLength: 4000, nullable: true),
                    EncryptedRefreshToken = table.Column<string>(type: "TEXT", maxLength: 4000, nullable: true),
                    AccessTokenExpiresAtUtc = table.Column<long>(type: "INTEGER", nullable: true),
                    GrantedScopes = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: true),
                    EncryptionVersion = table.Column<int>(type: "INTEGER", nullable: false, defaultValue: 1),
                    UpdatedAt = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ExternalCalendarAccountTokens", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ExternalCalendarAccountTokens_ExternalCalendarAccounts_ExternalCalendarAccountId",
                        column: x => x.ExternalCalendarAccountId,
                        principalTable: "ExternalCalendarAccounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ExternalCalendars",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    ExternalCalendarAccountId = table.Column<int>(type: "INTEGER", nullable: false),
                    CalendarSourceId = table.Column<int>(type: "INTEGER", nullable: false),
                    ProviderCalendarIdentifier = table.Column<string>(type: "TEXT", maxLength: 256, nullable: false),
                    DisplayName = table.Column<string>(type: "TEXT", maxLength: 120, nullable: false),
                    Description = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true),
                    ProviderColorHex = table.Column<string>(type: "TEXT", maxLength: 9, nullable: true),
                    IsReadOnly = table.Column<bool>(type: "INTEGER", nullable: false, defaultValue: true),
                    SyncCursor = table.Column<string>(type: "TEXT", maxLength: 2000, nullable: true),
                    LastSuccessfulSyncAt = table.Column<long>(type: "INTEGER", nullable: true),
                    LastSyncErrorCode = table.Column<int>(type: "INTEGER", nullable: true),
                    LastSyncError = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: true),
                    CreatedAt = table.Column<long>(type: "INTEGER", nullable: false),
                    UpdatedAt = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ExternalCalendars", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ExternalCalendars_CalendarSources_CalendarSourceId",
                        column: x => x.CalendarSourceId,
                        principalTable: "CalendarSources",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_ExternalCalendars_ExternalCalendarAccounts_ExternalCalendarAccountId",
                        column: x => x.ExternalCalendarAccountId,
                        principalTable: "ExternalCalendarAccounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_CalendarSources_Account_ExternalCalendarId",
                table: "CalendarSources",
                columns: new[] { "ExternalCalendarAccountId", "ExternalCalendarId" },
                unique: true,
                filter: "\"ExternalCalendarAccountId\" IS NOT NULL AND \"ExternalCalendarId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_CalendarSources_ExternalCalendarAccountId",
                table: "CalendarSources",
                column: "ExternalCalendarAccountId");

            migrationBuilder.CreateIndex(
                name: "IX_CalendarSources_Household_Provider_ExternalCalendarId",
                table: "CalendarSources",
                columns: new[] { "Provider", "ExternalCalendarId" },
                unique: true,
                filter: "\"ExternalCalendarAccountId\" IS NULL AND \"OwnerFamilyMemberId\" IS NULL AND \"ExternalCalendarId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_CalendarSources_Personal_Provider_ExternalCalendarId",
                table: "CalendarSources",
                columns: new[] { "Provider", "OwnerFamilyMemberId", "ExternalCalendarId" },
                unique: true,
                filter: "\"ExternalCalendarAccountId\" IS NULL AND \"OwnerFamilyMemberId\" IS NOT NULL AND \"ExternalCalendarId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_ExternalCalendarAccounts_Household_Unique",
                table: "ExternalCalendarAccounts",
                columns: new[] { "Provider", "ExternalAccountIdentifier" },
                unique: true,
                filter: "\"IsHouseholdAccount\" = 1 AND \"OwnerFamilyMemberId\" IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_ExternalCalendarAccounts_OwnerFamilyMemberId",
                table: "ExternalCalendarAccounts",
                column: "OwnerFamilyMemberId");

            migrationBuilder.CreateIndex(
                name: "IX_ExternalCalendarAccounts_Personal_Unique",
                table: "ExternalCalendarAccounts",
                columns: new[] { "Provider", "OwnerFamilyMemberId", "ExternalAccountIdentifier" },
                unique: true,
                filter: "\"IsHouseholdAccount\" = 0 AND \"OwnerFamilyMemberId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_ExternalCalendarAccounts_Provider_ConnectionStatus",
                table: "ExternalCalendarAccounts",
                columns: new[] { "Provider", "ConnectionStatus" });

            migrationBuilder.CreateIndex(
                name: "IX_ExternalCalendarAccountTokens_AccountId",
                table: "ExternalCalendarAccountTokens",
                column: "ExternalCalendarAccountId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ExternalCalendars_AccountId_ProviderCalendarId",
                table: "ExternalCalendars",
                columns: new[] { "ExternalCalendarAccountId", "ProviderCalendarIdentifier" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ExternalCalendars_CalendarSourceId",
                table: "ExternalCalendars",
                column: "CalendarSourceId",
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_CalendarSources_ExternalCalendarAccounts_ExternalCalendarAccountId",
                table: "CalendarSources",
                column: "ExternalCalendarAccountId",
                principalTable: "ExternalCalendarAccounts",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_CalendarSources_ExternalCalendarAccounts_ExternalCalendarAccountId",
                table: "CalendarSources");

            migrationBuilder.DropTable(
                name: "ExternalCalendarAccountTokens");

            migrationBuilder.DropTable(
                name: "ExternalCalendars");

            migrationBuilder.DropTable(
                name: "ExternalCalendarAccounts");

            migrationBuilder.DropIndex(
                name: "IX_CalendarSources_Account_ExternalCalendarId",
                table: "CalendarSources");

            migrationBuilder.DropIndex(
                name: "IX_CalendarSources_ExternalCalendarAccountId",
                table: "CalendarSources");

            migrationBuilder.DropIndex(
                name: "IX_CalendarSources_Household_Provider_ExternalCalendarId",
                table: "CalendarSources");

            migrationBuilder.DropIndex(
                name: "IX_CalendarSources_Personal_Provider_ExternalCalendarId",
                table: "CalendarSources");

            migrationBuilder.DropColumn(
                name: "ExternalCalendarAccountId",
                table: "CalendarSources");

            migrationBuilder.CreateIndex(
                name: "IX_CalendarSources_Household_Provider_ExternalCalendarId",
                table: "CalendarSources",
                columns: new[] { "Provider", "ExternalCalendarId" },
                unique: true,
                filter: "\"OwnerFamilyMemberId\" IS NULL AND \"ExternalCalendarId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_CalendarSources_Personal_Provider_ExternalCalendarId",
                table: "CalendarSources",
                columns: new[] { "Provider", "OwnerFamilyMemberId", "ExternalCalendarId" },
                unique: true,
                filter: "\"OwnerFamilyMemberId\" IS NOT NULL AND \"ExternalCalendarId\" IS NOT NULL");
        }
    }
}
