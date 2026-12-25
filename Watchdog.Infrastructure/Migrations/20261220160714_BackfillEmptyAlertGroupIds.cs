using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Watchdog.Infrastructure.Migrations
{
    /// <summary>
    /// Data backfill: alerts created before incident grouping all carry the EMPTY
    /// group id (all zeros), which made them collapse into one bogus incident.
    /// Assign each such alert its OWN fresh group id so every legacy alert becomes
    /// a singleton incident. gen_random_uuid() is evaluated per row, so every
    /// updated row gets a distinct value. Idempotent (a second run finds no empty
    /// rows) and lossless (only group_id of empty-group rows changes).
    /// </summary>
    public partial class BackfillEmptyAlertGroupIds : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Postgres 13+ ships gen_random_uuid() in core (pgcrypto otherwise).
            migrationBuilder.Sql(
                "UPDATE alerts SET group_id = gen_random_uuid() " +
                "WHERE group_id = '00000000-0000-0000-0000-000000000000';");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Irreversible by design: the original empty group ids carried no
            // information, so there is nothing to restore. No-op down.
        }
    }
}
