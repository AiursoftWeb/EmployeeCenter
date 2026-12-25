using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Aiursoft.EmployeeCenter.Sqlite.Migrations
{
    /// <inheritdoc />
    public partial class AddProjectFinanceDashboardIndexes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_SalesInvoices_SalesContractId",
                table: "SalesInvoices");

            migrationBuilder.DropIndex(
                name: "IX_PaymentAllocations_CostObjectId",
                table: "PaymentAllocations");

            migrationBuilder.CreateIndex(
                name: "IX_SalesInvoices_SalesContractId_Status",
                table: "SalesInvoices",
                columns: new[] { "SalesContractId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_PaymentAllocations_CostObjectId_PaymentId",
                table: "PaymentAllocations",
                columns: new[] { "CostObjectId", "PaymentId" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_SalesInvoices_SalesContractId_Status",
                table: "SalesInvoices");

            migrationBuilder.DropIndex(
                name: "IX_PaymentAllocations_CostObjectId_PaymentId",
                table: "PaymentAllocations");

            migrationBuilder.CreateIndex(
                name: "IX_SalesInvoices_SalesContractId",
                table: "SalesInvoices",
                column: "SalesContractId");

            migrationBuilder.CreateIndex(
                name: "IX_PaymentAllocations_CostObjectId",
                table: "PaymentAllocations",
                column: "CostObjectId");
        }
    }
}
