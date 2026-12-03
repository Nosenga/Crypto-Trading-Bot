using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Trading_Bot_Website.Migrations
{
    /// <inheritdoc />
    public partial class AddOcoListIdToTrade : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "OcoListId",
                table: "Trades",
                type: "TEXT",
                nullable: true);

            migrationBuilder.Sql(
                """
                UPDATE "Trades"
                SET "OcoListId" = trim(substr(
                    "Notes",
                    instr("Notes", 'OCO_CLIENT:') + 11,
                    instr(
                        substr("Notes", instr("Notes", 'OCO_CLIENT:') + 11) || ' ',
                        ' ') - 1))
                WHERE "Notes" LIKE '%OCO_CLIENT:%';

                UPDATE "Trades"
                SET "OcoListId" = trim(substr(
                    trim(substr("Notes", instr("Notes", 'OCO:') + 4)),
                    1,
                    instr(
                        trim(substr("Notes", instr("Notes", 'OCO:') + 4)) || ' ',
                        ' ') - 1))
                WHERE "OcoListId" IS NULL
                    AND "Notes" LIKE '%OCO:%';
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "OcoListId",
                table: "Trades");
        }
    }
}
