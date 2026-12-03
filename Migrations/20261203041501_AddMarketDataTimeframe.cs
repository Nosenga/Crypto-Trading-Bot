using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Trading_Bot_Website.Migrations
{
    /// <inheritdoc />
    public partial class AddMarketDataTimeframe : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_MarketData_Symbol_Timestamp",
                table: "MarketData");

            migrationBuilder.AddColumn<string>(
                name: "Timeframe",
                table: "MarketData",
                type: "TEXT",
                maxLength: 10,
                nullable: false,
                defaultValue: "1m");

            migrationBuilder.CreateIndex(
                name: "IX_MarketData_Symbol_Timeframe_Timestamp",
                table: "MarketData",
                columns: new[] { "Symbol", "Timeframe", "Timestamp" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_MarketData_Symbol_Timeframe_Timestamp",
                table: "MarketData");

            migrationBuilder.DropColumn(
                name: "Timeframe",
                table: "MarketData");

            migrationBuilder.CreateIndex(
                name: "IX_MarketData_Symbol_Timestamp",
                table: "MarketData",
                columns: new[] { "Symbol", "Timestamp" },
                unique: true);
        }
    }
}
