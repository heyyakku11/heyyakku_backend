using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Yakku.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class SplitFunCardCatalog : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_saved_cards_checks_funcard_id",
                table: "saved_cards");

            migrationBuilder.DropForeignKey(
                name: "FK_user_fun_card_votes_check_options_check_option_id_check_id",
                table: "user_fun_card_votes");

            migrationBuilder.DropForeignKey(
                name: "FK_user_fun_cards_checks_check_id",
                table: "user_fun_cards");

            migrationBuilder.DropCheckConstraint(
                name: "CK_user_fun_card_votes_one_choice",
                table: "user_fun_card_votes");

            migrationBuilder.DropCheckConstraint(
                name: "CK_checks_live_week_start",
                table: "checks");

            migrationBuilder.RenameColumn(
                name: "check_id",
                table: "user_fun_cards",
                newName: "fun_card_id");

            migrationBuilder.RenameIndex(
                name: "IX_user_fun_cards_user_id_check_id",
                table: "user_fun_cards",
                newName: "IX_user_fun_cards_user_id_fun_card_id");

            migrationBuilder.RenameIndex(
                name: "IX_user_fun_cards_check_id",
                table: "user_fun_cards",
                newName: "IX_user_fun_cards_fun_card_id");

            migrationBuilder.RenameColumn(
                name: "check_option_id",
                table: "user_fun_card_votes",
                newName: "fun_card_option_id");

            migrationBuilder.RenameColumn(
                name: "check_id",
                table: "user_fun_card_votes",
                newName: "fun_card_id");

            migrationBuilder.RenameIndex(
                name: "IX_user_fun_card_votes_check_option_id_check_id",
                table: "user_fun_card_votes",
                newName: "IX_user_fun_card_votes_fun_card_option_id_fun_card_id");

            migrationBuilder.RenameIndex(
                name: "IX_user_fun_card_votes_check_option_id",
                table: "user_fun_card_votes",
                newName: "IX_user_fun_card_votes_fun_card_option_id");

            migrationBuilder.CreateTable(
                name: "fun_cards",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    title = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    question = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    is_active = table.Column<bool>(type: "boolean", nullable: false, defaultValue: true),
                    card_theme_id = table.Column<Guid>(type: "uuid", nullable: true),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_fun_cards", x => x.id);
                    table.ForeignKey(
                        name: "FK_fun_cards_card_themes_card_theme_id",
                        column: x => x.card_theme_id,
                        principalTable: "card_themes",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "fun_card_options",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    fun_card_id = table.Column<Guid>(type: "uuid", nullable: false),
                    text = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    sort_order = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_fun_card_options", x => x.id);
                    table.UniqueConstraint("AK_fun_card_options_id_fun_card_id", x => new { x.id, x.fun_card_id });
                    table.ForeignKey(
                        name: "FK_fun_card_options_fun_cards_fun_card_id",
                        column: x => x.fun_card_id,
                        principalTable: "fun_cards",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            // Move the admin-made fun cards (checks without a live week) and their options into the new tables,
            // keeping their ids so made fun cards, their answers and saved cards stay valid.
            migrationBuilder.Sql("""
                INSERT INTO fun_cards (id, title, question, is_active, card_theme_id, created_at, updated_at)
                SELECT id, title, question, is_active, card_theme_id, created_at, updated_at
                FROM checks
                WHERE live_week_start IS NULL;
                """);
            migrationBuilder.Sql("""
                INSERT INTO fun_card_options (id, fun_card_id, text, sort_order)
                SELECT id, check_id, text, sort_order
                FROM check_options
                WHERE check_id IN (SELECT id FROM fun_cards);
                """);

            migrationBuilder.AddCheckConstraint(
                name: "CK_user_fun_card_votes_one_choice",
                table: "user_fun_card_votes",
                sql: "(\"fun_card_option_id\" IS NOT NULL AND \"custom_answer\" IS NULL)\nOR\n(\"fun_card_option_id\" IS NULL AND \"custom_answer\" IS NOT NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "CK_checks_live_week_start",
                table: "checks",
                sql: "EXTRACT(ISODOW FROM \"live_week_start\") = 1");

            migrationBuilder.CreateIndex(
                name: "IX_fun_card_options_fun_card_id_sort_order",
                table: "fun_card_options",
                columns: new[] { "fun_card_id", "sort_order" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_fun_cards_card_theme_id",
                table: "fun_cards",
                column: "card_theme_id");

            migrationBuilder.CreateIndex(
                name: "IX_fun_cards_created_at",
                table: "fun_cards",
                column: "created_at");

            migrationBuilder.AddForeignKey(
                name: "FK_saved_cards_fun_cards_funcard_id",
                table: "saved_cards",
                column: "funcard_id",
                principalTable: "fun_cards",
                principalColumn: "id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "FK_user_fun_card_votes_fun_card_options_fun_card_option_id_fun~",
                table: "user_fun_card_votes",
                columns: new[] { "fun_card_option_id", "fun_card_id" },
                principalTable: "fun_card_options",
                principalColumns: new[] { "id", "fun_card_id" },
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_user_fun_cards_fun_cards_fun_card_id",
                table: "user_fun_cards",
                column: "fun_card_id",
                principalTable: "fun_cards",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            // The fun cards now live in fun_cards; their old options go with them by cascade.
            migrationBuilder.Sql("DELETE FROM checks WHERE live_week_start IS NULL;");

            migrationBuilder.AlterColumn<DateOnly>(
                name: "live_week_start",
                table: "checks",
                type: "date",
                nullable: false,
                defaultValue: new DateOnly(1, 1, 1),
                oldClrType: typeof(DateOnly),
                oldType: "date",
                oldNullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_saved_cards_fun_cards_funcard_id",
                table: "saved_cards");

            migrationBuilder.DropForeignKey(
                name: "FK_user_fun_card_votes_fun_card_options_fun_card_option_id_fun~",
                table: "user_fun_card_votes");

            migrationBuilder.DropForeignKey(
                name: "FK_user_fun_cards_fun_cards_fun_card_id",
                table: "user_fun_cards");

            migrationBuilder.DropTable(
                name: "fun_card_options");

            migrationBuilder.DropTable(
                name: "fun_cards");

            migrationBuilder.DropCheckConstraint(
                name: "CK_user_fun_card_votes_one_choice",
                table: "user_fun_card_votes");

            migrationBuilder.DropCheckConstraint(
                name: "CK_checks_live_week_start",
                table: "checks");

            migrationBuilder.RenameColumn(
                name: "fun_card_id",
                table: "user_fun_cards",
                newName: "check_id");

            migrationBuilder.RenameIndex(
                name: "IX_user_fun_cards_user_id_fun_card_id",
                table: "user_fun_cards",
                newName: "IX_user_fun_cards_user_id_check_id");

            migrationBuilder.RenameIndex(
                name: "IX_user_fun_cards_fun_card_id",
                table: "user_fun_cards",
                newName: "IX_user_fun_cards_check_id");

            migrationBuilder.RenameColumn(
                name: "fun_card_option_id",
                table: "user_fun_card_votes",
                newName: "check_option_id");

            migrationBuilder.RenameColumn(
                name: "fun_card_id",
                table: "user_fun_card_votes",
                newName: "check_id");

            migrationBuilder.RenameIndex(
                name: "IX_user_fun_card_votes_fun_card_option_id_fun_card_id",
                table: "user_fun_card_votes",
                newName: "IX_user_fun_card_votes_check_option_id_check_id");

            migrationBuilder.RenameIndex(
                name: "IX_user_fun_card_votes_fun_card_option_id",
                table: "user_fun_card_votes",
                newName: "IX_user_fun_card_votes_check_option_id");

            migrationBuilder.AlterColumn<DateOnly>(
                name: "live_week_start",
                table: "checks",
                type: "date",
                nullable: true,
                oldClrType: typeof(DateOnly),
                oldType: "date");

            migrationBuilder.AddCheckConstraint(
                name: "CK_user_fun_card_votes_one_choice",
                table: "user_fun_card_votes",
                sql: "(\"check_option_id\" IS NOT NULL AND \"custom_answer\" IS NULL)\nOR\n(\"check_option_id\" IS NULL AND \"custom_answer\" IS NOT NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "CK_checks_live_week_start",
                table: "checks",
                sql: "(\"live_week_start\" IS NULL) OR (EXTRACT(ISODOW FROM \"live_week_start\") = 1)");

            migrationBuilder.AddForeignKey(
                name: "FK_saved_cards_checks_funcard_id",
                table: "saved_cards",
                column: "funcard_id",
                principalTable: "checks",
                principalColumn: "id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "FK_user_fun_card_votes_check_options_check_option_id_check_id",
                table: "user_fun_card_votes",
                columns: new[] { "check_option_id", "check_id" },
                principalTable: "check_options",
                principalColumns: new[] { "id", "check_id" },
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_user_fun_cards_checks_check_id",
                table: "user_fun_cards",
                column: "check_id",
                principalTable: "checks",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);
        }
    }
}
