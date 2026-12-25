using Aiursoft.EmployeeCenter.Entities;
using Aiursoft.EmployeeCenter.Services.Auditing;
using Aiursoft.EmployeeCenter.Services.Messaging;
using Aiursoft.Scanner.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace Aiursoft.EmployeeCenter.Services.Expenses;

public class ExpenseEvidenceCleanupService(
    EmployeeCenterDbContext dbContext,
    AuditService auditService,
    OutboxService outboxService) : IScopedDependency
{
    public Task RemoveExclusiveClaimEvidenceAsync(
        Guid claimId,
        IEnumerable<Guid> attachmentIds,
        IEnumerable<long> removedItemIds,
        User actor,
        CancellationToken cancellationToken = default) =>
        RemoveExclusiveClaimEvidenceAsync(claimId, attachmentIds, removedItemIds, [], actor, cancellationToken);

    public async Task RemoveExclusiveClaimEvidenceAsync(
        Guid claimId,
        IEnumerable<Guid> attachmentIds,
        IEnumerable<long> removedItemIds,
        IEnumerable<long> preservedClaimLinkIds,
        User actor,
        CancellationToken cancellationToken = default)
    {
        var candidateIds = attachmentIds.Distinct().ToArray();
        if (candidateIds.Length == 0) return;
        var excludedItems = removedItemIds.Distinct().ToArray();
        var preservedLinks = preservedClaimLinkIds.Distinct().ToArray();

        var evidenceInUse = await dbContext.ExpenseItemEvidenceLinks.AsNoTracking()
            .Where(link => candidateIds.Contains(link.AttachmentLink!.AttachmentId) &&
                           link.RemovedAt == null && !link.ExpenseItem!.IsDeleted &&
                           !excludedItems.Contains(link.ExpenseItemId))
            .Select(link => link.AttachmentLink!.AttachmentId)
            .Distinct()
            .ToListAsync(cancellationToken);
        var invoiceInUse = await dbContext.InvoiceAllocations.AsNoTracking()
            .Where(allocation => candidateIds.Contains(allocation.InvoiceDocument!.PrimaryAttachmentId) &&
                                 allocation.Status == InvoiceAllocationStatus.Active &&
                                 !allocation.ExpenseItem!.IsDeleted &&
                                 !excludedItems.Contains(allocation.ExpenseItemId))
            .Select(allocation => allocation.InvoiceDocument!.PrimaryAttachmentId)
            .Distinct()
            .ToListAsync(cancellationToken);
        var exclusiveIds = candidateIds.Except(evidenceInUse).Except(invoiceInUse).ToArray();
        if (exclusiveIds.Length == 0) return;

        var claimOwnerId = claimId.ToString();
        var claimLinks = await dbContext.AttachmentLinks
            .Where(link => exclusiveIds.Contains(link.AttachmentId) &&
                           link.OwnerType == AttachmentOwnerType.ExpenseClaim &&
                           link.OwnerId == claimOwnerId &&
                           link.RemovedAt == null &&
                           !preservedLinks.Contains(link.Id))
            .ToListAsync(cancellationToken);
        var now = DateTime.UtcNow;
        foreach (var link in claimLinks) link.RemovedAt = now;

        var activeElsewhere = await dbContext.AttachmentLinks.AsNoTracking()
            .Where(link => exclusiveIds.Contains(link.AttachmentId) && link.RemovedAt == null &&
                           (link.OwnerType != AttachmentOwnerType.ExpenseClaim || link.OwnerId != claimOwnerId ||
                            preservedLinks.Contains(link.Id)))
            .Select(link => link.AttachmentId)
            .Distinct()
            .ToListAsync(cancellationToken);
        var attachments = await dbContext.Attachments.Where(attachment => exclusiveIds.Contains(attachment.Id)).ToListAsync(cancellationToken);
        foreach (var attachment in attachments.Where(attachment => !activeElsewhere.Contains(attachment.Id) && !attachment.DeletedAt.HasValue))
            attachment.DeletedAt = now;

        var removedAttachmentIds = attachments.Where(attachment => attachment.DeletedAt == now).Select(attachment => attachment.Id).ToArray();
        var pendingJobs = await dbContext.DocumentProcessingJobs
            .Include(job => job.InvoiceDocument)
            .Where(job => removedAttachmentIds.Contains(job.InvoiceDocument!.PrimaryAttachmentId) &&
                          job.InvoiceDocument!.ExpenseClaimId == claimId &&
                          (job.Status == DocumentProcessingJobStatus.Pending || job.Status == DocumentProcessingJobStatus.RetryWaiting))
            .ToListAsync(cancellationToken);
        foreach (var job in pendingJobs)
        {
            job.Status = DocumentProcessingJobStatus.Cancelled;
            job.LastError = "AttachmentRemoved";
            job.CompletedAt = now;
        }

        foreach (var attachmentId in exclusiveIds)
        {
            auditService.Append("ExpenseClaim", claimId.ToString(), "ExclusiveEvidenceRemoved", actor, metadata: new
            {
                AttachmentId = attachmentId,
                ClaimAttachmentLinkCount = claimLinks.Count(link => link.AttachmentId == attachmentId),
                AttachmentSoftDeleted = attachments.Any(attachment => attachment.Id == attachmentId && attachment.DeletedAt == now)
            });
            outboxService.Enqueue("ExpenseEvidenceRemoved", new { ExpenseClaimId = claimId, AttachmentId = attachmentId });
        }
    }
}
