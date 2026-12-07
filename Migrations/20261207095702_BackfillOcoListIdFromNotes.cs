using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Trading_Bot_Website.Migrations
{
    /// <inheritdoc />
    public partial class BackfillOcoListIdFromNotes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                """
                UPDATE "Trades"
                SET "OcoListId" = trim(substr(
                    replace(
                        substr(
                            "Notes",
                            instr("Notes", 'OCO_CLIENT:') +
                                length('OCO_CLIENT:')),
                        '|',
                        ' '),
                    1,
                    instr(
                        replace(
                            substr(
                                "Notes",
                                instr("Notes", 'OCO_CLIENT:') +
                                    length('OCO_CLIENT:')),
                            '|',
                            ' ')
                            || ' ',
                        ' ') - 1))
                WHERE "OcoListId" IS NULL
                    AND "Notes" IS NOT NULL
                    AND instr("Notes", 'OCO_CLIENT:') > 0;

                UPDATE "Trades"
                SET "OcoListId" = trim(substr(
                    replace(
                        substr(
                            "Notes",
                            instr("Notes", 'OCO_REARM_PENDING:') +
                                length('OCO_REARM_PENDING:')),
                        '|',
                        ' '),
                    1,
                    instr(
                        replace(
                            substr(
                                "Notes",
                                instr("Notes", 'OCO_REARM_PENDING:') +
                                    length('OCO_REARM_PENDING:')),
                            '|',
                            ' ')
                            || ' ',
                        ' ') - 1))
                WHERE "OcoListId" IS NULL
                    AND "Notes" IS NOT NULL
                    AND instr("Notes", 'OCO_REARM_PENDING:') > 0;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {

        }
    }
}
