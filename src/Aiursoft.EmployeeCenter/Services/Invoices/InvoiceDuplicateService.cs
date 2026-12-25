using System.Security.Cryptography;
using System.Text;
using Aiursoft.EmployeeCenter.Entities;
using Aiursoft.EmployeeCenter.Services.Auditing;
using Aiursoft.EmployeeCenter.Services.Expenses;
using Aiursoft.EmployeeCenter.Services.Messaging;
using Aiursoft.Scanner.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace Aiursoft.EmployeeCenter.Services.Invoices;

public class InvoiceDuplicateService(
    EmployeeCenterDbContext dbContext,
    AuditService auditService,
    OutboxService outboxService,
    ExpenseOcrValidationService? ocrValidationService = null) : IScopedDependency
{
    public const string DetectorVersion = "semantic-v1";
    public const string MySqlDetectionLockSql = "SELECT Id FROM InvoiceDuplicateDetectionLocks WHERE Id = {0} FOR UPDATE";

    public async Task<IReadOnlyList<InvoiceDuplicateCandidate>> DetectAsync(Guid documentId, CancellationToken cancellationToken = default)
    {
        await using var transaction = dbContext.Database.IsRelational() && dbContext.Database.CurrentTransaction == null
            ? await dbContext.Database.BeginTransactionAsync(cancellationToken)
            : null;
        if (dbContext.Database.IsRelational() && dbContext.Database.CurrentTransaction == null)
            throw new InvalidOperationException("Duplicate detection serialization requires an active transaction.");
        await AcquireDetectionLockAsync(dbContext, cancellationToken);
        var created = await DetectUnderAcquiredLockAsync(documentId, null, cancellationToken);
        if (transaction != null) await transaction.CommitAsync(cancellationToken);
        return created;
    }

    internal async Task<IReadOnlyList<InvoiceDuplicateCandidate>> DetectUnderAcquiredLockAsync(
        Guid documentId,
        string? documentFingerprint,
        CancellationToken cancellationToken = default)
    {
        var document = await dbContext.InvoiceDocuments.Include(value => value.Extractions).Include(value => value.PrimaryAttachment).Include(value => value.ExpenseClaim)
            .SingleOrDefaultAsync(value => value.Id == documentId, cancellationToken) ?? throw new KeyNotFoundException("Invoice document not found.");
        var currentFingerprint = documentFingerprint ?? ComputeDocumentFingerprint(document);
        var currentBlockingCandidates = await dbContext.InvoiceDuplicateCandidates
            .Where(value => (value.FirstDocumentId == documentId || value.SecondDocumentId == documentId) &&
                            value.Disposition != InvoiceDuplicateDisposition.Cleared)
            .ToListAsync(cancellationToken);
        var others = await dbContext.InvoiceDocuments
            .Include(value => value.Extractions)
            .Include(value => value.PrimaryAttachment)!.ThenInclude(attachment => attachment!.Links)
            .Include(value => value.ExpenseClaim)
            .Include(value => value.ExpenseItem)
            .Where(value => value.Id != documentId && value.GrossAmount != null && value.IssueDate != null)
            .ToListAsync(cancellationToken);
        var existingCandidates = await dbContext.InvoiceDuplicateCandidates
            .Where(value => value.FirstDocumentId == documentId || value.SecondDocumentId == documentId)
            .ToDictionaryAsync(value => (value.FirstDocumentId, value.SecondDocumentId), cancellationToken);
        var blocking = new List<InvoiceDuplicateCandidate>(currentBlockingCandidates);
        foreach (var other in others)
        {
            if (!document.ExpenseClaimId.HasValue ||
                !InvoiceReusePolicy.BlocksReuse(other, document.ExpenseClaimId.Value, document.ExpenseItemId ?? 0))
                continue;
            var firstIsDocument = document.Id.CompareTo(other.Id) < 0;
            var firstId = firstIsDocument ? document.Id : other.Id;
            var secondId = firstIsDocument ? other.Id : document.Id;
            var otherFingerprint = ComputeDocumentFingerprint(other);
            var firstFingerprint = firstIsDocument ? currentFingerprint : otherFingerprint;
            var secondFingerprint = firstIsDocument ? otherFingerprint : currentFingerprint;
            var reasons = new List<string>(); decimal score = 0;
            if (Normalize(document.SellerTaxIdentifier) is { Length: > 0 } seller && seller == Normalize(other.SellerTaxIdentifier)) { score += .35m; reasons.Add("SELLER_TAX_ID_MATCH"); }
            else if (Normalize(document.SellerName ?? document.PrimaryAttachment?.OriginalFileName) is { Length: > 3 } merchant && merchant == Normalize(other.SellerName ?? other.PrimaryAttachment?.OriginalFileName)) { score += .20m; reasons.Add("MERCHANT_MATCH"); }
            if (document.GrossAmount == other.GrossAmount && string.Equals(document.Currency, other.Currency, StringComparison.OrdinalIgnoreCase)) { score += .30m; reasons.Add("AMOUNT_CURRENCY_MATCH"); }
            if (document.IssueDate.HasValue && other.IssueDate.HasValue && Math.Abs((document.IssueDate.Value.Date - other.IssueDate.Value.Date).Days) <= 3) { score += .15m; reasons.Add("DATE_WITHIN_3_DAYS"); }
            if (Normalize(document.InvoiceNumber) is { Length: > 0 } number && number == Normalize(other.InvoiceNumber)) { score += .35m; reasons.Add("INVOICE_NUMBER_MATCH"); }
            if (TextSimilarity(LatestText(document), LatestText(other)) >= .8m) { score += .20m; reasons.Add("OCR_TEXT_SIMILAR"); }
            score = Math.Min(score, 1m);
            if (existingCandidates.TryGetValue((firstId, secondId), out var existing))
            {
                if (existing.FirstDocumentFingerprint == firstFingerprint && existing.SecondDocumentFingerprint == secondFingerprint)
                {
                    if (existing.Disposition != InvoiceDuplicateDisposition.Cleared && !blocking.Contains(existing)) blocking.Add(existing);
                    continue;
                }
                var previousDisposition = existing.Disposition;
                existing.FirstDocumentFingerprint = firstFingerprint;
                existing.SecondDocumentFingerprint = secondFingerprint;
                existing.Reasons = reasons.Count == 0 ? "CANONICAL_DATA_CHANGED" : string.Join(',', reasons);
                existing.Score = score;
                existing.DetectorVersion = DetectorVersion;
                existing.Disposition = InvoiceDuplicateDisposition.Pending;
                existing.ReviewComment = null;
                existing.ReviewedAt = null;
                existing.ReviewedById = null;
                existing.ReviewedByDisplayName = null;
                if (!blocking.Contains(existing)) blocking.Add(existing);
                auditService.Append("InvoiceDuplicateCandidate", existing.Id.ToString(), "ReopenedAfterCanonicalChange", null,
                    metadata: new { PreviousDisposition = previousDisposition.ToString(), DetectorVersion, Score = score });
                continue;
            }
            if (score < .6m) continue;
            var candidate = new InvoiceDuplicateCandidate
            {
                FirstDocumentId = firstId, SecondDocumentId = secondId, RuleCode = "SEMANTIC_INVOICE_SIMILARITY",
                Reasons = string.Join(',', reasons), Score = score, DetectorVersion = DetectorVersion,
                FirstDocumentFingerprint = firstFingerprint, SecondDocumentFingerprint = secondFingerprint
            };
            dbContext.InvoiceDuplicateCandidates.Add(candidate);
            existingCandidates[(firstId, secondId)] = candidate;
            blocking.Add(candidate);
        }
        if (blocking.Count > 0)
        {
            var involvedDocumentIds = blocking.SelectMany(value => new[] { value.FirstDocumentId, value.SecondDocumentId }).Distinct().ToList();
            var involvedDocuments = await dbContext.InvoiceDocuments.Include(value => value.ExpenseClaim)
                .Where(value => involvedDocumentIds.Contains(value.Id)).ToListAsync(cancellationToken);
            foreach (var involvedDocument in involvedDocuments)
            {
                involvedDocument.DuplicateStatus = InvoiceDuplicateStatus.PossibleDuplicate;
                if (involvedDocument.ExpenseClaim != null) involvedDocument.ExpenseClaim.InvoiceComplianceStatus = ExpenseInvoiceComplianceStatus.Pending;
                involvedDocument.UpdateTime = DateTime.UtcNow;
            }
            auditService.Append("InvoiceDocument", document.Id.ToString(), "SemanticDuplicateSuspected", null, metadata: new { CandidateCount = blocking.Count, DetectorVersion });
            outboxService.Enqueue("InvoiceSemanticDuplicateSuspected", new { document.Id, CandidateCount = blocking.Count });
            await dbContext.SaveChangesAsync(cancellationToken);
        }
        return blocking;
    }

    public async Task ResolveAsync(Guid candidateId, long expectedVersion, InvoiceDuplicateDisposition disposition, string comment, User actor, bool canApproveFinance, CancellationToken cancellationToken = default)
    {
        if (!canApproveFinance) throw new UnauthorizedAccessException("Finance approval permission is required.");
        if (disposition is not (InvoiceDuplicateDisposition.Cleared or InvoiceDuplicateDisposition.ConfirmedDuplicate) || string.IsNullOrWhiteSpace(comment) || comment.Trim().Length > 1000)
            throw new InvalidOperationException("Select a duplicate disposition and enter a comment.");
        await using var transaction = dbContext.Database.IsRelational() ? await dbContext.Database.BeginTransactionAsync(cancellationToken) : null;
        if (dbContext.Database.IsRelational() && dbContext.Database.CurrentTransaction == null)
            throw new InvalidOperationException("Duplicate resolution serialization requires an active transaction.");
        await AcquireDetectionLockAsync(dbContext, cancellationToken);
        dbContext.ChangeTracker.Clear();
        var candidate = await dbContext.InvoiceDuplicateCandidates
            .Include(value => value.FirstDocument)!.ThenInclude(value => value!.ExpenseClaim)
            .Include(value => value.SecondDocument)!.ThenInclude(value => value!.ExpenseClaim)
            .SingleOrDefaultAsync(value => value.Id == candidateId, cancellationToken) ?? throw new KeyNotFoundException("Duplicate candidate not found.");
        if (candidate.Version != expectedVersion) throw new DbUpdateConcurrencyException("The duplicate candidate changed concurrently.");
        if (candidate.Disposition != InvoiceDuplicateDisposition.Pending) throw new InvalidOperationException("Only pending duplicate candidates can be resolved.");
        var firstFingerprint = ComputeDocumentFingerprint(candidate.FirstDocument ?? throw new InvalidOperationException("The first invoice document is unavailable."));
        var secondFingerprint = ComputeDocumentFingerprint(candidate.SecondDocument ?? throw new InvalidOperationException("The second invoice document is unavailable."));
        if (candidate.FirstDocumentFingerprint != firstFingerprint || candidate.SecondDocumentFingerprint != secondFingerprint)
        {
            candidate.FirstDocumentFingerprint = firstFingerprint;
            candidate.SecondDocumentFingerprint = secondFingerprint;
            candidate.ReviewComment = null;
            candidate.ReviewedAt = null;
            candidate.ReviewedById = null;
            candidate.ReviewedByDisplayName = null;
            auditService.Append("InvoiceDuplicateCandidate", candidate.Id.ToString(), "ReopenedBeforeResolutionAfterCanonicalChange", actor);
            await dbContext.SaveChangesAsync(cancellationToken);
            if (transaction != null) await transaction.CommitAsync(cancellationToken);
            throw new DbUpdateConcurrencyException("Invoice data changed after duplicate detection. Review the refreshed candidate.");
        }
        var involvedClaimIds = new[] { candidate.FirstDocument.ExpenseClaimId, candidate.SecondDocument.ExpenseClaimId }
            .Where(claimId => claimId.HasValue)
            .Select(claimId => claimId!.Value)
            .Distinct().ToList();
        var isInterestedParty = await dbContext.ExpenseClaims.AnyAsync(value => involvedClaimIds.Contains(value.Id) &&
            (value.SubmitterId == actor.Id || value.Items.Any(item => !item.IsDeleted &&
                item.PaymentMethod != ExpensePaymentSourceCodes.CompanyBankTransfer &&
                (item.PaidById ?? value.SubmitterId) == actor.Id)), cancellationToken);
        if (isInterestedParty)
            throw new InvalidOperationException("You cannot resolve a duplicate involving a claim you submitted or are being reimbursed for.");
        candidate.Disposition = disposition; candidate.ReviewComment = comment.Trim(); candidate.ReviewedById = actor.Id; candidate.ReviewedByDisplayName = actor.DisplayName; candidate.ReviewedAt = DateTime.UtcNow;
        foreach (var document in new[] { candidate.FirstDocument, candidate.SecondDocument }.Where(value => value != null).Cast<InvoiceDocument>())
        {
            document.DuplicateStatus = await HasBlockingCandidateExcludingAsync(document.Id, candidate.Id, cancellationToken) || disposition == InvoiceDuplicateDisposition.ConfirmedDuplicate
                ? InvoiceDuplicateStatus.PossibleDuplicate
                : InvoiceDuplicateStatus.Clear;
            if (document.ExpenseClaim != null) document.ExpenseClaim.InvoiceComplianceStatus = ExpenseInvoiceComplianceStatus.Pending;
            document.UpdateTime = DateTime.UtcNow;
        }
        auditService.Append("InvoiceDuplicateCandidate", candidate.Id.ToString(), $"Resolved{disposition}", actor, metadata: new { candidate.RuleCode, candidate.Score });
        outboxService.Enqueue("InvoiceDuplicateCandidateResolved", new { candidate.Id, Disposition = disposition.ToString() });
        await dbContext.SaveChangesAsync(cancellationToken);
        if (transaction != null) await transaction.CommitAsync(cancellationToken);
        if (ocrValidationService != null)
        {
            foreach (var claimId in involvedClaimIds)
                await ocrValidationService.EvaluateAsync(claimId, cancellationToken);
        }
    }

    private Task<bool> HasBlockingCandidateExcludingAsync(Guid documentId, Guid excludedId, CancellationToken cancellationToken) =>
        dbContext.InvoiceDuplicateCandidates.AnyAsync(value => value.Id != excludedId &&
            value.Disposition != InvoiceDuplicateDisposition.Cleared &&
            (value.FirstDocumentId == documentId || value.SecondDocumentId == documentId), cancellationToken);

    public static async Task AcquireDetectionLockAsync(EmployeeCenterDbContext context, CancellationToken cancellationToken)
    {
        if (!context.Database.IsRelational()) return;
        if (context.Database.IsSqlite())
        {
            await context.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE InvoiceDuplicateDetectionLocks SET Revision = Revision + 1 WHERE Id = {InvoiceDuplicateDetectionLock.SingletonId}", cancellationToken);
            return;
        }
        await context.Database.ExecuteSqlRawAsync(MySqlDetectionLockSql, [InvoiceDuplicateDetectionLock.SingletonId], cancellationToken);
    }

    public static string ComputeDocumentFingerprint(InvoiceDocument document)
    {
        if (!document.IssueDate.HasValue || !document.GrossAmount.HasValue)
            throw new InvalidOperationException("Duplicate-relevant canonical invoice data is incomplete.");
        return ComputeDocumentFingerprint(document.InvoiceNumber, document.SellerName, document.SellerTaxIdentifier,
            document.IssueDate.Value, document.GrossAmount.Value, document.Currency);
    }

    public static string ComputeDocumentFingerprint(
        string? invoiceNumber,
        string? sellerName,
        string? sellerTaxIdentifier,
        DateTime issueDate,
        decimal grossAmount,
        string currency)
    {
        var canonical = string.Join('|', "semantic-v1", Normalize(invoiceNumber) ?? string.Empty,
            Normalize(sellerName) ?? string.Empty, Normalize(sellerTaxIdentifier) ?? string.Empty,
            issueDate.Date.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
            grossAmount.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture),
            Normalize(currency) ?? string.Empty);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical))).ToLowerInvariant();
    }

    private static string? LatestText(InvoiceDocument document) => document.Extractions.OrderByDescending(value => value.Revision).FirstOrDefault()?.PlainText;
    public static string? Normalize(string? value) => string.IsNullOrWhiteSpace(value) ? null : new string(value.Normalize(NormalizationForm.FormKC).Where(char.IsLetterOrDigit).Select(char.ToUpperInvariant).ToArray());
    private static decimal TextSimilarity(string? left, string? right)
    {
        var a = Tokens(left); var b = Tokens(right); if (a.Count == 0 || b.Count == 0) return 0;
        return a.Intersect(b).Count() / (decimal)a.Union(b).Count();
    }
    private static HashSet<string> Tokens(string? value) => (Normalize(value) ?? string.Empty).Chunk(4).Select(chars => new string(chars)).ToHashSet(StringComparer.Ordinal);
}
