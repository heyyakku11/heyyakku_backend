using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Yakku.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Every made card (weekly check or fun card) now closes by itself 24 hours after it is made. Weekly-check
    /// cards made before this had no expiry, so the ones still open get a 24 hour window from the moment this
    /// migration runs. No schema change: only data in user_checks.expires_at.
    /// </summary>
    public partial class MadeChecksExpireAfter24Hours : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Only still-open cards without an expiry. Cards the owner already closed stay closed (they can be
            // reshared, which then sets the expiry).
            migrationBuilder.Sql("""
                UPDATE user_checks
                SET expires_at = now() + interval '24 hours'
                WHERE expires_at IS NULL
                  AND closed_at IS NULL;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Lossy by nature: backfilled cards cannot be told apart from cards made after the 24 hour rule, so
            // every weekly-check card goes back to "no expiry", which is how the old code made them. Fun cards
            // (checks with no live week) keep their 24 hour expiry.
            migrationBuilder.Sql("""
                UPDATE user_checks AS uc
                SET expires_at = NULL
                FROM checks AS c
                WHERE c.id = uc.check_id
                  AND c.live_week_start IS NOT NULL;
                """);
        }
    }
}
