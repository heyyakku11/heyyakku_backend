using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Yakku.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class StoreCardStatusAsText : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Raw SQL because existing integers must be mapped to names (0 draft, 1 active, 2 closed, 3 expired).
            // An unshared made check becomes CREATED; an unshared fun card stays DRAFT.
            migrationBuilder.Sql(
                """
                ALTER TABLE user_checks ALTER COLUMN status DROP DEFAULT;
                ALTER TABLE user_checks ALTER COLUMN status TYPE character varying(20) USING CASE status
                    WHEN 1 THEN 'ACTIVE'
                    WHEN 2 THEN 'CLOSED'
                    WHEN 3 THEN 'EXPIRED'
                    ELSE 'CREATED'
                END;
                ALTER TABLE user_checks ALTER COLUMN status SET DEFAULT 'CREATED';
                """);

            migrationBuilder.Sql(
                """
                ALTER TABLE user_fun_cards ALTER COLUMN status DROP DEFAULT;
                ALTER TABLE user_fun_cards ALTER COLUMN status TYPE character varying(20) USING CASE status
                    WHEN 1 THEN 'ACTIVE'
                    WHEN 2 THEN 'CLOSED'
                    WHEN 3 THEN 'EXPIRED'
                    ELSE 'DRAFT'
                END;
                ALTER TABLE user_fun_cards ALTER COLUMN status SET DEFAULT 'DRAFT';
                """);

            migrationBuilder.AddCheckConstraint(
                name: "CK_user_fun_cards_status",
                table: "user_fun_cards",
                sql: "\"status\" IN ('DRAFT', 'ACTIVE', 'CLOSED', 'EXPIRED')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_user_checks_status",
                table: "user_checks",
                sql: "\"status\" IN ('CREATED', 'ACTIVE', 'CLOSED', 'EXPIRED')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_user_fun_cards_status",
                table: "user_fun_cards");

            migrationBuilder.DropCheckConstraint(
                name: "CK_user_checks_status",
                table: "user_checks");

            foreach (var table in new[] { "user_checks", "user_fun_cards" })
            {
                migrationBuilder.Sql(
                    $"""
                    ALTER TABLE {table} ALTER COLUMN status DROP DEFAULT;
                    ALTER TABLE {table} ALTER COLUMN status TYPE integer USING CASE status
                        WHEN 'ACTIVE' THEN 1
                        WHEN 'CLOSED' THEN 2
                        WHEN 'EXPIRED' THEN 3
                        ELSE 0
                    END;
                    ALTER TABLE {table} ALTER COLUMN status SET DEFAULT 0;
                    """);
            }
        }
    }
}
