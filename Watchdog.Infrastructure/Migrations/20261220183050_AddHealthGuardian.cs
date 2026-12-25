using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Watchdog.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddHealthGuardian : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "device_offline_alerts_enabled",
                table: "notification_preferences",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<int>(
                name: "low_battery_threshold",
                table: "notification_preferences",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "poor_signal_alerts_enabled",
                table: "notification_preferences",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<int>(
                name: "reminder_interval_minutes",
                table: "notification_preferences",
                type: "integer",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "device_health_conditions",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    household_id = table.Column<Guid>(type: "uuid", nullable: false),
                    device_id = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<int>(type: "integer", nullable: false),
                    active = table.Column<bool>(type: "boolean", nullable: false),
                    since = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false),
                    last_sample_at = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false),
                    last_notified_at = table.Column<DateTimeOffset>(type: "timestamptz", nullable: true),
                    resolved_at = table.Column<DateTimeOffset>(type: "timestamptz", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_device_health_conditions", x => x.id);
                    table.ForeignKey(
                        name: "FK_device_health_conditions_devices_device_id",
                        column: x => x.device_id,
                        principalTable: "devices",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_device_health_conditions_households_household_id",
                        column: x => x.household_id,
                        principalTable: "households",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "health_notifications",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    household_id = table.Column<Guid>(type: "uuid", nullable: false),
                    device_id = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<int>(type: "integer", nullable: false),
                    transition = table.Column<int>(type: "integer", nullable: false),
                    dedupe_key = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    occurred_at = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false),
                    status = table.Column<int>(type: "integer", nullable: false),
                    suppressed_reason = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    sent_at = table.Column<DateTimeOffset>(type: "timestamptz", nullable: true),
                    attempt_count = table.Column<int>(type: "integer", nullable: false),
                    next_attempt_at = table.Column<DateTimeOffset>(type: "timestamptz", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamptz", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_health_notifications", x => x.id);
                    table.ForeignKey(
                        name: "FK_health_notifications_devices_device_id",
                        column: x => x.device_id,
                        principalTable: "devices",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_health_notifications_households_household_id",
                        column: x => x.household_id,
                        principalTable: "households",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_device_health_conditions_household_active",
                table: "device_health_conditions",
                columns: new[] { "household_id", "active" });

            migrationBuilder.CreateIndex(
                name: "ux_device_health_conditions_device_kind",
                table: "device_health_conditions",
                columns: new[] { "device_id", "kind" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_health_notifications_device_id",
                table: "health_notifications",
                column: "device_id");

            migrationBuilder.CreateIndex(
                name: "IX_health_notifications_household_id",
                table: "health_notifications",
                column: "household_id");

            migrationBuilder.CreateIndex(
                name: "ix_health_notifications_status_occurred",
                table: "health_notifications",
                columns: new[] { "status", "occurred_at" });

            migrationBuilder.CreateIndex(
                name: "ux_health_notifications_dedupe_key",
                table: "health_notifications",
                column: "dedupe_key",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "device_health_conditions");

            migrationBuilder.DropTable(
                name: "health_notifications");

            migrationBuilder.DropColumn(
                name: "device_offline_alerts_enabled",
                table: "notification_preferences");

            migrationBuilder.DropColumn(
                name: "low_battery_threshold",
                table: "notification_preferences");

            migrationBuilder.DropColumn(
                name: "poor_signal_alerts_enabled",
                table: "notification_preferences");

            migrationBuilder.DropColumn(
                name: "reminder_interval_minutes",
                table: "notification_preferences");
        }
    }
}
