using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Aiursoft.EmployeeCenter.MySql.Migrations
{
    /// <inheritdoc />
    public partial class ProcurementDutyWorkflow : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "CashierOwnerId",
                table: "SupplierPrepayments",
                type: "varchar(255)",
                maxLength: 255,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<string>(
                name: "AccountsPayableOwnerId",
                table: "PurchaseContracts",
                type: "varchar(255)",
                maxLength: 255,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<int>(
                name: "DutyStage",
                table: "PurchaseContracts",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "FinanceReviewedById",
                table: "PurchaseContracts",
                type: "varchar(255)",
                maxLength: 255,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<string>(
                name: "ProcurementReviewedById",
                table: "PurchaseContracts",
                type: "varchar(255)",
                maxLength: 255,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<bool>(
                name: "UsesDutyWorkflow",
                table: "PurchaseContracts",
                type: "tinyint(1)",
                nullable: false,
                defaultValue: false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "CashierOwnerId",
                table: "SupplierPrepayments");

            migrationBuilder.DropColumn(
                name: "AccountsPayableOwnerId",
                table: "PurchaseContracts");

            migrationBuilder.DropColumn(
                name: "DutyStage",
                table: "PurchaseContracts");

            migrationBuilder.DropColumn(
                name: "FinanceReviewedById",
                table: "PurchaseContracts");

            migrationBuilder.DropColumn(
                name: "ProcurementReviewedById",
                table: "PurchaseContracts");

            migrationBuilder.DropColumn(
                name: "UsesDutyWorkflow",
                table: "PurchaseContracts");
        }
    }
}
