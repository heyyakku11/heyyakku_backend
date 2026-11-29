using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Yakku.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddUserFreeAskConsumedAt : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "free_ask_consumed_at",
                table: "users",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "is_free_ask",
                table: "ask_back_conversations",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            // Everyone starts with the free ask, except people who already bought a plan or a card unlock, or who
            // already started an ask back: for them it counts as consumed.
            migrationBuilder.Sql("""
                UPDATE users
                SET free_ask_consumed_at = now()
                WHERE free_ask_consumed_at IS NULL
                  AND (
                    EXISTS (SELECT 1 FROM user_plan_entitlements e WHERE e.user_id = users."Id")
                    OR EXISTS (SELECT 1 FROM user_plans p WHERE p.user_id = users."Id" AND p.plan_code <> 'free')
                    OR EXISTS (SELECT 1 FROM card_unlocks c WHERE c.owner_user_id = users."Id")
                    OR EXISTS (SELECT 1 FROM ask_back_conversations a WHERE a.creator_user_id = users."Id")
                  );
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "free_ask_consumed_at",
                table: "users");

            migrationBuilder.DropColumn(
                name: "is_free_ask",
                table: "ask_back_conversations");
        }
    }
}
