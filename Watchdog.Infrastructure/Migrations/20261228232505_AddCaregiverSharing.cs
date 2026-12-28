using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Watchdog.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddCaregiverSharing : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "caregiver_invite_id",
                table: "magic_link_tokens",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "can_receive_alerts",
                table: "household_members",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "can_view_alerts",
                table: "household_members",
                type: "boolean",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<bool>(
                name: "can_view_health",
                table: "household_members",
                type: "boolean",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<bool>(
                name: "can_view_vault",
                table: "household_members",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "revoked_at",
                table: "household_members",
                type: "timestamptz",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "caregiver_audits",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    household_id = table.Column<Guid>(type: "uuid", nullable: false),
                    actor_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    actor_email = table.Column<string>(type: "character varying(320)", maxLength: 320, nullable: false),
                    action = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    target_email = table.Column<string>(type: "character varying(320)", maxLength: 320, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_caregiver_audits", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "caregiver_invites",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    household_id = table.Column<Guid>(type: "uuid", nullable: false),
                    email = table.Column<string>(type: "character varying(320)", maxLength: 320, nullable: false),
                    code_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    created_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_by_email = table.Column<string>(type: "character varying(320)", maxLength: 320, nullable: false),
                    can_view_alerts = table.Column<bool>(type: "boolean", nullable: false),
                    can_view_health = table.Column<bool>(type: "boolean", nullable: false),
                    can_view_vault = table.Column<bool>(type: "boolean", nullable: false),
                    can_receive_alerts = table.Column<bool>(type: "boolean", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false),
                    expires_at = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false),
                    accepted_at = table.Column<DateTimeOffset>(type: "timestamptz", nullable: true),
                    accepted_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    revoked_at = table.Column<DateTimeOffset>(type: "timestamptz", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_caregiver_invites", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_caregiver_audits_household",
                table: "caregiver_audits",
                column: "household_id");

            migrationBuilder.CreateIndex(
                name: "ix_caregiver_invites_household",
                table: "caregiver_invites",
                column: "household_id");

            migrationBuilder.CreateIndex(
                name: "ux_caregiver_invites_code_hash",
                table: "caregiver_invites",
                column: "code_hash",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "caregiver_audits");

            migrationBuilder.DropTable(
                name: "caregiver_invites");

            migrationBuilder.DropColumn(
                name: "caregiver_invite_id",
                table: "magic_link_tokens");

            migrationBuilder.DropColumn(
                name: "can_receive_alerts",
                table: "household_members");

            migrationBuilder.DropColumn(
                name: "can_view_alerts",
                table: "household_members");

            migrationBuilder.DropColumn(
                name: "can_view_health",
                table: "household_members");

            migrationBuilder.DropColumn(
                name: "can_view_vault",
                table: "household_members");

            migrationBuilder.DropColumn(
                name: "revoked_at",
                table: "household_members");
        }
    }
}
