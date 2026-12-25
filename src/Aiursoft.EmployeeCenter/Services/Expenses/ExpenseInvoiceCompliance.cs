using System.Text;
using Aiursoft.EmployeeCenter.Entities;
using Microsoft.EntityFrameworkCore;

namespace Aiursoft.EmployeeCenter.Services.Expenses;

public sealed record ExpenseInvoiceCoverage(
    long ItemId,
    int Sequence,
    decimal Required,
    decimal Covered,
    IReadOnlyList<string> Warnings)
{
    public bool IsCovered => Required > 0 ? Covered == Required : Covered == 0;
    public decimal Difference => Required - Covered;
}

public sealed record ExpenseInvoiceComplianceResult(
    IReadOnlyList<ExpenseInvoiceCoverage> Items,
    IReadOnlyList<Guid> InvalidAttachmentIds)
{
    public bool IsCompliant => Items.Count > 0 && InvalidAttachmentIds.Count == 0 && Items.All(item => item.IsCovered);
    public ExpenseInvoiceComplianceStatus Status => IsCompliant
        ? ExpenseInvoiceComplianceStatus.Compliant : ExpenseInvoiceComplianceStatus.Pending;
}

// Read-only submission policy. Canonical OCR results cover their one owning item in full; legacy allocations remain audit data only.
public static class ExpenseInvoiceCompliance
{
    public const string RequiredMessage = "Every expense item requires PDF or OFD invoice evidence that has been automatically OCR-confirmed, is duplicate-free, belongs to that item only, and whose recognized invoice totals exactly equal the expense amount before finance approval or payment.";
    public const string SubmissionRequiredMessage = "Every expense item must have at least one valid PDF or OFD invoice attachment before submission. OCR recognition, duplicate checks, and exact amount validation run asynchronously after submission.";
    public const string DisabledMessage = "No-invoice exceptions are no longer accepted. Invoices are mandatory with no exceptions. Use the normal whole-claim return action to request corrections.";

    public static async Task RequireAsync(EmployeeCenterDbContext db, Guid claimId, CancellationToken cancellationToken = default)
    {
        if (!(await EvaluateAsync(db, claimId, cancellationToken)).IsCompliant)
            throw new InvalidOperationException(RequiredMessage);
    }

    public static async Task<ExpenseInvoiceComplianceResult> EvaluateAsync(
        EmployeeCenterDbContext db, Guid claimId, CancellationToken cancellationToken = default)
    {
        var claim = await db.ExpenseClaims.AsNoTracking().Include(value => value.CompanyEntity)
            .SingleOrDefaultAsync(value => value.Id == claimId, cancellationToken);
        if (claim == null)
            return new ExpenseInvoiceComplianceResult([], []);
        var items = await db.ExpenseItems.AsNoTracking().Where(item => item.ExpenseClaimId == claimId && !item.IsDeleted)
            .Select(item => new { item.Id, item.Sequence, item.ReimbursableAmount, item.Merchant, item.ExpenseDate })
            .ToListAsync(cancellationToken);
        var ownerId = claimId.ToString();
        var links = await db.AttachmentLinks.AsNoTracking().Where(link =>
                link.OwnerType == AttachmentOwnerType.ExpenseClaim && link.OwnerId == ownerId &&
                link.Category == AttachmentCategory.Invoice && link.RemovedAt == null)
            .Select(link => new
            {
                link.AttachmentId,
                Valid = link.Attachment != null && link.Attachment.DeletedAt == null &&
                        link.Attachment.StorageArea == AttachmentStorageArea.Vault &&
                        link.Attachment.ScanStatus != AttachmentScanStatus.Rejected
            })
            .Distinct().ToListAsync(cancellationToken);
        var attachmentIds = links.Select(link => link.AttachmentId).ToList();
        var documents = await db.InvoiceDocuments.AsNoTracking().Where(document =>
                document.ExpenseClaimId == claimId && attachmentIds.Contains(document.PrimaryAttachmentId))
            .ToListAsync(cancellationToken);
        var documentIds = documents.Select(document => document.Id).ToList();
        var blockedDocumentIds = (await db.InvoiceDuplicateCandidates.AsNoTracking().Where(candidate =>
                candidate.Disposition != InvoiceDuplicateDisposition.Cleared &&
                (documentIds.Contains(candidate.FirstDocumentId) || documentIds.Contains(candidate.SecondDocumentId)))
            .Select(candidate => new { candidate.FirstDocumentId, candidate.SecondDocumentId }).ToListAsync(cancellationToken))
            .SelectMany(candidate => new[] { candidate.FirstDocumentId, candidate.SecondDocumentId }).ToHashSet();
        var activeAllocations = await db.InvoiceAllocations.AsNoTracking().Where(allocation =>
                documentIds.Contains(allocation.InvoiceDocumentId) && allocation.Status == InvoiceAllocationStatus.Active &&
                allocation.ReleasedAt == null)
            .Select(allocation => new { allocation.InvoiceDocumentId, allocation.ExpenseItemId, allocation.Amount })
            .ToListAsync(cancellationToken);

        var validDocuments = new HashSet<Guid>();
        var validLegacyDocuments = new HashSet<Guid>();
        foreach (var document in documents)
        {
            var directOwnershipIsCurrent = document.ExpenseItemId is { } itemId && items.Any(item => item.Id == itemId);
            var legacyOwners = activeAllocations.Where(allocation => allocation.InvoiceDocumentId == document.Id)
                .Select(allocation => allocation.ExpenseItemId).Distinct().ToArray();
            // Migration backfill may set ExpenseItemId, but historical ManualConfirmed allocations stay audit-compatible.
            var legacyOwnershipIsCurrent = document.VerificationStatus == InvoiceVerificationStatus.ManuallyConfirmed &&
                legacyOwners.Length == 1 && items.Any(item => item.Id == legacyOwners[0]);
            var buyerMatches = string.IsNullOrWhiteSpace(document.BuyerTaxIdentifier) || claim.CompanyEntity?.EntityCode is not { Length: > 0 } companyTaxId ||
                !CompanyEntityTaxIdentifierPolicy.IsVerifiableTaxIdentifier(companyTaxId) ||
                string.Equals(Normalize(document.BuyerTaxIdentifier), Normalize(companyTaxId), StringComparison.Ordinal);
            // Manually confirmed pre-policy documents remain compatible only through their immutable historical allocation.
            var canonical = (document.VerificationStatus is InvoiceVerificationStatus.MachineConfirmed or InvoiceVerificationStatus.ManuallyConfirmed) &&
                document.ProcessingStatus == InvoiceDocumentProcessingStatus.Confirmed &&
                document.DuplicateStatus == InvoiceDuplicateStatus.Clear && !blockedDocumentIds.Contains(document.Id) &&
                document.DocumentType != InvoiceDocumentType.Unknown && !string.IsNullOrWhiteSpace(document.InvoiceNumber) &&
                !string.IsNullOrWhiteSpace(document.SellerTaxIdentifier) && document.IssueDate.HasValue &&
                document.GrossAmount is > 0 && string.Equals(document.Currency, claim.ClaimCurrency, StringComparison.OrdinalIgnoreCase) &&
                document.ConfirmedFileSha256 == document.FileSha256 && !string.IsNullOrWhiteSpace(document.IdentityFingerprint);
            var legacyAllocationTotal = activeAllocations.Where(allocation => allocation.InvoiceDocumentId == document.Id)
                .Sum(allocation => allocation.Amount);
            if (buyerMatches && canonical && links.Any(link => link.AttachmentId == document.PrimaryAttachmentId && link.Valid))
            {
                if (directOwnershipIsCurrent && legacyOwners.Length == 0) validDocuments.Add(document.Id);
                if (legacyOwnershipIsCurrent && legacyAllocationTotal <= document.GrossAmount) validLegacyDocuments.Add(document.Id);
            }
        }

        var validForAttachment = validDocuments.Concat(validLegacyDocuments).ToHashSet();
        var invalid = links.Where(link => !link.Valid || !documents.Any(document =>
                document.PrimaryAttachmentId == link.AttachmentId && validForAttachment.Contains(document.Id)))
            .Select(link => link.AttachmentId).Distinct().ToArray();
        var coverage = items.OrderBy(item => item.Sequence).Select(item =>
        {
            var itemDocuments = documents.Where(document => document.ExpenseItemId == item.Id && validDocuments.Contains(document.Id))
                .Concat(documents.Where(document => validLegacyDocuments.Contains(document.Id) && activeAllocations.Any(allocation => allocation.InvoiceDocumentId == document.Id && allocation.ExpenseItemId == item.Id))).ToArray();
            var warnings = new List<string>();
            foreach (var document in itemDocuments)
            {
                // OCR seller identifies the invoice issuer only; it is never compared with company or expense records.
                if (document.IssueDate!.Value.Date != item.ExpenseDate.Date)
                    warnings.Add("Invoice issue date differs from the expense date; this is informational and does not block coverage.");
            }
            var covered = itemDocuments.Sum(document =>
            {
                if (validLegacyDocuments.Contains(document.Id))
                    return activeAllocations.Where(allocation => allocation.InvoiceDocumentId == document.Id && allocation.ExpenseItemId == item.Id)
                        .Sum(allocation => allocation.Amount);
                return document.GrossAmount!.Value;
            });
            return new ExpenseInvoiceCoverage(item.Id, item.Sequence, item.ReimbursableAmount,
                covered, Array.AsReadOnly(warnings.Distinct().ToArray()));
        }).ToArray();
        return new ExpenseInvoiceComplianceResult(Array.AsReadOnly(coverage), Array.AsReadOnly(invalid));
    }

    private static string Normalize(string value) => new(value.Normalize(NormalizationForm.FormKC)
        .Where(char.IsLetterOrDigit).Select(char.ToUpperInvariant).ToArray());
}
