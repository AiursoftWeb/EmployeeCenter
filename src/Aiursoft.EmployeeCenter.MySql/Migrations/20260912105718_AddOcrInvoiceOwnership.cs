using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Aiursoft.EmployeeCenter.MySql.Migrations
{
    /// <inheritdoc />
    public partial class AddOcrInvoiceOwnership : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "ExpenseItemId",
                table: "InvoiceDocuments",
                type: "bigint",
                nullable: true);

            // Only an unambiguous same-claim historical allocation becomes the new direct ownership link.
            // Multi-item and unallocated documents remain null as readable audit history.
            migrationBuilder.Sql("""
                UPDATE InvoiceDocuments AS document
                INNER JOIN (
                    SELECT allocation.InvoiceDocumentId, MIN(allocation.ExpenseItemId) AS ExpenseItemId
                    FROM InvoiceAllocations AS allocation
                    INNER JOIN ExpenseItems AS item ON item.Id = allocation.ExpenseItemId
                    INNER JOIN InvoiceDocuments AS source ON source.Id = allocation.InvoiceDocumentId
                    GROUP BY allocation.InvoiceDocumentId
                    HAVING COUNT(DISTINCT allocation.ExpenseItemId) = 1
                       AND MAX(CASE WHEN item.ExpenseClaimId = source.ExpenseClaimId THEN 1 ELSE 0 END) = 1
                ) AS owner ON owner.InvoiceDocumentId = document.Id
                SET document.ExpenseItemId = owner.ExpenseItemId;
                """);

            migrationBuilder.CreateIndex(
                name: "IX_InvoiceDocuments_ExpenseItemId",
                table: "InvoiceDocuments",
                column: "ExpenseItemId");

            migrationBuilder.AddForeignKey(
                name: "FK_InvoiceDocuments_ExpenseItems_ExpenseItemId",
                table: "InvoiceDocuments",
                column: "ExpenseItemId",
                principalTable: "ExpenseItems",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_InvoiceDocuments_ExpenseItems_ExpenseItemId",
                table: "InvoiceDocuments");

            migrationBuilder.DropIndex(
                name: "IX_InvoiceDocuments_ExpenseItemId",
                table: "InvoiceDocuments");

            migrationBuilder.DropColumn(
                name: "ExpenseItemId",
                table: "InvoiceDocuments");
        }
    }
}
