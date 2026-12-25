using System.Data;
using System.Text;
using Aiursoft.EmployeeCenter.Authorization;
using Aiursoft.Scanner.Abstractions;
using Aiursoft.EmployeeCenter.Entities;
using Aiursoft.EmployeeCenter.Services.Auditing;
using Aiursoft.EmployeeCenter.Services.Messaging;
using Microsoft.EntityFrameworkCore;

namespace Aiursoft.EmployeeCenter.Services.Expenses;

public enum ExpenseOcrGateOutcome
{
    NotAwaitingRecognition,
    Waiting,
    Returned,
    Promoted
}

// Applies only to claims submitted into the OCR gate; historic allocation rows are never a substitute for direct OCR evidence.
public sealed class ExpenseOcrValidationService(
    EmployeeCenterDbContext dbContext,
    AuditService auditService,
    OutboxService outboxService) : IScopedDependency
{
    public async Task<ExpenseOcrGateOutcome> EvaluateAsync(Guid claimId, CancellationToken cancellationToken = default)
    {
        await using var transaction = dbContext.Database.IsRelational()
            ? await dbContext.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken)
            : null;
        var claim = await dbContext.ExpenseClaims
            .Include(value => value.CompanyEntity)
            .Include(value => value.Items).ThenInclude(item => item.CostObject)!.ThenInclude(costObject => costObject!.Project)
            .Include(value => value.ApprovalTasks)
            .Include(value => value.StatusHistory)
            .SingleOrDefaultAsync(value => value.Id == claimId, cancellationToken);
        if (claim == null) throw new KeyNotFoundException("Expense claim not found.");
        if (claim.BusinessStatus != ExpenseClaimBusinessStatus.InvoiceRecognition)
        {
            if (transaction != null) await transaction.RollbackAsync(cancellationToken);
            return ExpenseOcrGateOutcome.NotAwaitingRecognition;
        }

        var activeItems = claim.Items.Where(item => !item.IsDeleted).OrderBy(item => item.Sequence).ToArray();
        var documents = await dbContext.InvoiceDocuments
            .Include(document => document.ProcessingJob)
            .Include(document => document.PrimaryAttachment)
            .Where(document => document.ExpenseClaimId == claimId && document.ExpenseItemId.HasValue &&
                               dbContext.AttachmentLinks.Any(link => link.AttachmentId == document.PrimaryAttachmentId &&
                                   link.OwnerType == AttachmentOwnerType.ExpenseClaim && link.OwnerId == claimId.ToString() &&
                                   link.Category == AttachmentCategory.Invoice && link.RemovedAt == null))
            .ToListAsync(cancellationToken);
        var validationIssues = HighConfidenceValidationIssues(claim, activeItems, documents);
        if (validationIssues.Count > 0)
        {
            ReturnClaim(claim, validationIssues);
            await dbContext.SaveChangesAsync(cancellationToken);
            if (transaction != null) await transaction.CommitAsync(cancellationToken);
            return ExpenseOcrGateOutcome.Returned;
        }

        if (!AllDirectDocumentsMachineConfirmed(activeItems, documents))
        {
            claim.InvoiceComplianceStatus = ExpenseInvoiceComplianceStatus.Pending;
            claim.UpdateTime = DateTime.UtcNow;
            await dbContext.SaveChangesAsync(cancellationToken);
            if (transaction != null) await transaction.CommitAsync(cancellationToken);
            return ExpenseOcrGateOutcome.Waiting;
        }

        validationIssues = CoverageValidationIssues(claim, activeItems, documents);
        if (validationIssues.Count > 0)
        {
            ReturnClaim(claim, validationIssues);
            await dbContext.SaveChangesAsync(cancellationToken);
            if (transaction != null) await transaction.CommitAsync(cancellationToken);
            return ExpenseOcrGateOutcome.Returned;
        }

        await PromoteAsync(claim, activeItems, cancellationToken);
        await dbContext.SaveChangesAsync(cancellationToken);
        if (transaction != null) await transaction.CommitAsync(cancellationToken);
        return ExpenseOcrGateOutcome.Promoted;
    }

    private static IReadOnlyList<ExpenseInvoiceValidationIssue> HighConfidenceValidationIssues(
        ExpenseClaim claim,
        IReadOnlyCollection<ExpenseItem> activeItems,
        IReadOnlyCollection<InvoiceDocument> documents)
    {
        var issues = new List<ExpenseInvoiceValidationIssue>();
        foreach (var document in documents)
        {
            var item = activeItems.SingleOrDefault(value => value.Id == document.ExpenseItemId);
            if (item == null) continue;
            var fileName = document.PrimaryAttachment?.OriginalFileName;
            if (document.DuplicateStatus == InvoiceDuplicateStatus.ExactFileDuplicate)
                issues.Add(CreateIssue(claim, item, document, ExpenseInvoiceValidationFailureCode.ExactFileDuplicate, fileName));
            else if (document.DuplicateStatus == InvoiceDuplicateStatus.IdentityDuplicate)
                issues.Add(CreateIssue(claim, item, document, ExpenseInvoiceValidationFailureCode.InvoiceIdentityDuplicate, fileName));
            if (document.ProcessingJob?.LastError == "AttachmentIntegrityFailed")
                issues.Add(CreateIssue(claim, item, document, ExpenseInvoiceValidationFailureCode.AttachmentIntegrityFailed, fileName));
            if (!string.IsNullOrWhiteSpace(document.BuyerTaxIdentifier) &&
                claim.CompanyEntity?.EntityCode is { Length: > 0 } companyTaxId &&
                CompanyEntityTaxIdentifierPolicy.IsVerifiableTaxIdentifier(companyTaxId) &&
                !string.Equals(Normalize(document.BuyerTaxIdentifier), Normalize(companyTaxId), StringComparison.Ordinal))
                issues.Add(CreateIssue(claim, item, document, ExpenseInvoiceValidationFailureCode.BuyerTaxIdentifierMismatch, fileName));
        }
        return issues
            .DistinctBy(issue => new { issue.ExpenseItemId, issue.InvoiceDocumentId, issue.FailureCode })
            .ToArray();
    }

    private static bool AllDirectDocumentsMachineConfirmed(
        IReadOnlyCollection<ExpenseItem> activeItems,
        IReadOnlyCollection<InvoiceDocument> documents)
    {
        if (activeItems.Count == 0 || documents.Count == 0) return false;
        foreach (var item in activeItems)
        {
            var itemDocuments = documents.Where(document => document.ExpenseItemId == item.Id).ToArray();
            if (itemDocuments.Length == 0 || itemDocuments.Any(document =>
                    document.VerificationStatus != InvoiceVerificationStatus.MachineConfirmed ||
                    document.ProcessingStatus != InvoiceDocumentProcessingStatus.Confirmed ||
                    document.DuplicateStatus != InvoiceDuplicateStatus.Clear ||
                    document.GrossAmount is not > 0 ||
                    !string.Equals(document.ConfirmedFileSha256, document.FileSha256, StringComparison.Ordinal) ||
                    string.IsNullOrWhiteSpace(document.IdentityFingerprint)))
                return false;
        }
        return documents.All(document => activeItems.Any(item => item.Id == document.ExpenseItemId));
    }

    private static IReadOnlyList<ExpenseInvoiceValidationIssue> CoverageValidationIssues(
        ExpenseClaim claim,
        IReadOnlyCollection<ExpenseItem> activeItems,
        IReadOnlyCollection<InvoiceDocument> documents) => activeItems
        .Select(item => new
        {
            Item = item,
            Recognized = documents.Where(document => document.ExpenseItemId == item.Id).Sum(document => document.GrossAmount ?? 0m)
        })
        .Where(value => value.Recognized != value.Item.ReimbursableAmount)
        .Select(value => CreateIssue(
            claim,
            value.Item,
            null,
            ExpenseInvoiceValidationFailureCode.RecognizedTotalMismatch,
            null,
            value.Item.ReimbursableAmount,
            value.Recognized))
        .ToArray();

    private static ExpenseInvoiceValidationIssue CreateIssue(
        ExpenseClaim claim,
        ExpenseItem item,
        InvoiceDocument? document,
        ExpenseInvoiceValidationFailureCode failureCode,
        string? fileName,
        decimal? expectedAmount = null,
        decimal? recognizedAmount = null) => new()
    {
        ExpenseClaimId = claim.Id,
        ExpenseItemId = item.Id,
        InvoiceDocumentId = document?.Id,
        FailureCode = failureCode,
        FileName = fileName,
        ExpectedAmount = expectedAmount,
        RecognizedAmount = recognizedAmount,
        Currency = claim.ClaimCurrency
    };

    private async Task PromoteAsync(ExpenseClaim claim, IReadOnlyCollection<ExpenseItem> activeItems, CancellationToken cancellationToken)
    {
        if (claim.ApprovalTasks.Any(task => task.Status is ExpenseApprovalTaskStatus.Pending or ExpenseApprovalTaskStatus.Waiting))
            throw new InvalidOperationException("Approval tasks already exist for an invoice-recognition claim.");
        var payeeIds = activeItems.Where(item => ExpensePaymentSourceCodes.IsEmployeeReimbursable(item.PaymentMethod))
            .Select(item => EffectivePayeeId(item, claim.SubmitterId)).Distinct().ToArray();
        if (payeeIds.Length > 1) throw new InvalidOperationException("All employee-reimbursable items in one expense claim must use the same payee.");
        var payeeId = payeeIds.SingleOrDefault();
        var projects = activeItems.Select(item => item.ResolveOwningCostObject()?.Project
                ?? throw new InvalidOperationException($"Expense item #{item.Sequence} has no owning project."))
            .DistinctBy(project => project.Id).OrderBy(project => project.Id).ToArray();
        var attempt = (claim.ApprovalTasks.Count == 0 ? 0 : claim.ApprovalTasks.Max(task => task.Attempt)) + 1;
        foreach (var project in projects)
        {
            var assigneeId = project.ManagerId;
            if (string.IsNullOrWhiteSpace(assigneeId) || assigneeId == claim.SubmitterId || (!string.IsNullOrWhiteSpace(payeeId) && assigneeId == payeeId))
                assigneeId = await dbContext.Users.Where(user => user.Id == claim.SubmitterId).Select(user => user.ManagerId).SingleAsync(cancellationToken);
            if (string.IsNullOrWhiteSpace(assigneeId) || assigneeId == claim.SubmitterId || (!string.IsNullOrWhiteSpace(payeeId) && assigneeId == payeeId))
                throw new InvalidOperationException($"Project {project.Code} requires an independent approver who is not the reimbursement payee.");
            var assigneeName = await dbContext.Users.Where(user => user.Id == assigneeId).Select(user => user.DisplayName).SingleAsync(cancellationToken);
            claim.ApprovalTasks.Add(new ExpenseApprovalTask
            {
                Attempt = attempt,
                StepType = ExpenseApprovalStepType.ProjectManager,
                Sequence = 1,
                ProjectId = project.Id,
                AssigneeUserId = assigneeId,
                AssigneeDisplayName = assigneeName,
                Status = ExpenseApprovalTaskStatus.Pending
            });
        }
        claim.ApprovalTasks.Add(new ExpenseApprovalTask
        {
            Attempt = attempt,
            StepType = ExpenseApprovalStepType.Finance,
            Sequence = 2,
            RequiredPermission = AppPermissionNames.CanApproveReimbursement,
            Status = ExpenseApprovalTaskStatus.Waiting
        });
        var previous = claim.BusinessStatus;
        claim.BusinessStatus = ExpenseClaimBusinessStatus.ProjectApproval;
        claim.ApprovalStatus = ExpenseApprovalStatus.Pending;
        claim.InvoiceComplianceStatus = ExpenseInvoiceComplianceStatus.Compliant;
        claim.UpdateTime = DateTime.UtcNow;
        AppendStatus(claim, previous, claim.BusinessStatus, "Invoice recognition completed; submitted for project approval.");
        auditService.Append("ExpenseClaim", claim.Id.ToString(), "AutomaticallyPromotedAfterInvoiceRecognition", null, metadata: new { claim.ClaimNo, ProjectCount = projects.Length });
        outboxService.Enqueue("ExpenseClaimInvoiceRecognitionCompleted", new { claim.Id, claim.ClaimNo });
    }

    private void ReturnClaim(ExpenseClaim claim, IReadOnlyCollection<ExpenseInvoiceValidationIssue> issues)
    {
        foreach (var task in claim.ApprovalTasks.Where(task => task.Status is ExpenseApprovalTaskStatus.Pending or ExpenseApprovalTaskStatus.Waiting))
            task.Status = ExpenseApprovalTaskStatus.Cancelled;
        var orderedIssues = issues.OrderBy(issue => issue.ExpenseItemId).ThenBy(issue => issue.FailureCode).ToArray();
        dbContext.ExpenseInvoiceValidationIssues.AddRange(orderedIssues);
        var previous = claim.BusinessStatus;
        claim.BusinessStatus = ExpenseClaimBusinessStatus.Returned;
        claim.ApprovalStatus = ExpenseApprovalStatus.Returned;
        claim.InvoiceComplianceStatus = ExpenseInvoiceComplianceStatus.Pending;
        claim.UpdateTime = DateTime.UtcNow;
        AppendStatus(claim, previous, claim.BusinessStatus, $"Automatic invoice validation returned this claim; {orderedIssues.Length} item issue(s) require correction.");
        auditService.Append("ExpenseClaim", claim.Id.ToString(), "AutomaticInvoiceValidationReturned", null, metadata: new
        {
            claim.ClaimNo,
            Issues = orderedIssues.Select(issue => new
            {
                issue.ExpenseItemId,
                issue.InvoiceDocumentId,
                issue.FailureCode,
                issue.FileName,
                issue.ExpectedAmount,
                issue.RecognizedAmount,
                issue.Currency
            })
        });
        outboxService.Enqueue("AutomaticInvoiceValidationReturned", new
        {
            claim.Id,
            claim.ClaimNo,
            Issues = orderedIssues.Select(issue => new
            {
                issue.ExpenseItemId,
                issue.InvoiceDocumentId,
                issue.FailureCode,
                issue.FileName,
                issue.ExpectedAmount,
                issue.RecognizedAmount,
                issue.Currency
            })
        });
    }

    private static void AppendStatus(ExpenseClaim claim, ExpenseClaimBusinessStatus from, ExpenseClaimBusinessStatus to, string reason) =>
        claim.StatusHistory.Add(new ExpenseClaimStatusHistory
        {
            FromStatus = from,
            ToStatus = to,
            ActorDisplayName = "System",
            Reason = reason
        });

    private static string EffectivePayeeId(ExpenseItem item, string submitterId)
    {
        if (item.PaidById != null) return item.PaidById;
        if (!string.IsNullOrWhiteSpace(item.PaidByDisplayName))
            throw new InvalidOperationException("A recorded reimbursement payer no longer exists. Return the claim and explicitly reassign its expense items.");
        return submitterId;
    }

    private static string Normalize(string value) => new(value.Normalize(NormalizationForm.FormKC)
        .Where(char.IsLetterOrDigit).Select(char.ToUpperInvariant).ToArray());
}
