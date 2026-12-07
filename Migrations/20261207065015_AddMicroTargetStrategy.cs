using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Trading_Bot_Website.Migrations
{
    /// <inheritdoc />
    public partial class AddMicroTargetStrategy : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.InsertData(
                table: "Strategies",
                columns: new[] { "Id", "CreatedAt", "Description", "LastExecutedAt", "LosingTrades", "MaxDrawdown", "MaxPositionSize", "Name", "Parameters", "RiskPerTradePercent", "Status", "StopLossPercent", "Symbol", "TakeProfitPercent", "TotalProfitLoss", "TotalTrades", "Type", "WinningTrades" },
                values: new object[] { 7, new DateTime(2026, 12, 7, 0, 0, 0, 0, DateTimeKind.Utc), "Scalps shallow 15-minute RSI dips during a bullish hourly trend", null, 0, 0m, 10000m, "Micro-Target Scalper", "{}", 1m, 0, 2m, "BTCUSDT", 0.5m, 0m, 0, 11, 0 });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DeleteData(
                table: "Strategies",
                keyColumn: "Id",
                keyValue: 7);
        }
    }
}
