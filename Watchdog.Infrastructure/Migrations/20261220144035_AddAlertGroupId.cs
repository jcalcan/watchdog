using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Watchdog.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddAlertGroupId : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_alerts_household_id",
                table: "alerts");

            migrationBuilder.AddColumn<Guid>(
                name: "group_id",
                table: "alerts",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"));

            migrationBuilder.CreateIndex(
                name: "ix_alerts_household_created_at",
                table: "alerts",
                columns: new[] { "household_id", "created_at" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_alerts_household_created_at",
                table: "alerts");

            migrationBuilder.DropColumn(
                name: "group_id",
                table: "alerts");

            migrationBuilder.CreateIndex(
                name: "IX_alerts_household_id",
                table: "alerts",
                column: "household_id");
        }
    }
}
