using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Yakku.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AskBackMessageLength500 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_ask_back_messages_content_length",
                table: "ask_back_messages");

            // NOT VALID: messages already saved with up to 2000 characters are kept; the 500 limit is enforced on
            // every new row. The column stays varchar(2000) so nothing has to be shrunk.
            migrationBuilder.Sql("""
                ALTER TABLE ask_back_messages
                ADD CONSTRAINT "CK_ask_back_messages_content_length"
                CHECK (char_length("content") BETWEEN 1 AND 500) NOT VALID;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_ask_back_messages_content_length",
                table: "ask_back_messages");

            migrationBuilder.AddCheckConstraint(
                name: "CK_ask_back_messages_content_length",
                table: "ask_back_messages",
                sql: "char_length(\"content\") BETWEEN 1 AND 2000");
        }
    }
}
