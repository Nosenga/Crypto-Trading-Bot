using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Infrastructure;
using TradingBot.Data;

#nullable disable

namespace Trading_Bot_Website.Migrations
{
    [DbContext(typeof(AppDbContext))]
    [Migration("20261207101500_AddSignalTypeToDeduplicationIndex")]
    public partial class AddSignalTypeToDeduplicationIndex : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Signals_Symbol_Source_CandleTimestamp",
                table: "Signals");

            migrationBuilder.CreateIndex(
                name: "IX_Signals_Symbol_Source_Type_CandleTimestamp",
                table: "Signals",
                columns: new[] { "Symbol", "Source", "Type", "CandleTimestamp" },
                unique: true);
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Signals_Symbol_Source_Type_CandleTimestamp",
                table: "Signals");

            migrationBuilder.CreateIndex(
                name: "IX_Signals_Symbol_Source_CandleTimestamp",
                table: "Signals",
                columns: new[] { "Symbol", "Source", "CandleTimestamp" },
                unique: true);
        }
    }
}
