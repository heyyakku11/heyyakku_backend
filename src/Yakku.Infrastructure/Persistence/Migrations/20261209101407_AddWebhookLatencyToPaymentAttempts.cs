using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Yakku.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddWebhookLatencyToPaymentAttempts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "webhook_delivery_latency_ms",
                table: "payment_attempts",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "webhook_processing_latency_ms",
                table: "payment_attempts",
                type: "integer",
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "CK_payment_attempts_webhook_latency_not_negative",
                table: "payment_attempts",
                sql: "(\"webhook_delivery_latency_ms\" IS NULL OR \"webhook_delivery_latency_ms\" >= 0) AND (\"webhook_processing_latency_ms\" IS NULL OR \"webhook_processing_latency_ms\" >= 0)");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_payment_attempts_webhook_latency_not_negative",
                table: "payment_attempts");

            migrationBuilder.DropColumn(
                name: "webhook_delivery_latency_ms",
                table: "payment_attempts");

            migrationBuilder.DropColumn(
                name: "webhook_processing_latency_ms",
                table: "payment_attempts");
        }
    }
}
