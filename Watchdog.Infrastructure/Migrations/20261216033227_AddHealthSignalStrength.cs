using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Watchdog.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddHealthSignalStrength : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "event_time_utc",
                table: "health_samples",
                type: "timestamptz",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "signal_strength",
                table: "health_samples",
                type: "text",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "event_time_utc",
                table: "health_samples");

            migrationBuilder.DropColumn(
                name: "signal_strength",
                table: "health_samples");
        }
    }
}
