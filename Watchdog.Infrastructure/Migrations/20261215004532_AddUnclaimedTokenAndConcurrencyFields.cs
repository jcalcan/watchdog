using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Watchdog.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddUnclaimedTokenAndConcurrencyFields : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "claim_nonce",
                table: "ring_account_links",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "claim_nonce_time_ms",
                table: "ring_account_links",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "claim_status",
                table: "ring_account_links",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "token_version",
                table: "ring_account_links",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "unclaimed_created_at",
                table: "ring_account_links",
                type: "timestamptz",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_ring_account_links_account_claim",
                table: "ring_account_links",
                columns: new[] { "ring_account_id", "claim_status" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_ring_account_links_account_claim",
                table: "ring_account_links");

            migrationBuilder.DropColumn(
                name: "claim_nonce",
                table: "ring_account_links");

            migrationBuilder.DropColumn(
                name: "claim_nonce_time_ms",
                table: "ring_account_links");

            migrationBuilder.DropColumn(
                name: "claim_status",
                table: "ring_account_links");

            migrationBuilder.DropColumn(
                name: "token_version",
                table: "ring_account_links");

            migrationBuilder.DropColumn(
                name: "unclaimed_created_at",
                table: "ring_account_links");
        }
    }
}
