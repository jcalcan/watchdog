using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Watchdog.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddBetaInvitesAndFeedback : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "beta_invite_id",
                table: "magic_link_tokens",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "beta_feedback",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    household_id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    rating = table.Column<int>(type: "integer", nullable: false),
                    category = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    message = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_beta_feedback", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "beta_invites",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    email = table.Column<string>(type: "character varying(320)", maxLength: 320, nullable: false),
                    code_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    created_by_email = table.Column<string>(type: "character varying(320)", maxLength: 320, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false),
                    expires_at = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false),
                    redeemed_at = table.Column<DateTimeOffset>(type: "timestamptz", nullable: true),
                    redeemed_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    redeemed_household_id = table.Column<Guid>(type: "uuid", nullable: true),
                    revoked_at = table.Column<DateTimeOffset>(type: "timestamptz", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_beta_invites", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_beta_feedback_household",
                table: "beta_feedback",
                column: "household_id");

            migrationBuilder.CreateIndex(
                name: "ix_beta_invites_email",
                table: "beta_invites",
                column: "email");

            migrationBuilder.CreateIndex(
                name: "ux_beta_invites_code_hash",
                table: "beta_invites",
                column: "code_hash",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "beta_feedback");

            migrationBuilder.DropTable(
                name: "beta_invites");

            migrationBuilder.DropColumn(
                name: "beta_invite_id",
                table: "magic_link_tokens");
        }
    }
}
