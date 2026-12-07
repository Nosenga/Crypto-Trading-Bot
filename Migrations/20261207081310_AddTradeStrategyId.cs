using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Trading_Bot_Website.Migrations
{
    /// <inheritdoc />
    public partial class AddTradeStrategyId : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "StrategyId",
                table: "Trades",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.Sql(
                """
                UPDATE "Trades"
                SET "StrategyId" = (
                    SELECT "Strategies"."Id"
                    FROM "Strategies"
                    WHERE "Strategies"."Name" = "Trades"."Strategy"
                    ORDER BY "Strategies"."Id"
                    LIMIT 1)
                WHERE "Trades"."Strategy" IS NOT NULL
                    AND (
                        SELECT COUNT(*)
                        FROM "Strategies"
                        WHERE "Strategies"."Name" = "Trades"."Strategy") = 1
                    AND EXISTS (
                        SELECT 1
                        FROM "Strategies"
                        WHERE "Strategies"."Name" = "Trades"."Strategy");
                """);

            migrationBuilder.CreateIndex(
                name: "IX_Trades_StrategyId",
                table: "Trades",
                column: "StrategyId");

            migrationBuilder.AddForeignKey(
                name: "FK_Trades_Strategies_StrategyId",
                table: "Trades",
                column: "StrategyId",
                principalTable: "Strategies",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Trades_Strategies_StrategyId",
                table: "Trades");

            migrationBuilder.DropIndex(
                name: "IX_Trades_StrategyId",
                table: "Trades");

            migrationBuilder.DropColumn(
                name: "StrategyId",
                table: "Trades");
        }
    }
}
