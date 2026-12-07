using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Trading_Bot_Website.Migrations
{
    /// <inheritdoc />
    public partial class AddStrategyPauseState : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "PausedBy",
                table: "Strategies",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<byte[]>(
                name: "RowVersion",
                table: "Strategies",
                type: "BLOB",
                nullable: true);

            migrationBuilder.UpdateData(
                table: "Strategies",
                keyColumn: "Id",
                keyValue: 1,
                columns: new[] { "PausedBy", "RowVersion" },
                values: new object[] { 0, null });

            migrationBuilder.UpdateData(
                table: "Strategies",
                keyColumn: "Id",
                keyValue: 2,
                columns: new[] { "PausedBy", "RowVersion" },
                values: new object[] { 0, null });

            migrationBuilder.UpdateData(
                table: "Strategies",
                keyColumn: "Id",
                keyValue: 3,
                columns: new[] { "PausedBy", "RowVersion" },
                values: new object[] { 0, null });

            migrationBuilder.UpdateData(
                table: "Strategies",
                keyColumn: "Id",
                keyValue: 4,
                columns: new[] { "PausedBy", "RowVersion" },
                values: new object[] { 0, null });

            migrationBuilder.UpdateData(
                table: "Strategies",
                keyColumn: "Id",
                keyValue: 5,
                columns: new[] { "PausedBy", "RowVersion" },
                values: new object[] { 0, null });

            migrationBuilder.UpdateData(
                table: "Strategies",
                keyColumn: "Id",
                keyValue: 6,
                columns: new[] { "PausedBy", "RowVersion" },
                values: new object[] { 0, null });

            migrationBuilder.UpdateData(
                table: "Strategies",
                keyColumn: "Id",
                keyValue: 7,
                columns: new[] { "PausedBy", "RowVersion" },
                values: new object[] { 0, null });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "PausedBy",
                table: "Strategies");

            migrationBuilder.DropColumn(
                name: "RowVersion",
                table: "Strategies");
        }
    }
}
