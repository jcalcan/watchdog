using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Watchdog.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddVaultObjectStorage : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "object_key",
                table: "incident_media",
                type: "character varying(512)",
                maxLength: 512,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "storage_backend",
                table: "incident_media",
                type: "character varying(32)",
                maxLength: 32,
                nullable: false,
                defaultValue: "database");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "object_key",
                table: "incident_media");

            migrationBuilder.DropColumn(
                name: "storage_backend",
                table: "incident_media");
        }
    }
}
