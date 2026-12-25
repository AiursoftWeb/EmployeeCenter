using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Aiursoft.EmployeeCenter.MySql.Migrations
{
    /// <inheritdoc />
    public partial class CleanOrphanedExpenseEvidence : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                UPDATE AttachmentLinks AS link
                SET link.RemovedAt = UTC_TIMESTAMP(6)
                WHERE link.OwnerType = 3
                  AND link.RemovedAt IS NULL
                  AND (
                      EXISTS (
                          SELECT 1
                          FROM ExpenseItemEvidenceLinks AS evidence
                          INNER JOIN ExpenseItems AS item ON item.Id = evidence.ExpenseItemId
                          WHERE evidence.AttachmentLinkId = link.Id
                            AND item.IsDeleted = 1
                      )
                      OR NOT EXISTS (
                          SELECT 1
                          FROM ExpenseItems AS item
                          WHERE LOWER(item.ExpenseClaimId) = LOWER(link.OwnerId)
                            AND item.IsDeleted = 0
                      )
                  )
                  AND NOT EXISTS (
                      SELECT 1
                      FROM ExpenseItemEvidenceLinks AS evidence
                      INNER JOIN ExpenseItems AS item ON item.Id = evidence.ExpenseItemId
                      WHERE evidence.AttachmentLinkId = link.Id
                        AND evidence.RemovedAt IS NULL
                        AND item.IsDeleted = 0
                  )
                  AND NOT EXISTS (
                      SELECT 1
                      FROM InvoiceAllocations AS allocation
                      INNER JOIN InvoiceDocuments AS document ON document.Id = allocation.InvoiceDocumentId
                      INNER JOIN ExpenseItems AS item ON item.Id = allocation.ExpenseItemId
                      WHERE document.PrimaryAttachmentId = link.AttachmentId
                        AND allocation.Status = 0
                        AND item.IsDeleted = 0
                  );
                """);

            migrationBuilder.Sql("""
                UPDATE Attachments AS attachment
                SET attachment.DeletedAt = UTC_TIMESTAMP(6)
                WHERE attachment.DeletedAt IS NULL
                  AND EXISTS (
                      SELECT 1
                      FROM AttachmentLinks AS link
                      WHERE link.AttachmentId = attachment.Id
                        AND link.OwnerType = 3
                        AND link.RemovedAt IS NOT NULL
                  )
                  AND NOT EXISTS (
                      SELECT 1
                      FROM AttachmentLinks AS link
                      WHERE link.AttachmentId = attachment.Id
                        AND link.RemovedAt IS NULL
                  );
                """);

            migrationBuilder.Sql("""
                UPDATE DocumentProcessingJobs AS job
                INNER JOIN InvoiceDocuments AS document ON document.Id = job.InvoiceDocumentId
                INNER JOIN Attachments AS attachment ON attachment.Id = document.PrimaryAttachmentId
                SET job.Status = 5,
                    job.LastError = 'AttachmentRemoved',
                    job.CompletedAt = UTC_TIMESTAMP(6)
                WHERE job.Status IN (0, 2)
                  AND attachment.DeletedAt IS NOT NULL;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
        }
    }
}
