using Aiursoft.EmployeeCenter.Services.Expenses;
using System.Security.Cryptography;
using System.Text;
using Aiursoft.EmployeeCenter.Entities;
using Aiursoft.EmployeeCenter.Services.Auditing;
using Aiursoft.EmployeeCenter.Services.FileStorage;
using Aiursoft.EmployeeCenter.Services.Messaging;
using Aiursoft.EmployeeCenter.Services.Currencies;
using Aiursoft.Scanner.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace Aiursoft.EmployeeCenter.Services.Invoices;

public class InvoiceDocumentService(
    EmployeeCenterDbContext dbContext,
    StorageService storageService,
    AuditService auditService,
    OutboxService outboxService,
    CurrencyService currencyService,
    InvoiceDuplicateService? duplicateService = null) : IScopedDependency
{
    public const string ManualWorkflowDisabledMessage = "Invoice data and coverage are created only by OCR. Manual confirmation, allocation, and release are not permitted.";
    public const string SingleItemOwnershipMessage = "An invoice may belong to exactly one expense item. This invoice is already associated with another item and cannot be reused.";
    public const string ActiveInvoiceDuplicateMessage = "This invoice is already in use by another active, rejected, approved, or paid expense claim and cannot be reused.";

    public Task<InvoiceDocument> CreateForExpenseAttachmentAsync(
        Guid expenseClaimId,
        Guid attachmentId,
        User actor,
        CancellationToken cancellationToken = default) =>
        Task.FromException<InvoiceDocument>(new InvalidOperationException("Invoice files must be attached from a specific expense item so their single-item ownership is recorded automatically."));

    public async Task<InvoiceDocument> CreateForExpenseAttachmentAsync(
        Guid expenseClaimId,
        long expenseItemId,
        Guid attachmentId,
        User actor,
        CancellationToken cancellationToken = default)
    {
        _ = currencyService;
        _ = duplicateService;
        var claim = await EditableClaimAsync(expenseClaimId, actor.Id, cancellationToken);
        var expenseItem = await dbContext.ExpenseItems.SingleOrDefaultAsync(item =>
            item.Id == expenseItemId && item.ExpenseClaimId == expenseClaimId && !item.IsDeleted,
            cancellationToken) ?? throw new KeyNotFoundException("Expense item not found in this claim.");
        var attachment = await dbContext.Attachments.SingleOrDefaultAsync(item =>
            item.Id == attachmentId &&
            item.DeletedAt == null &&
            item.StorageArea == AttachmentStorageArea.Vault &&
            item.Links.Any(link =>
                link.OwnerType == AttachmentOwnerType.ExpenseClaim &&
                link.OwnerId == expenseClaimId.ToString() &&
                link.Category == AttachmentCategory.Invoice &&
                link.RemovedAt == null),
            cancellationToken) ?? throw new UnauthorizedAccessException("The invoice attachment is not available for this claim.");
        var existing = await dbContext.InvoiceDocuments
            .Include(document => document.ProcessingJob)
            .SingleOrDefaultAsync(document =>
                document.PrimaryAttachmentId == attachmentId && document.ExpenseClaimId == expenseClaimId,
                cancellationToken);
        if (existing != null)
        {
            if (existing.ExpenseItemId != expenseItemId)
                throw new InvalidOperationException(SingleItemOwnershipMessage);
            return existing;
        }
        var existingSameItemDocument = await dbContext.InvoiceDocuments
            .Include(document => document.PrimaryAttachment)
            .SingleOrDefaultAsync(document =>
                document.ExpenseClaimId == expenseClaimId &&
                document.ExpenseItemId == expenseItemId &&
                document.PrimaryAttachment!.DeletedAt == null &&
                document.PrimaryAttachment.Links.Any(link =>
                    link.OwnerType == AttachmentOwnerType.ExpenseClaim &&
                    link.OwnerId == expenseClaimId.ToString() &&
                    link.Category == AttachmentCategory.Invoice &&
                    link.RemovedAt == null) &&
                document.PrimaryAttachment.Sha256 == attachment.Sha256,
                cancellationToken);
        if (existingSameItemDocument != null) return existingSameItemDocument;

        var extension = Path.GetExtension(attachment.OriginalFileName);
        var isPdf = string.Equals(extension, ".pdf", StringComparison.OrdinalIgnoreCase);
        var isOfd = string.Equals(extension, ".ofd", StringComparison.OrdinalIgnoreCase);
        if (isOfd)
        {
            var physicalPath = storageService.GetFilePhysicalPath(attachment.StoragePath, isVault: true);
            await using var stream = new FileStream(physicalPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            await OfdContainerValidator.ValidateAsync(stream, cancellationToken);
        }
        var format = isPdf ? InvoiceDocumentFormat.Pdf : isOfd ? InvoiceDocumentFormat.Ofd :
            extension.Equals(".jpg", StringComparison.OrdinalIgnoreCase) ||
            extension.Equals(".jpeg", StringComparison.OrdinalIgnoreCase) ||
            extension.Equals(".png", StringComparison.OrdinalIgnoreCase)
                ? InvoiceDocumentFormat.RasterImage : InvoiceDocumentFormat.Other;
        var blockingDuplicates = await InvoiceReusePolicy.FindBlockingFileDuplicatesAsync(
            dbContext, attachment.Sha256, expenseClaimId, expenseItem.Id, cancellationToken: cancellationToken);
        if (blockingDuplicates.Count > 0)
            throw new InvalidOperationException(ActiveInvoiceDuplicateMessage);
        var document = new InvoiceDocument
        {
            ExpenseClaimId = expenseClaimId,
            ExpenseItemId = expenseItem.Id,
            PrimaryAttachmentId = attachmentId,
            FileSha256 = attachment.Sha256,
            Currency = claim.ClaimCurrency,
            DocumentFormat = format,
            ProcessingStatus = format is InvoiceDocumentFormat.Pdf or InvoiceDocumentFormat.Ofd
                ? InvoiceDocumentProcessingStatus.Queued
                : InvoiceDocumentProcessingStatus.Unsupported,
            DuplicateStatus = InvoiceDuplicateStatus.Unknown
        };
        document.ProcessingJob = new DocumentProcessingJob
        {
            Status = format is InvoiceDocumentFormat.Pdf or InvoiceDocumentFormat.Ofd
                ? DocumentProcessingJobStatus.Pending
                : DocumentProcessingJobStatus.Cancelled,
            LastError = format is InvoiceDocumentFormat.Pdf or InvoiceDocumentFormat.Ofd
                ? null
                : "UnsupportedFileType",
            ProcessorVersion = "invoice-ocr-v1"
        };
        dbContext.InvoiceDocuments.Add(document);
        claim.InvoiceComplianceStatus = ExpenseInvoiceComplianceStatus.Pending;
        claim.UpdateTime = DateTime.UtcNow;
        auditService.Append("InvoiceDocument", document.Id.ToString(), "Queued", actor, after: new
        {
            document.ExpenseClaimId,
            document.ExpenseItemId,
            document.PrimaryAttachmentId,
            document.FileSha256,
            document.ProcessingStatus,
            document.DuplicateStatus
        });
        outboxService.Enqueue("InvoiceDocumentQueued", new { document.Id, document.ExpenseClaimId, document.PrimaryAttachmentId });
        await dbContext.SaveChangesAsync(cancellationToken);
        return document;
    }

    public Task<InvoiceDocument> ConfirmAsync(
        Guid documentId,
        long expectedVersion,
        InvoiceDocumentType documentType,
        string? invoiceCode,
        string invoiceNumber,
        string sellerTaxIdentifier,
        string? buyerTaxIdentifier,
        DateTime issueDate,
        decimal? netAmount,
        decimal? taxAmount,
        decimal grossAmount,
        string currency,
        User actor,
        CancellationToken cancellationToken = default) =>
        Task.FromException<InvoiceDocument>(new InvalidOperationException(ManualWorkflowDisabledMessage));

    public Task<InvoiceDocument> ConfirmAsync(
        Guid documentId,
        long expectedVersion,
        InvoiceDocumentType documentType,
        string? invoiceCode,
        string invoiceNumber,
        string? sellerName,
        string sellerTaxIdentifier,
        string? buyerTaxIdentifier,
        DateTime issueDate,
        decimal? netAmount,
        decimal? taxAmount,
        decimal grossAmount,
        string currency,
        User actor,
        CancellationToken cancellationToken = default) =>
        Task.FromException<InvoiceDocument>(new InvalidOperationException(ManualWorkflowDisabledMessage));

    public Task<InvoiceAllocation> AllocateAsync(
        Guid documentId,
        long expenseItemId,
        decimal amount,
        User actor,
        CancellationToken cancellationToken = default) =>
        Task.FromException<InvoiceAllocation>(new InvalidOperationException(ManualWorkflowDisabledMessage));

    public Task ReleaseAllocationAsync(
        Guid documentId,
        long allocationId,
        User actor,
        CancellationToken cancellationToken = default) =>
        Task.FromException(new InvalidOperationException(ManualWorkflowDisabledMessage));

    public async Task RequeueAsync(Guid documentId, User actor, CancellationToken cancellationToken = default)
    {
        var document = await dbContext.InvoiceDocuments.Include(item => item.ExpenseClaim).Include(item => item.PrimaryAttachment).Include(item => item.ProcessingJob)
            .SingleOrDefaultAsync(item => item.Id == documentId, cancellationToken)
            ?? throw new KeyNotFoundException("Invoice document not found.");
        EnsureEditable(document, actor.Id);
        if (!document.ExpenseItemId.HasValue)
            throw new InvalidOperationException("The invoice document has no expense item ownership.");
        if ((await InvoiceReusePolicy.FindBlockingFileDuplicatesAsync(
                dbContext,
                document.FileSha256,
                document.ExpenseClaimId ?? throw new InvalidOperationException("The invoice document has no expense claim."),
                document.ExpenseItemId.Value,
                document.Id,
                cancellationToken)).Count > 0)
            throw new InvalidOperationException(ActiveInvoiceDuplicateMessage);
        if (document.VerificationStatus is InvoiceVerificationStatus.ManuallyConfirmed or InvoiceVerificationStatus.MachineConfirmed)
            throw new InvalidOperationException("Confirmed invoices cannot be queued for OCR again.");
        if (document.ProcessingJob?.Status is not (DocumentProcessingJobStatus.Failed or DocumentProcessingJobStatus.Cancelled or DocumentProcessingJobStatus.Succeeded) ||
            document.ProcessingJob.Status == DocumentProcessingJobStatus.Succeeded && document.ProcessingStatus != InvoiceDocumentProcessingStatus.NeedsReview)
            throw new InvalidOperationException("Only failed, cancelled, or incomplete OCR processing jobs can be requeued.");
        if (document.PrimaryAttachment == null ||
            document.PrimaryAttachment.DeletedAt.HasValue ||
            !IsOcrSupportedInvoiceExtension(document.PrimaryAttachment.OriginalFileName) ||
            !await dbContext.AttachmentLinks.AnyAsync(link =>
                link.AttachmentId == document.PrimaryAttachmentId &&
                link.OwnerType == AttachmentOwnerType.ExpenseClaim &&
                link.OwnerId == document.ExpenseClaimId.ToString() &&
                link.Category == AttachmentCategory.Invoice &&
                link.RemovedAt == null,
                cancellationToken))
            throw new InvalidOperationException("Only an active PDF or OFD invoice attachment linked to this claim can be processed automatically.");
        var job = document.ProcessingJob ?? throw new InvalidOperationException("The invoice document has no processing job.");
        job.Status = DocumentProcessingJobStatus.Pending;
        job.AttemptCount = 0;
        job.NextAttemptAt = DateTime.UtcNow;
        job.LeaseToken = null;
        job.LeaseExpiresAt = null;
        job.LastError = null;
        job.CompletedAt = null;
        document.ProcessingStatus = InvoiceDocumentProcessingStatus.Queued;
        document.UpdateTime = DateTime.UtcNow;
        auditService.Append("InvoiceDocument", document.Id.ToString(), "Requeued", actor);
        outboxService.Enqueue("InvoiceDocumentRequeued", new { document.Id });
        await dbContext.SaveChangesAsync(cancellationToken);
    }

    public static string ComputeIdentityFingerprint(
        string? invoiceCode,
        string invoiceNumber,
        string sellerTaxIdentifier)
    {
        var canonical = string.Join('|',
            "v1",
            NormalizeOptional(invoiceCode) ?? string.Empty,
            NormalizeCompact(invoiceNumber),
            NormalizeCompact(sellerTaxIdentifier));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical))).ToLowerInvariant();
    }

    private async Task<ExpenseClaim> EditableClaimAsync(Guid claimId, string actorId, CancellationToken cancellationToken) =>
        await dbContext.ExpenseClaims.SingleOrDefaultAsync(claim =>
            claim.Id == claimId &&
            claim.SubmitterId == actorId &&
            (claim.BusinessStatus == ExpenseClaimBusinessStatus.Draft ||
             claim.BusinessStatus == ExpenseClaimBusinessStatus.Returned ||
             claim.BusinessStatus == ExpenseClaimBusinessStatus.Withdrawn),
            cancellationToken) ?? throw new UnauthorizedAccessException("The expense claim is not editable by the current user.");

    private static void EnsureEditable(InvoiceDocument document, string actorId)
    {
        if (document.ExpenseClaim?.SubmitterId != actorId ||
            document.ExpenseClaim.BusinessStatus is not (ExpenseClaimBusinessStatus.Draft or ExpenseClaimBusinessStatus.Returned or ExpenseClaimBusinessStatus.Withdrawn))
            throw new UnauthorizedAccessException("The invoice document is not editable by the current user.");
    }

    private async Task RefreshClaimComplianceAsync(Guid claimId, CancellationToken cancellationToken)
    {
        var claim = await dbContext.ExpenseClaims.SingleAsync(item => item.Id == claimId, cancellationToken);
        claim.InvoiceComplianceStatus = (await ExpenseInvoiceCompliance.EvaluateAsync(dbContext, claimId, cancellationToken)).Status;
        claim.UpdateTime = DateTime.UtcNow;
    }

    private static bool IsOcrSupportedInvoiceExtension(string fileName) =>
        Path.GetExtension(fileName) is ".pdf" or ".ofd";

    private static string NormalizeCompact(string value) =>
        new(value.Normalize(NormalizationForm.FormKC)
            .Where(char.IsLetterOrDigit)
            .Select(char.ToUpperInvariant)
            .ToArray());

    private static string? NormalizeOptional(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : NormalizeCompact(value);
}
