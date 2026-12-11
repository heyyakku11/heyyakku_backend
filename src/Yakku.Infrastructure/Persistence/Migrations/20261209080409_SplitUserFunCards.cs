using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Yakku.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class SplitUserFunCards : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_share_codes_content_type",
                table: "share_codes");

            migrationBuilder.DropCheckConstraint(
                name: "CK_share_codes_one_target",
                table: "share_codes");

            migrationBuilder.DropCheckConstraint(
                name: "CK_reason_reports_content_type",
                table: "reason_reports");

            migrationBuilder.DropCheckConstraint(
                name: "CK_payment_orders_card_unlock_shape",
                table: "payment_orders");

            migrationBuilder.DropCheckConstraint(
                name: "CK_card_unlocks_content_type",
                table: "card_unlocks");

            migrationBuilder.DropCheckConstraint(
                name: "CK_card_shares_card_type",
                table: "card_shares");

            migrationBuilder.RenameColumn(
                name: "Status",
                table: "user_checks",
                newName: "status");

            migrationBuilder.AlterColumn<int>(
                name: "status",
                table: "user_checks",
                type: "integer",
                nullable: false,
                defaultValue: 0,
                oldClrType: typeof(int),
                oldType: "integer");

            // Fun cards now live in user_fun_cards. Existing fun-card rows are not carried over (start fresh): delete
            // them here; their votes, share-code rows and share counters cascade.
            migrationBuilder.Sql(
                """
                DELETE FROM user_checks
                WHERE check_id IN (SELECT id FROM checks WHERE live_week_start IS NULL);
                """);

            // Every remaining made check was already shared and live before drafts existed, so give it the status that
            // matches its state: 2 closed, 3 expired, otherwise 1 active (CardStatus is stored as an integer).
            migrationBuilder.Sql(
                """
                UPDATE user_checks
                SET status = CASE
                    WHEN closed_at IS NOT NULL THEN 2
                    WHEN expires_at IS NOT NULL AND expires_at <= now() THEN 3
                    ELSE 1
                END;
                """);

            migrationBuilder.AddColumn<Guid>(
                name: "user_fun_card_id",
                table: "share_codes",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "user_fun_cards",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    check_id = table.Column<Guid>(type: "uuid", nullable: false),
                    share_code = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    status = table.Column<int>(type: "integer", nullable: false, defaultValue: 0),
                    closed_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    expires_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_user_fun_cards", x => x.id);
                    table.CheckConstraint("CK_user_fun_cards_share_code_not_blank", "char_length(btrim(\"share_code\")) > 0");
                    table.ForeignKey(
                        name: "FK_user_fun_cards_checks_check_id",
                        column: x => x.check_id,
                        principalTable: "checks",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_user_fun_cards_users_user_id",
                        column: x => x.user_id,
                        principalTable: "users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "user_fun_card_votes",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_fun_card_id = table.Column<Guid>(type: "uuid", nullable: false),
                    check_id = table.Column<Guid>(type: "uuid", nullable: false),
                    check_option_id = table.Column<Guid>(type: "uuid", nullable: true),
                    custom_answer = table.Column<string>(type: "text", nullable: true),
                    voter_id = table.Column<Guid>(type: "uuid", nullable: false),
                    voter_role = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false, defaultValue: "USER"),
                    reason = table.Column<string>(type: "text", nullable: true),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_user_fun_card_votes", x => x.id);
                    table.CheckConstraint("CK_user_fun_card_votes_custom_answer_not_blank", "\"custom_answer\" IS NULL OR char_length(btrim(\"custom_answer\")) > 0");
                    table.CheckConstraint("CK_user_fun_card_votes_one_choice", "(\"check_option_id\" IS NOT NULL AND \"custom_answer\" IS NULL)\nOR\n(\"check_option_id\" IS NULL AND \"custom_answer\" IS NOT NULL)");
                    table.CheckConstraint("CK_user_fun_card_votes_reason_not_blank", "\"reason\" IS NULL OR char_length(btrim(\"reason\")) > 0");
                    table.ForeignKey(
                        name: "FK_user_fun_card_votes_check_options_check_option_id_check_id",
                        columns: x => new { x.check_option_id, x.check_id },
                        principalTable: "check_options",
                        principalColumns: new[] { "id", "check_id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_user_fun_card_votes_user_fun_cards_user_fun_card_id",
                        column: x => x.user_fun_card_id,
                        principalTable: "user_fun_cards",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_share_codes_user_fun_card_id",
                table: "share_codes",
                column: "user_fun_card_id",
                unique: true,
                filter: "\"user_fun_card_id\" IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "CK_share_codes_content_type",
                table: "share_codes",
                sql: "\"content_type\" IN ('POLL', 'CHECK', 'PERSONALITY', 'FUNCARD')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_share_codes_one_target",
                table: "share_codes",
                sql: "(\"content_type\" = 'POLL' AND \"poll_id\" IS NOT NULL AND \"user_check_id\" IS NULL AND \"user_fun_card_id\" IS NULL AND \"personality_card_id\" IS NULL)\nOR\n(\"content_type\" = 'CHECK' AND \"poll_id\" IS NULL AND \"user_check_id\" IS NOT NULL AND \"user_fun_card_id\" IS NULL AND \"personality_card_id\" IS NULL)\nOR\n(\"content_type\" = 'PERSONALITY' AND \"poll_id\" IS NULL AND \"user_check_id\" IS NULL AND \"user_fun_card_id\" IS NULL AND \"personality_card_id\" IS NOT NULL)\nOR\n(\"content_type\" = 'FUNCARD' AND \"poll_id\" IS NULL AND \"user_check_id\" IS NULL AND \"user_fun_card_id\" IS NOT NULL AND \"personality_card_id\" IS NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "CK_reason_reports_content_type",
                table: "reason_reports",
                sql: "\"content_type\" IN ('POLL', 'CHECK', 'FUNCARD')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_payment_orders_card_unlock_shape",
                table: "payment_orders",
                sql: "(\"purchase_type\" <> 'CARDUNLOCK') OR (\"plan_id\" IS NOT NULL AND \"content_type\" IN ('POLL', 'CHECK', 'FUNCARD') AND \"content_id\" IS NOT NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "CK_card_unlocks_content_type",
                table: "card_unlocks",
                sql: "\"content_type\" IN ('POLL', 'CHECK', 'FUNCARD')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_card_shares_card_type",
                table: "card_shares",
                sql: "\"card_type\" IN ('POLL', 'CHECK', 'PERSONALITY', 'FUNCARD')");

            migrationBuilder.CreateIndex(
                name: "IX_user_fun_card_votes_check_option_id",
                table: "user_fun_card_votes",
                column: "check_option_id");

            migrationBuilder.CreateIndex(
                name: "IX_user_fun_card_votes_check_option_id_check_id",
                table: "user_fun_card_votes",
                columns: new[] { "check_option_id", "check_id" });

            migrationBuilder.CreateIndex(
                name: "IX_user_fun_card_votes_user_fun_card_id_voter_id",
                table: "user_fun_card_votes",
                columns: new[] { "user_fun_card_id", "voter_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_user_fun_card_votes_voter_id",
                table: "user_fun_card_votes",
                column: "voter_id");

            migrationBuilder.CreateIndex(
                name: "IX_user_fun_cards_check_id",
                table: "user_fun_cards",
                column: "check_id");

            migrationBuilder.CreateIndex(
                name: "IX_user_fun_cards_share_code",
                table: "user_fun_cards",
                column: "share_code",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_user_fun_cards_user_id_check_id",
                table: "user_fun_cards",
                columns: new[] { "user_id", "check_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_user_fun_cards_user_id_created_at",
                table: "user_fun_cards",
                columns: new[] { "user_id", "created_at" });

            migrationBuilder.AddForeignKey(
                name: "FK_share_codes_user_fun_cards_user_fun_card_id",
                table: "share_codes",
                column: "user_fun_card_id",
                principalTable: "user_fun_cards",
                principalColumn: "id",
                onDelete: ReferentialAction.Cascade);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_share_codes_user_fun_cards_user_fun_card_id",
                table: "share_codes");

            migrationBuilder.DropTable(
                name: "user_fun_card_votes");

            migrationBuilder.DropTable(
                name: "user_fun_cards");

            migrationBuilder.DropIndex(
                name: "IX_share_codes_user_fun_card_id",
                table: "share_codes");

            migrationBuilder.DropCheckConstraint(
                name: "CK_share_codes_content_type",
                table: "share_codes");

            migrationBuilder.DropCheckConstraint(
                name: "CK_share_codes_one_target",
                table: "share_codes");

            migrationBuilder.DropCheckConstraint(
                name: "CK_reason_reports_content_type",
                table: "reason_reports");

            migrationBuilder.DropCheckConstraint(
                name: "CK_payment_orders_card_unlock_shape",
                table: "payment_orders");

            migrationBuilder.DropCheckConstraint(
                name: "CK_card_unlocks_content_type",
                table: "card_unlocks");

            migrationBuilder.DropCheckConstraint(
                name: "CK_card_shares_card_type",
                table: "card_shares");

            migrationBuilder.DropColumn(
                name: "user_fun_card_id",
                table: "share_codes");

            migrationBuilder.RenameColumn(
                name: "status",
                table: "user_checks",
                newName: "Status");

            migrationBuilder.AlterColumn<int>(
                name: "Status",
                table: "user_checks",
                type: "integer",
                nullable: false,
                oldClrType: typeof(int),
                oldType: "integer",
                oldDefaultValue: 0);

            migrationBuilder.AddCheckConstraint(
                name: "CK_share_codes_content_type",
                table: "share_codes",
                sql: "\"content_type\" IN ('POLL', 'CHECK', 'PERSONALITY')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_share_codes_one_target",
                table: "share_codes",
                sql: "(\"content_type\" = 'POLL' AND \"poll_id\" IS NOT NULL AND \"user_check_id\" IS NULL AND \"personality_card_id\" IS NULL)\r\nOR\r\n(\"content_type\" = 'CHECK' AND \"poll_id\" IS NULL AND \"user_check_id\" IS NOT NULL AND \"personality_card_id\" IS NULL)\r\nOR\r\n(\"content_type\" = 'PERSONALITY' AND \"poll_id\" IS NULL AND \"user_check_id\" IS NULL AND \"personality_card_id\" IS NOT NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "CK_reason_reports_content_type",
                table: "reason_reports",
                sql: "\"content_type\" IN ('POLL', 'CHECK')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_payment_orders_card_unlock_shape",
                table: "payment_orders",
                sql: "(\"purchase_type\" <> 'CARDUNLOCK') OR (\"plan_id\" IS NOT NULL AND \"content_type\" IN ('POLL', 'CHECK') AND \"content_id\" IS NOT NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "CK_card_unlocks_content_type",
                table: "card_unlocks",
                sql: "\"content_type\" IN ('POLL', 'CHECK')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_card_shares_card_type",
                table: "card_shares",
                sql: "\"card_type\" IN ('POLL', 'CHECK', 'PERSONALITY')");
        }
    }
}
