using System.Data;
using Aiursoft.EmployeeCenter.Entities;
using Aiursoft.EmployeeCenter.Services.Auditing;
using Aiursoft.EmployeeCenter.Services.Documents;
using Aiursoft.EmployeeCenter.Services.Invoices;
using Aiursoft.Scanner.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace Aiursoft.EmployeeCenter.Services.Expenses;

public class ExpenseItemEvidenceService(
    EmployeeCenterDbContext db,
    AttachmentService attachments,
    InvoiceDocumentService invoices,
    ExpenseEvidenceCleanupService evidenceCleanupService,
    AuditService audit) : IScopedDependency
{
    public const string InvalidEvidence = "Select a valid file already attached to this claim.";
    public const string InvalidExistingFormat = "Only current safe-format claim files can be linked to an expense item.";
    public const string InvalidUpload = "Select a supported file with a valid original name.";
    public const string InUse = "This claim file is still used by an expense item and cannot be removed.";
    public const string InvoiceAlreadyOwned = "An invoice can belong to exactly one expense item and is already associated with another item.";
    public const string EditableOnly = "Only the applicant can edit evidence on draft, returned, or withdrawn claims.";
    public const string RetryConflict = "Evidence changed concurrently. Retry the failed file or refresh the claim.";

    public async Task<ExpenseItemEvidenceLink> RegisterAsync(Guid claimId, long itemId, string path,
        string originalFileName, AttachmentCategory category, User actor, CancellationToken ct = default)
    {
        ExpenseEvidenceFilePolicy.ValidateNameAndCategory(originalFileName, category);
        if (!string.Equals(Path.GetExtension(path), Path.GetExtension(originalFileName), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(InvalidUpload);
        if (string.IsNullOrWhiteSpace(path) || !path.StartsWith($"business-attachments/{actor.Id}/", StringComparison.Ordinal) ||
            path.Contains('\\') || path.Split('/').Any(part => part is ".." or "."))
            throw new UnauthorizedAccessException();
        await using var transaction = db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct) : null;
        var (claim, item) = await EditableAsync(claimId, itemId, actor, ct);
        var attachment = await db.Attachments.SingleOrDefaultAsync(file => file.StorageArea == AttachmentStorageArea.Vault && file.StoragePath == path, ct);
        AttachmentLink claimLink;
        if (attachment != null)
        {
            // Registration retry is not a back door for redistribution, reclassification, or relinking removed evidence.
            if (attachment.UploadedById != actor.Id || attachment.OriginalFileName != originalFileName || !Valid(attachment))
                throw new UnauthorizedAccessException();
            ExpenseEvidenceFilePolicy.ValidateSize(attachment.Size);
            claimLink = await db.AttachmentLinks.SingleOrDefaultAsync(link => link.AttachmentId == attachment.Id &&
                link.OwnerType == AttachmentOwnerType.ExpenseClaim && link.OwnerId == claimId.ToString() &&
                link.Category == category && link.RemovedAt == null, ct) ?? throw new InvalidOperationException(InvalidEvidence);
            var existing = await db.ExpenseItemEvidenceLinks.SingleOrDefaultAsync(link => link.ExpenseItemId == itemId && link.AttachmentLinkId == claimLink.Id && link.RemovedAt == null, ct)
                ?? throw new InvalidOperationException(InvalidEvidence);
            if (transaction != null) await transaction.CommitAsync(ct);
            return existing;
        }
        await TouchAsync(claim, item, ct);
        attachment = await attachments.RegisterExistingAsync(path, AttachmentStorageArea.Vault, originalFileName, "application/octet-stream", actor, ct);
        ExpenseEvidenceFilePolicy.ValidateSize(attachment.Size);
        if (category == AttachmentCategory.Invoice)
        {
            var existingInvoice = await db.InvoiceDocuments
                .Include(document => document.PrimaryAttachment)
                .Include(document => document.ProcessingJob)
                .SingleOrDefaultAsync(document =>
                    document.ExpenseClaimId == claimId &&
                    document.ExpenseItemId == itemId &&
                    document.PrimaryAttachment!.DeletedAt == null &&
                    document.PrimaryAttachment.Links.Any(link =>
                        link.OwnerType == AttachmentOwnerType.ExpenseClaim &&
                        link.OwnerId == claimId.ToString() &&
                        link.Category == AttachmentCategory.Invoice &&
                        link.RemovedAt == null) &&
                    document.PrimaryAttachment.Sha256 == attachment.Sha256,
                    ct);
            if (existingInvoice != null)
            {
                db.Attachments.Remove(attachment);
                audit.Append("ExpenseClaim", claimId.ToString(), "DuplicateInvoiceUploadIgnored", actor, metadata: new
                {
                    ExpenseItemId = itemId,
                    DuplicateAttachmentId = attachment.Id,
                    ExistingInvoiceDocumentId = existingInvoice.Id,
                    attachment.Sha256
                });
                await db.SaveChangesAsync(ct);
                if (transaction != null) await transaction.CommitAsync(ct);
                return await ExistingEvidenceAsync(itemId, existingInvoice.PrimaryAttachmentId, ct);
            }
        }
        claimLink = await attachments.LinkAsync(attachment.Id, AttachmentOwnerType.ExpenseClaim, claimId.ToString(), category, actor, new AttachmentAccessContext(), ct);
        var result = await AssociateAsync(claim, item!, claimLink, actor, ct);
        if (transaction != null) await transaction.CommitAsync(ct);
        return result;
    }

    public async Task<IReadOnlyList<ExpenseItemEvidenceLink>> LinkExistingAsync(Guid claimId, long itemId,
        IReadOnlyList<long> claimLinkIds, bool useAsInvoice, User actor, CancellationToken ct = default)
    {
        if (claimLinkIds.Count is < 1 or > 100) throw new InvalidOperationException(InvalidEvidence);
        await using var transaction = db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct) : null;
        var (claim, item) = await EditableAsync(claimId, itemId, actor, ct);
        var ids = claimLinkIds.Distinct().ToArray();
        var links = await db.AttachmentLinks.Include(link => link.Attachment).Where(link => ids.Contains(link.Id) &&
            link.OwnerType == AttachmentOwnerType.ExpenseClaim && link.OwnerId == claimId.ToString() && link.RemovedAt == null).ToListAsync(ct);
        if (links.Count != ids.Length || links.Any(link => link.Attachment == null || !Valid(link.Attachment) ||
                !Enum.IsDefined(link.Category) || (useAsInvoice && link.Category is not (AttachmentCategory.General or AttachmentCategory.Invoice)) ||
                (!useAsInvoice && link.Category == AttachmentCategory.Invoice)))
            throw new InvalidOperationException(InvalidEvidence);
        // Historical Office/ZIP evidence remains readable in audit views, but cannot be newly associated or promoted.
        if (links.Any(link => !ExpenseEvidenceFilePolicy.IsAllowedFileName(link.Attachment!.OriginalFileName, link.Category)))
            throw new InvalidOperationException(InvalidExistingFormat);
        foreach (var link in links)
            ExpenseEvidenceFilePolicy.ValidateSize(link.Attachment!.Size);
        await TouchAsync(claim, item, ct);
        var results = new List<ExpenseItemEvidenceLink>();
        foreach (var source in links)
        {
            var link = useAsInvoice && source.Category == AttachmentCategory.General
                ? await attachments.LinkAsync(source.AttachmentId, AttachmentOwnerType.ExpenseClaim, claimId.ToString(), AttachmentCategory.Invoice, actor, new AttachmentAccessContext(), ct)
                : source;
            results.Add(await AssociateAsync(claim, item!, link, actor, ct));
        }
        if (transaction != null) await transaction.CommitAsync(ct);
        return results;
    }

    public async Task UnlinkAsync(Guid claimId, long itemId, long claimLinkId, User actor, CancellationToken ct = default)
    {
        await using var transaction = db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct) : null;
        var (claim, item) = await EditableAsync(claimId, itemId, actor, ct);
        await TouchAsync(claim, item, ct);
        var link = await SameClaimLinkAsync(claimId, claimLinkId, ct);
        var evidence = await db.ExpenseItemEvidenceLinks.SingleOrDefaultAsync(value => value.AttachmentLinkId == claimLinkId && value.ExpenseItemId == itemId, ct);
        if (evidence is { RemovedAt: null })
        {
            evidence.RemovedAt = DateTime.UtcNow;
            var preservedClaimLinkIds = link.Category == AttachmentCategory.Invoice
                ? await db.AttachmentLinks.AsNoTracking()
                    .Where(value => value.AttachmentId == link.AttachmentId &&
                                    value.OwnerType == AttachmentOwnerType.ExpenseClaim &&
                                    value.OwnerId == claimId.ToString() &&
                                    value.Category == AttachmentCategory.General &&
                                    value.RemovedAt == null)
                    .Select(value => value.Id)
                    .ToListAsync(ct)
                : [];
            await evidenceCleanupService.RemoveExclusiveClaimEvidenceAsync(
                claimId, [link.AttachmentId], [itemId], preservedClaimLinkIds, actor, ct);
            audit.Append("ExpenseClaim", claimId.ToString(), "ItemEvidenceUnlinked", actor, metadata: new { ExpenseItemId = itemId, AttachmentLinkId = claimLinkId });
            await db.SaveChangesAsync(ct);
        }
        if (transaction != null) await transaction.CommitAsync(ct);
    }

    public async Task RemoveCommonAsync(Guid claimId, long claimLinkId, User actor, CancellationToken ct = default)
    {
        await using var transaction = db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct) : null;
        var (claim, _) = await EditableAsync(claimId, null, actor, ct);
        await TouchAsync(claim, null, ct);
        var link = await SameClaimLinkAsync(claimId, claimLinkId, ct);
        if (await db.ExpenseItemEvidenceLinks.AnyAsync(value => value.AttachmentLink!.AttachmentId == link.AttachmentId && value.RemovedAt == null && !value.ExpenseItem!.IsDeleted, ct) ||
            await db.InvoiceAllocations.AnyAsync(value =>
                value.Status == InvoiceAllocationStatus.Active && value.InvoiceDocument!.PrimaryAttachmentId == link.AttachmentId, ct))
            throw new InvalidOperationException(InUse);
        link.RemovedAt = DateTime.UtcNow;
        audit.Append("ExpenseClaim", claimId.ToString(), "CommonEvidenceRemoved", actor, metadata: new { AttachmentLinkId = claimLinkId, link.AttachmentId, link.Category });
        await db.SaveChangesAsync(ct);
        claim.InvoiceComplianceStatus = (await ExpenseInvoiceCompliance.EvaluateAsync(db, claimId, ct)).Status;
        await db.SaveChangesAsync(ct);
        if (transaction != null) await transaction.CommitAsync(ct);
    }

    private async Task<ExpenseItemEvidenceLink> AssociateAsync(ExpenseClaim claim, ExpenseItem item, AttachmentLink link, User actor, CancellationToken ct)
    {
        if (link.Category == AttachmentCategory.Invoice)
        {
            var ownedByAnotherItem = await db.InvoiceDocuments.AnyAsync(document =>
                document.PrimaryAttachmentId == link.AttachmentId && document.ExpenseClaimId == claim.Id &&
                document.ExpenseItemId.HasValue && document.ExpenseItemId != item.Id, ct);
            if (ownedByAnotherItem) throw new InvalidOperationException(InvoiceAlreadyOwned);
            await invoices.CreateForExpenseAttachmentAsync(claim.Id, item.Id, link.AttachmentId, actor, ct);
        }
        var evidence = await db.ExpenseItemEvidenceLinks.SingleOrDefaultAsync(value => value.ExpenseItemId == item.Id && value.AttachmentLinkId == link.Id, ct);
        if (evidence == null)
        {
            evidence = new ExpenseItemEvidenceLink { ExpenseItemId = item.Id, AttachmentLinkId = link.Id, CreatedById = actor.Id };
            db.ExpenseItemEvidenceLinks.Add(evidence);
        }
        else if (evidence.RemovedAt == null) return evidence;
        else evidence.RemovedAt = null;
        audit.Append("ExpenseClaim", claim.Id.ToString(), "ItemEvidenceLinked", actor, metadata: new { ExpenseItemId = item.Id, AttachmentLinkId = link.Id, link.Category });
        await db.SaveChangesAsync(ct);
        return evidence;
    }

    private async Task<ExpenseItemEvidenceLink> ExistingEvidenceAsync(long itemId, Guid attachmentId, CancellationToken ct) =>
        await db.ExpenseItemEvidenceLinks
            .Include(link => link.AttachmentLink)
            .SingleAsync(link =>
                link.ExpenseItemId == itemId &&
                link.RemovedAt == null &&
                link.AttachmentLink!.AttachmentId == attachmentId,
                ct);

    private async Task<(ExpenseClaim Claim, ExpenseItem? Item)> EditableAsync(Guid claimId, long? itemId, User actor, CancellationToken ct)
    {
        var claim = await db.ExpenseClaims.SingleOrDefaultAsync(value => value.Id == claimId && value.SubmitterId == actor.Id, ct) ?? throw new KeyNotFoundException();
        if (claim.BusinessStatus is not (ExpenseClaimBusinessStatus.Draft or ExpenseClaimBusinessStatus.Returned or ExpenseClaimBusinessStatus.Withdrawn)) throw new InvalidOperationException(EditableOnly);
        var item = itemId.HasValue ? await db.ExpenseItems.SingleOrDefaultAsync(value => value.Id == itemId && value.ExpenseClaimId == claimId && !value.IsDeleted, ct) ?? throw new KeyNotFoundException() : null;
        return (claim, item);
    }

    private async Task TouchAsync(ExpenseClaim claim, ExpenseItem? item, CancellationToken ct)
    {
        claim.UpdateTime = DateTime.UtcNow;
        if (item != null) item.UpdateTime = DateTime.UtcNow;
        // Persist versioned roots before touching edges, serializing against submit/delete/allocate.
        await db.SaveChangesAsync(ct);
    }

    private async Task<AttachmentLink> SameClaimLinkAsync(Guid claimId, long claimLinkId, CancellationToken ct) =>
        await db.AttachmentLinks.SingleOrDefaultAsync(link => link.Id == claimLinkId && link.OwnerType == AttachmentOwnerType.ExpenseClaim &&
            link.OwnerId == claimId.ToString() && link.RemovedAt == null, ct) ?? throw new KeyNotFoundException();

    private static bool Valid(Attachment file) => file.DeletedAt == null && file.StorageArea == AttachmentStorageArea.Vault && file.ScanStatus != AttachmentScanStatus.Rejected;
}
