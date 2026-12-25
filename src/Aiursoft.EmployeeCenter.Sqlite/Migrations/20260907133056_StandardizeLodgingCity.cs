using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Aiursoft.EmployeeCenter.Sqlite.Migrations
{
    /// <inheritdoc />
    public partial class StandardizeLodgingCity : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "CityCode",
                table: "ExpenseLodgingDetails",
                type: "TEXT",
                maxLength: 6,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "CityNeedsNormalization",
                table: "ExpenseLodgingDetails",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "CityProvince",
                table: "ExpenseLodgingDetails",
                type: "TEXT",
                maxLength: 100,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "CityCode",
                table: "ExpenseLodgingDetails");

            migrationBuilder.DropColumn(
                name: "CityNeedsNormalization",
                table: "ExpenseLodgingDetails");

            migrationBuilder.DropColumn(
                name: "CityProvince",
                table: "ExpenseLodgingDetails");
        }
    }
}
