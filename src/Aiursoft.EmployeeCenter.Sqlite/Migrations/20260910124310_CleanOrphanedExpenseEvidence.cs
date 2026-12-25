using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Aiursoft.EmployeeCenter.Sqlite.Migrations
{
    /// <inheritdoc />
    public partial class CleanOrphanedExpenseEvidence : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                UPDATE AttachmentLinks
                SET RemovedAt = CURRENT_TIMESTAMP
                WHERE OwnerType = 3
                  AND RemovedAt IS NULL
                  AND (
                      EXISTS (
                          SELECT 1
                          FROM ExpenseItemEvidenceLinks AS evidence
                          INNER JOIN ExpenseItems AS item ON item.Id = evidence.ExpenseItemId
                          WHERE evidence.AttachmentLinkId = AttachmentLinks.Id
                            AND item.IsDeleted = 1
                      )
                      OR NOT EXISTS (
                          SELECT 1
                          FROM ExpenseItems AS item
                          WHERE LOWER(item.ExpenseClaimId) = LOWER(AttachmentLinks.OwnerId)
                            AND item.IsDeleted = 0
                      )
                  )
                  AND NOT EXISTS (
                      SELECT 1
                      FROM ExpenseItemEvidenceLinks AS evidence
                      INNER JOIN ExpenseItems AS item ON item.Id = evidence.ExpenseItemId
                      WHERE evidence.AttachmentLinkId = AttachmentLinks.Id
                        AND evidence.RemovedAt IS NULL
                        AND item.IsDeleted = 0
                  )
                  AND NOT EXISTS (
                      SELECT 1
                      FROM InvoiceAllocations AS allocation
                      INNER JOIN InvoiceDocuments AS document ON document.Id = allocation.InvoiceDocumentId
                      INNER JOIN ExpenseItems AS item ON item.Id = allocation.ExpenseItemId
                      WHERE document.PrimaryAttachmentId = AttachmentLinks.AttachmentId
                        AND allocation.Status = 0
                        AND item.IsDeleted = 0
                  );
                """);

            migrationBuilder.Sql("""
                UPDATE Attachments
                SET DeletedAt = CURRENT_TIMESTAMP
                WHERE DeletedAt IS NULL
                  AND EXISTS (
                      SELECT 1
                      FROM AttachmentLinks AS link
                      WHERE link.AttachmentId = Attachments.Id
                        AND link.OwnerType = 3
                        AND link.RemovedAt IS NOT NULL
                  )
                  AND NOT EXISTS (
                      SELECT 1
                      FROM AttachmentLinks AS link
                      WHERE link.AttachmentId = Attachments.Id
                        AND link.RemovedAt IS NULL
                  );
                """);

            migrationBuilder.Sql("""
                UPDATE DocumentProcessingJobs
                SET Status = 5,
                    LastError = 'AttachmentRemoved',
                    CompletedAt = CURRENT_TIMESTAMP
                WHERE Status IN (0, 2)
                  AND EXISTS (
                      SELECT 1
                      FROM InvoiceDocuments AS document
                      INNER JOIN Attachments AS attachment ON attachment.Id = document.PrimaryAttachmentId
                      WHERE document.Id = DocumentProcessingJobs.InvoiceDocumentId
                        AND attachment.DeletedAt IS NOT NULL
                  );
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {

        }
    }
}
