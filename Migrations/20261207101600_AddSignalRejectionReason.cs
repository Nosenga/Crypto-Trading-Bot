using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Infrastructure;
using TradingBot.Data;

#nullable disable

namespace Trading_Bot_Website.Migrations
{
    [DbContext(typeof(AppDbContext))]
    [Migration("20261207101600_AddSignalRejectionReason")]
    public partial class AddSignalRejectionReason : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder) =>
            migrationBuilder.AddColumn<string>(
                name: "RejectionReason",
                table: "Signals",
                type: "TEXT",
                maxLength: 200,
                nullable: true);

        protected override void Down(MigrationBuilder migrationBuilder) =>
            migrationBuilder.DropColumn(name: "RejectionReason", table: "Signals");
    }
}
