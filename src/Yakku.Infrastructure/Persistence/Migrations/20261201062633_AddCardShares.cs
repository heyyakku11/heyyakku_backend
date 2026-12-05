using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Yakku.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddCardShares : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "card_shares",
                columns: table => new
                {
                    share_code = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    card_id = table.Column<Guid>(type: "uuid", nullable: false),
                    card_type = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    instagram = table.Column<int>(type: "integer", nullable: false, defaultValue: 0),
                    whatsapp = table.Column<int>(type: "integer", nullable: false, defaultValue: 0),
                    facebook = table.Column<int>(type: "integer", nullable: false, defaultValue: 0),
                    snapchat = table.Column<int>(type: "integer", nullable: false, defaultValue: 0),
                    updated_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_card_shares", x => x.share_code);
                    table.CheckConstraint("CK_card_shares_card_type", "\"card_type\" IN ('POLL', 'CHECK', 'PERSONALITY')");
                    table.CheckConstraint("CK_card_shares_counts", "\"instagram\" >= 0 AND \"whatsapp\" >= 0 AND \"facebook\" >= 0 AND \"snapchat\" >= 0");
                    table.ForeignKey(
                        name: "FK_card_shares_share_codes_share_code",
                        column: x => x.share_code,
                        principalTable: "share_codes",
                        principalColumn: "code",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_card_shares_users_user_id",
                        column: x => x.user_id,
                        principalTable: "users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_card_shares_card_type_card_id",
                table: "card_shares",
                columns: new[] { "card_type", "card_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_card_shares_user_id",
                table: "card_shares",
                column: "user_id");

            // Cards that already exist get their row with every counter at 0, so they can be tracked too. Each row is
            // joined to the share code registry (the foreign key needs it) and to its owner; counters take the default.
            migrationBuilder.Sql("""
                INSERT INTO card_shares (share_code, user_id, card_id, card_type)
                SELECT p.share_code, p.created_by, p.id, 'POLL'
                FROM polls p
                JOIN share_codes s ON s.code = p.share_code AND s.poll_id = p.id
                JOIN users u ON u."Id" = p.created_by
                ON CONFLICT DO NOTHING;

                INSERT INTO card_shares (share_code, user_id, card_id, card_type)
                SELECT c.share_code, c.user_id, c.id, 'CHECK'
                FROM user_checks c
                JOIN share_codes s ON s.code = c.share_code AND s.user_check_id = c.id
                JOIN users u ON u."Id" = c.user_id
                ON CONFLICT DO NOTHING;

                INSERT INTO card_shares (share_code, user_id, card_id, card_type)
                SELECT pc.share_code, pc.user_id, pc.id, 'PERSONALITY'
                FROM personality_cards pc
                JOIN share_codes s ON s.code = pc.share_code AND s.personality_card_id = pc.id
                JOIN users u ON u."Id" = pc.user_id
                ON CONFLICT DO NOTHING;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "card_shares");
        }
    }
}
