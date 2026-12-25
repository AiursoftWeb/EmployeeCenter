using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Aiursoft.EmployeeCenter.Sqlite.Migrations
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
                type: "INTEGER",
                nullable: true);

            // Only an unambiguous same-claim historical allocation becomes the new direct ownership link.
            // Multi-item and unallocated documents remain null as readable audit history.
            migrationBuilder.Sql("""
                UPDATE InvoiceDocuments
                SET ExpenseItemId = (
                    SELECT MIN(allocation.ExpenseItemId)
                    FROM InvoiceAllocations AS allocation
                    INNER JOIN ExpenseItems AS item ON item.Id = allocation.ExpenseItemId
                    WHERE allocation.InvoiceDocumentId = InvoiceDocuments.Id
                      AND item.ExpenseClaimId = InvoiceDocuments.ExpenseClaimId
                    GROUP BY allocation.InvoiceDocumentId
                    HAVING COUNT(DISTINCT allocation.ExpenseItemId) = 1
                )
                WHERE (SELECT COUNT(DISTINCT allocation.ExpenseItemId)
                       FROM InvoiceAllocations AS allocation
                       WHERE allocation.InvoiceDocumentId = InvoiceDocuments.Id) = 1
                  AND (SELECT COUNT(*)
                       FROM InvoiceAllocations AS allocation
                       INNER JOIN ExpenseItems AS item ON item.Id = allocation.ExpenseItemId
                       WHERE allocation.InvoiceDocumentId = InvoiceDocuments.Id
                         AND item.ExpenseClaimId = InvoiceDocuments.ExpenseClaimId) = 1;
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
