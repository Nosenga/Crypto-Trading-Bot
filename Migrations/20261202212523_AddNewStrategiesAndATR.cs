using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace Trading_Bot_Website.Migrations
{
    /// <inheritdoc />
    public partial class AddNewStrategiesAndATR : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "ATR",
                table: "MarketData",
                type: "decimal(18,8)",
                nullable: true);

            migrationBuilder.InsertData(
                table: "Strategies",
                columns: new[] { "Id", "CreatedAt", "Description", "LastExecutedAt", "LosingTrades", "MaxDrawdown", "MaxPositionSize", "Name", "Parameters", "RiskPerTradePercent", "Status", "StopLossPercent", "Symbol", "TakeProfitPercent", "TotalProfitLoss", "TotalTrades", "Type", "WinningTrades" },
                values: new object[,]
                {
                    { 4, new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Utc), "Mean reversion using Bollinger Band extremes", null, 0, 0m, 10000m, "Bollinger Reversion", "{}", 1m, 0, 2m, "BTCUSDT", 4m, 0m, 0, 8, 0 },
                    { 5, new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Utc), "Combined MACD and RSI confirmation", null, 0, 0m, 10000m, "Confluence Swing", "{}", 1m, 0, 2.5m, "ETHUSDT", 5m, 0m, 0, 9, 0 },
                    { 6, new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Utc), "Breakout confirmed by increased trading volume", null, 0, 0m, 10000m, "Volume Breakout", "{}", 1m, 0, 3m, "BTCUSDT", 6m, 0m, 0, 10, 0 }
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DeleteData(
                table: "Strategies",
                keyColumn: "Id",
                keyValue: 4);

            migrationBuilder.DeleteData(
                table: "Strategies",
                keyColumn: "Id",
                keyValue: 5);

            migrationBuilder.DeleteData(
                table: "Strategies",
                keyColumn: "Id",
                keyValue: 6);

            migrationBuilder.DropColumn(
                name: "ATR",
                table: "MarketData");
        }
    }
}
