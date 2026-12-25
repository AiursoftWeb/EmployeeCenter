using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Aiursoft.EmployeeCenter.Sqlite.Migrations
{
    /// <inheritdoc />
    public partial class StructuredContractPaymentTiming : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "PaymentTiming",
                table: "PurchaseContracts",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<bool>(
                name: "InvoiceRequirementConfirmed",
                table: "PurchaseContractPaymentMilestones",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<int>(
                name: "PaymentTiming",
                table: "PurchaseContractPaymentMilestones",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "PaymentTiming",
                table: "PurchaseContracts");

            migrationBuilder.DropColumn(
                name: "InvoiceRequirementConfirmed",
                table: "PurchaseContractPaymentMilestones");

            migrationBuilder.DropColumn(
                name: "PaymentTiming",
                table: "PurchaseContractPaymentMilestones");
        }
    }
}
