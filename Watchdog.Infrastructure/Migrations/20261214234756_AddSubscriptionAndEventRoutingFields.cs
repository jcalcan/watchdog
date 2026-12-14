using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Watchdog.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddSubscriptionAndEventRoutingFields : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "household_id",
                table: "webhook_events",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "sub_type",
                table: "webhook_events",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "expires_at",
                table: "subscriptions",
                type: "timestamptz",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "plan_id",
                table: "subscriptions",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "source_id",
                table: "subscriptions",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "sub_type",
                table: "subscriptions",
                type: "text",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "household_id",
                table: "webhook_events");

            migrationBuilder.DropColumn(
                name: "sub_type",
                table: "webhook_events");

            migrationBuilder.DropColumn(
                name: "expires_at",
                table: "subscriptions");

            migrationBuilder.DropColumn(
                name: "plan_id",
                table: "subscriptions");

            migrationBuilder.DropColumn(
                name: "source_id",
                table: "subscriptions");

            migrationBuilder.DropColumn(
                name: "sub_type",
                table: "subscriptions");
        }
    }
}
