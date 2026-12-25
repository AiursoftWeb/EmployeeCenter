using Aiursoft.EmployeeCenter.Entities;
using Microsoft.EntityFrameworkCore;

namespace Aiursoft.EmployeeCenter.Services.Invoices;

public static class InvoiceReusePolicy
{
    public static bool BlocksReuse(InvoiceDocument source, Guid targetClaimId, long targetItemId)
    {
        if (source.ExpenseClaimId == targetClaimId)
        {
            // Pre-policy documents with no direct owner are audit-only and cannot reserve a later expense item.
            if (!source.ExpenseItemId.HasValue || source.ExpenseItemId == targetItemId || source.ExpenseItem?.IsDeleted == true)
                return false;
            return source.PrimaryAttachment?.DeletedAt == null && source.PrimaryAttachment?.Links.Any(link =>
                link.OwnerType == AttachmentOwnerType.ExpenseClaim &&
                link.OwnerId == targetClaimId.ToString() &&
                link.Category == AttachmentCategory.Invoice &&
                link.RemovedAt == null) == true;
        }

        // A returned/withdrawn claim is not a reimbursement consumption; its immutable document stays auditable
        // but cannot reserve the invoice for a later application.
        return source.ExpenseClaim?.BusinessStatus is not (
            ExpenseClaimBusinessStatus.Returned or ExpenseClaimBusinessStatus.Withdrawn);
    }

    public static Task<IReadOnlyList<InvoiceDocument>> FindBlockingFileDuplicatesAsync(
        EmployeeCenterDbContext dbContext,
        string fileSha256,
        Guid targetClaimId,
        long targetItemId,
        Guid? excludedDocumentId = null,
        CancellationToken cancellationToken = default) =>
        FindBlockingDocumentsAsync(
            dbContext,
            dbContext.InvoiceDocuments.Where(document => document.FileSha256 == fileSha256),
            targetClaimId,
            targetItemId,
            excludedDocumentId,
            cancellationToken);

    public static Task<IReadOnlyList<InvoiceDocument>> FindBlockingIdentityDuplicatesAsync(
        EmployeeCenterDbContext dbContext,
        string identityFingerprint,
        Guid targetClaimId,
        long targetItemId,
        Guid? excludedDocumentId = null,
        CancellationToken cancellationToken = default) =>
        FindBlockingDocumentsAsync(
            dbContext,
            dbContext.InvoiceDocuments.Where(document => document.IdentityFingerprint == identityFingerprint),
            targetClaimId,
            targetItemId,
            excludedDocumentId,
            cancellationToken);

    private static async Task<IReadOnlyList<InvoiceDocument>> FindBlockingDocumentsAsync(
        EmployeeCenterDbContext dbContext,
        IQueryable<InvoiceDocument> query,
        Guid targetClaimId,
        long targetItemId,
        Guid? excludedDocumentId,
        CancellationToken cancellationToken)
    {
        var candidates = await query
            .Include(document => document.ExpenseClaim)
            .Include(document => document.ExpenseItem)
            .Include(document => document.PrimaryAttachment)!.ThenInclude(attachment => attachment!.Links)
            .Where(document => !excludedDocumentId.HasValue || document.Id != excludedDocumentId.Value)
            .ToListAsync(cancellationToken);
        return candidates.Where(document => BlocksReuse(document, targetClaimId, targetItemId)).ToArray();
    }
}
