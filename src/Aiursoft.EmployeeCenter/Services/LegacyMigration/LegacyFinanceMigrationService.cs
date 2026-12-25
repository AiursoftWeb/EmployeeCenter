using System.Text.Json;
using Aiursoft.EmployeeCenter.Entities;
using Aiursoft.EmployeeCenter.Services.Auditing;
using Aiursoft.EmployeeCenter.Services.Messaging;
using Aiursoft.Scanner.Abstractions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Aiursoft.EmployeeCenter.Services.LegacyMigration;

public class LegacyFinanceMigrationService(
    EmployeeCenterDbContext dbContext,
    LegacyCutoverPolicy cutoverPolicy,
    LegacyAttachmentRegistrar attachmentRegistrar,
    AuditService auditService,
    OutboxService outboxService) : IScopedDependency
{
    private const string SourceSystem = "EmployeeCenterLegacy";

    public async Task<LegacyMigrationRunResult> RunAsync(
        LegacyMigrationRunRequest request,
        User actor,
        CancellationToken cancellationToken = default)
    {
        if (request.BatchSize is < 1 or > 500)
            throw new ArgumentOutOfRangeException(nameof(request.BatchSize), "Batch size must be between 1 and 500.");
        if (request.LegacyIds?.Distinct().Count() > request.BatchSize)
            throw new ArgumentException("The number of explicit legacy IDs must not exceed BatchSize.", nameof(request.LegacyIds));
        if (request.Mode == LegacyMigrationMode.Apply)
            await cutoverPolicy.RequireApplyFreezeAsync(request.SourceKind);
        else if (!await cutoverPolicy.IsMigrationEnabledAsync())
            throw new InvalidOperationException("Legacy finance migration is disabled.");

        var sourceWritesEnabled = await cutoverPolicy.AreWritesEnabledAsync(request.SourceKind);
        var (mappingVersion, configHash, safeSummary) = ValidateAndDescribeRequest(request);
        if (System.Text.Encoding.UTF8.GetByteCount(safeSummary) > LegacyMigrationJson.MaxInputBytes)
            throw new ArgumentException("The migration configuration summary must not exceed 1 MiB.");
        var evidenceConfigHash = ComputeEvidenceConfigHash(request);
        var evidence = request.Mode == LegacyMigrationMode.Apply
            ? await LoadAttachmentEvidenceAsync(request, mappingVersion, evidenceConfigHash, cancellationToken)
            : new Dictionary<string, IReadOnlyDictionary<string, string>>();
        var executionLease = Guid.NewGuid();
        var batch = new LegacyMigrationBatch
        {
            SourceKind = request.SourceKind,
            Mode = request.Mode,
            Status = LegacyMigrationBatchStatus.Running,
            ExecutionLease = executionLease,
            StartedAt = DateTime.UtcNow,
            Cursor = request.Cursor?.ToString(),
            OperatorId = actor.Id,
            OperatorDisplayName = actor.DisplayName,
            MappingVersion = mappingVersion,
            ConfigHash = configHash,
            EvidenceConfigHash = evidenceConfigHash,
            SafeConfigSummaryJson = safeSummary,
            WarningCount = request.Mode == LegacyMigrationMode.DryRun && sourceWritesEnabled ? 1 : 0
        };
        dbContext.LegacyMigrationBatches.Add(batch);
        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
            dbContext.Entry(batch).State = EntityState.Detached;
            (int Payments, int ProjectCosts, int LedgerTransactions)? sideEffectsBefore = request.Mode == LegacyMigrationMode.Apply
                ? await CaptureSideEffectsAsync(cancellationToken)
                : null;
            var results = request.SourceKind == LegacyMigrationSourceKind.Reimbursement
                ? await RunReimbursementsAsync(batch, executionLease, request, actor, evidence, cancellationToken)
                : await RunCollectionsAsync(batch, executionLease, request, actor, evidence, cancellationToken);
            (int Payments, int ProjectCosts, int LedgerTransactions)? sideEffectsAfter = request.Mode == LegacyMigrationMode.Apply
                ? await CaptureSideEffectsAsync(cancellationToken)
                : null;
            dbContext.ChangeTracker.Clear();
            var persistedBatch = await dbContext.LegacyMigrationBatches.SingleAsync(item => item.Id == batch.Id, cancellationToken);
            EnsureLease(persistedBatch, executionLease);
        persistedBatch.EndedAt = DateTime.UtcNow;
        persistedBatch.ExecutionLease = null;
        persistedBatch.Status = persistedBatch.FailedCount > 0
            ? LegacyMigrationBatchStatus.CompletedWithFailures
            : LegacyMigrationBatchStatus.Completed;
        persistedBatch.UpdateTime = DateTime.UtcNow;
        batch = persistedBatch;
        var report = await ReconcileAsync(batch.Id, cancellationToken);
        var sideEffectErrors = sideEffectsBefore != null && sideEffectsAfter != sideEffectsBefore
            ? new[] { "Payment/Ledger/ProjectCost counts changed during migration apply." }
            : [];
        if (sideEffectErrors.Length > 0) report = report with { InvariantErrors = report.InvariantErrors.Concat(sideEffectErrors).ToList() };
        batch.ReconciliationJson = LegacyMigrationHashing.SafeJson(report);
        foreach (var invariantError in report.InvariantErrors)
        {
            dbContext.LegacyMigrationFailures.Add(new LegacyMigrationFailure
            {
                BatchId = batch.Id,
                SourceSystem = SourceSystem,
                SourceType = batch.SourceKind.ToString(),
                LegacyId = "batch",
                Stage = LegacyMigrationStage.Reconciliation,
                ErrorCode = "TARGET_INVARIANT_FAILED",
                SanitizedDetail = Sanitize(invariantError),
                Retryable = false
            });
            batch.FailedCount++;
        }
        if (report.InvariantErrors.Count > 0) batch.Status = LegacyMigrationBatchStatus.CompletedWithFailures;
        auditService.Append("LegacyMigrationBatch", batch.Id.ToString(), "Completed", actor, metadata: new
        {
            batch.SourceKind,
            batch.Mode,
            batch.ProcessedCount,
            batch.SucceededCount,
            batch.SkippedCount,
            batch.FailedCount,
            batch.WarningCount
        }, correlationId: batch.Id.ToString());
        outboxService.Enqueue("LegacyFinanceMigrationCompleted", new
        {
            BatchId = batch.Id,
            batch.SourceKind,
            batch.Mode,
            batch.SucceededCount,
            batch.SkippedCount,
            batch.FailedCount
        }, batch.Id.ToString());
            await dbContext.SaveChangesAsync(cancellationToken);
            return new LegacyMigrationRunResult(batch.Id, results);
        }
        catch (Exception exception)
        {
            await MarkBatchFailedAsync(batch.Id, exception);
            throw;
        }
    }

    public async Task AbandonBatchAsync(Guid batchId, User actor, CancellationToken cancellationToken = default)
    {
        var batch = await dbContext.LegacyMigrationBatches.SingleOrDefaultAsync(item => item.Id == batchId, cancellationToken)
            ?? throw new KeyNotFoundException("Migration batch not found.");
        if (batch.Status is not (LegacyMigrationBatchStatus.Created or LegacyMigrationBatchStatus.Running))
            throw new InvalidOperationException("Only an unfinished migration batch can be abandoned.");
        batch.Status = LegacyMigrationBatchStatus.Abandoned;
        batch.ExecutionLease = null;
        batch.LeaseRevokedAt = DateTime.UtcNow;
        batch.LeaseRevokedById = actor.Id;
        batch.LeaseRevokedByDisplayName = actor.DisplayName;
        batch.TerminalReason = "Batch abandoned by an authorized operator.";
        batch.EndedAt = DateTime.UtcNow;
        batch.UpdateTime = DateTime.UtcNow;
        batch.ReconciliationJson = LegacyMigrationHashing.SafeJson(new { Error = batch.TerminalReason, GeneratedAt = DateTime.UtcNow });
        auditService.Append("LegacyMigrationBatch", batch.Id.ToString(), "Abandoned", actor, correlationId: batch.Id.ToString());
        await dbContext.SaveChangesAsync(cancellationToken);
    }

    private async Task MarkBatchFailedAsync(Guid batchId, Exception exception)
    {
        try
        {
            dbContext.ChangeTracker.Clear();
            var batch = await dbContext.LegacyMigrationBatches.SingleOrDefaultAsync(item => item.Id == batchId, CancellationToken.None);
            if (batch == null || batch.Status is not (LegacyMigrationBatchStatus.Created or LegacyMigrationBatchStatus.Running)) return;
            batch.Status = LegacyMigrationBatchStatus.Failed;
            batch.ExecutionLease = null;
            batch.LeaseRevokedAt = DateTime.UtcNow;
            batch.TerminalReason = exception is OperationCanceledException ? "Migration execution was cancelled." : Sanitize(exception.Message);
            batch.EndedAt = DateTime.UtcNow;
            batch.UpdateTime = DateTime.UtcNow;
            batch.ReconciliationJson = LegacyMigrationHashing.SafeJson(new
            {
                Error = Sanitize(exception is OperationCanceledException ? "Migration execution was cancelled." : exception.Message),
                GeneratedAt = DateTime.UtcNow
            });
            await dbContext.SaveChangesAsync(CancellationToken.None);
        }
        catch (Exception cleanupException)
        {
            System.Diagnostics.Debug.WriteLine($"Failed to mark migration batch terminal: {cleanupException.GetType().Name}");
        }
    }

    public async Task<LegacyReconciliationReport> ReconcileAsync(Guid batchId, CancellationToken cancellationToken = default)
    {
        var batch = await dbContext.LegacyMigrationBatches.AsNoTracking()
            .SingleOrDefaultAsync(item => item.Id == batchId, cancellationToken)
            ?? throw new KeyNotFoundException("Migration batch not found.");
        var records = await dbContext.LegacyMigrationRecords.AsNoTracking()
            .Where(record => record.BatchId == batchId).ToListAsync(cancellationToken);
        var legacyIds = records.Select(record => record.LegacyId).Distinct().ToList();
        var errors = new List<string>();
        List<LegacyReconciliationBucket> source;
        List<LegacyReconciliationBucket> target;

        if (batch.SourceKind == LegacyMigrationSourceKind.Reimbursement)
        {
            var legacyRows = await dbContext.Reimbursements.AsNoTracking()
                .Where(item => legacyIds.Contains(item.Id.ToString())).ToListAsync(cancellationToken);
            source = legacyRows.GroupBy(item => new { Status = item.Status.ToString(), item.Currency })
                .Select(group => new LegacyReconciliationBucket(group.Key.Status, group.Key.Currency, group.Count(), group.Sum(item => item.Amount))).ToList();
            var claims = await dbContext.ExpenseClaims.AsNoTracking()
                .Include(claim => claim.Items).ThenInclude(item => item.CostAllocations)
                .Where(claim => claim.LegacySource == SourceSystem && legacyIds.Contains(claim.LegacyId!)).ToListAsync(cancellationToken);
            target = claims.GroupBy(item => new { Status = item.BusinessStatus.ToString(), Currency = item.ClaimCurrency })
                .Select(group => new LegacyReconciliationBucket(group.Key.Status, group.Key.Currency, group.Count(), group.Sum(item => item.SubmittedTotal ?? 0))).ToList();
            var duplicateClaimIds = await dbContext.ExpenseClaims.AsNoTracking()
                .Where(claim => claim.LegacySource == SourceSystem && claim.LegacyId != null)
                .GroupBy(claim => claim.LegacyId!).Where(group => group.Count() > 1).Select(group => group.Key).ToListAsync(cancellationToken);
            errors.AddRange(duplicateClaimIds.Select(id => $"Duplicate expense legacy identity {id}."));
            foreach (var claim in claims)
            {
                if (await dbContext.Payments.AsNoTracking().AnyAsync(payment => payment.ExpenseClaimId == claim.Id, cancellationToken))
                    errors.Add($"ExpenseClaim {claim.Id}: migration unexpectedly has a Payment side effect.");
                var activeItems = claim.Items.Where(item => !item.IsDeleted).ToList();
                if (activeItems.Count != 1 || claim.SubmittedTotal != activeItems.Sum(item => item.ReimbursableAmount))
                    errors.Add($"ExpenseClaim {claim.Id}: claim/item amount mismatch.");
                foreach (var item in activeItems.Where(item => item.CostObjectId == null && item.CostAllocations.Sum(allocation => allocation.Amount) != item.ReimbursableAmount))
                    errors.Add($"ExpenseClaim {claim.Id}: historical ownership record mismatch.");
                if (await dbContext.ProjectCosts.AsNoTracking().AnyAsync(cost => cost.SourceId == claim.Id.ToString(), cancellationToken))
                    errors.Add($"ExpenseClaim {claim.Id}: migration unexpectedly has a ProjectCost side effect.");
            }
        }
        else
        {
            var legacyRows = await dbContext.CollectionRecords.AsNoTracking().Include(item => item.Channel)
                .Where(item => legacyIds.Contains(item.Id.ToString())).ToListAsync(cancellationToken);
            var exponents = await ReadCollectionExponentsAsync(batch.SafeConfigSummaryJson, cancellationToken);
            source = legacyRows.GroupBy(item => new { Status = item.Status.ToString(), Currency = item.Channel!.Currency })
                .Select(group => new LegacyReconciliationBucket(group.Key.Status, group.Key.Currency, group.Count(),
                    group.Sum(item => ConvertMinor(item.ExpectedAmount, exponents.GetValueOrDefault(item.Id, 2))))).ToList();
            var duplicateReceivableIds = await dbContext.Receivables.AsNoTracking()
                .Where(item => item.LegacySource == SourceSystem && item.LegacyId != null)
                .GroupBy(item => item.LegacyId!).Where(group => group.Count() > 1).Select(group => group.Key).ToListAsync(cancellationToken);
            var duplicateReceiptIds = await dbContext.Receipts.AsNoTracking()
                .Where(item => item.LegacySource == SourceSystem && item.LegacyId != null)
                .GroupBy(item => item.LegacyId!).Where(group => group.Count() > 1).Select(group => group.Key).ToListAsync(cancellationToken);
            errors.AddRange(duplicateReceivableIds.Select(id => $"Duplicate receivable legacy identity {id}."));
            errors.AddRange(duplicateReceiptIds.Select(id => $"Duplicate receipt legacy identity {id}."));
            var receivables = await dbContext.Receivables.AsNoTracking()
                .Where(item => item.LegacySource == SourceSystem && legacyIds.Contains(item.LegacyId!)).ToListAsync(cancellationToken);
            target = receivables.GroupBy(item => new { Status = item.Status.ToString(), item.Currency })
                .Select(group => new LegacyReconciliationBucket(group.Key.Status, group.Key.Currency, group.Count(), group.Sum(item => item.OriginalAmount))).ToList();
            var receipts = await dbContext.Receipts.AsNoTracking().Include(item => item.Allocations)
                .Where(item => item.LegacySource == SourceSystem && legacyIds.Contains(item.LegacyId!)).ToListAsync(cancellationToken);
            foreach (var receivable in receivables)
            {
                var relationshipsValid = await dbContext.Receivables.AsNoTracking().AnyAsync(item => item.Id == receivable.Id &&
                    item.Project!.CustomerId == item.CustomerId && item.SalesInvoice!.CustomerId == item.CustomerId &&
                    item.SalesInvoice.SalesContract!.ProjectId == item.ProjectId &&
                    item.SalesInvoice.SellerCompanyEntityId == item.Project.OwningCompanyEntityId &&
                    item.SalesInvoice.Currency == item.Currency && item.Project.Currency == item.Currency, cancellationToken);
                if (!relationshipsValid) errors.Add($"Receivable {receivable.Id}: cross-company/customer/project/currency relationship mismatch.");
            }
            foreach (var receipt in receipts)
            {
                var relationshipsValid = await dbContext.Receipts.AsNoTracking().AnyAsync(item => item.Id == receipt.Id &&
                    item.FinanceAccount!.CompanyEntityId == item.CompanyEntityId && item.FinanceAccount.Currency == item.Currency &&
                    item.FinanceAccount.AccountType == FinanceAccountType.Asset && item.CustomerId != null, cancellationToken);
                if (!relationshipsValid) errors.Add($"Receipt {receipt.Id}: company/customer/account/currency relationship mismatch.");
                if (receipt.LedgerTransactionId.HasValue) errors.Add($"Receipt {receipt.Id}: migration unexpectedly associated a Ledger transaction.");
            }
            var receivableIds = receivables.Select(item => item.Id).ToList();
            var activeSums = await dbContext.ReceiptAllocations.AsNoTracking()
                .Where(item => receivableIds.Contains(item.ReceivableId) && item.Status == ReceiptAllocationStatus.Active)
                .GroupBy(item => item.ReceivableId).Select(group => new { Id = group.Key, Amount = group.Sum(item => item.Amount) })
                .ToDictionaryAsync(item => item.Id, item => item.Amount, cancellationToken);
            foreach (var receipt in receipts.Where(item => item.Allocations.Where(allocation => allocation.Status == ReceiptAllocationStatus.Active).Sum(allocation => allocation.Amount) > item.Amount))
                errors.Add($"Receipt {receipt.Id}: allocations exceed receipt amount.");
            foreach (var receivable in receivables.Where(item => item.SettledAmount != activeSums.GetValueOrDefault(item.Id)))
                errors.Add($"Receivable {receivable.Id}: settled amount differs from active allocations.");
        }

        var missing = await dbContext.LegacyMigrationFailures.AsNoTracking().CountAsync(item =>
            item.BatchId == batchId && item.ErrorCode == "ATTACHMENT_MISSING", cancellationToken);
        var unresolved = await dbContext.LegacyMigrationFailures.AsNoTracking().CountAsync(item =>
            item.BatchId == batchId && (item.Stage == LegacyMigrationStage.Mapping || item.Stage == LegacyMigrationStage.Validation), cancellationToken);
        return new LegacyReconciliationReport(batchId, batch.SourceKind, source, target,
            records.Count(item => item.Outcome == LegacyMigrationOutcome.Succeeded),
            records.Count(item => item.Outcome == LegacyMigrationOutcome.Skipped),
            records.Count(item => item.Outcome is LegacyMigrationOutcome.Failed or LegacyMigrationOutcome.Conflict),
            records.Count(item => !string.IsNullOrWhiteSpace(item.WarningSummary)), missing, unresolved, errors, DateTime.UtcNow);
    }

    public async Task<LegacyReconciliationReport> ReconcileForFinalizationAsync(
        LegacyMigrationSourceKind sourceKind,
        bool persistReport = true,
        CancellationToken cancellationToken = default)
    {
        await cutoverPolicy.RequireApplyFreezeAsync(sourceKind);
        var batch = await dbContext.LegacyMigrationBatches.AsNoTracking()
            .Where(item => item.SourceKind == sourceKind && item.Mode == LegacyMigrationMode.Apply)
            .OrderByDescending(item => item.CreationTime).FirstOrDefaultAsync(cancellationToken);
        var sourceType = sourceKind == LegacyMigrationSourceKind.Reimbursement ? "Reimbursement" : "CollectionRecord";
        var hasAnyState = sourceKind == LegacyMigrationSourceKind.Reimbursement
            ? await dbContext.Reimbursements.AnyAsync(cancellationToken) || await dbContext.ExpenseClaims.AnyAsync(item => item.LegacySource == SourceSystem, cancellationToken)
            : await dbContext.CollectionRecords.AnyAsync(cancellationToken) || await dbContext.Receivables.AnyAsync(item => item.LegacySource == SourceSystem, cancellationToken) ||
              await dbContext.Receipts.AnyAsync(item => item.LegacySource == SourceSystem, cancellationToken);
        hasAnyState = hasAnyState || await dbContext.LegacyMigrationRecords.AnyAsync(item => item.SourceSystem == SourceSystem && item.SourceType == sourceType, cancellationToken) ||
            await dbContext.LegacyMigrationFailures.AnyAsync(item => item.SourceSystem == SourceSystem && item.SourceType == sourceType, cancellationToken);
        if (batch == null && hasAnyState)
            throw new KeyNotFoundException("At least one apply batch is required before final cutover.");
        var report = batch == null
            ? new LegacyReconciliationReport(Guid.Empty, sourceKind, [], [], 0, 0, 0, 0, 0, 0, [], DateTime.UtcNow)
            : await ReconcileAsync(batch.Id, cancellationToken);
        var errors = report.InvariantErrors.ToList();
        var successfulRecords = await dbContext.LegacyMigrationRecords.AsNoTracking()
            .Where(record => record.SourceSystem == SourceSystem && record.SourceType == sourceType &&
                record.Mode == LegacyMigrationMode.Apply && record.Outcome == LegacyMigrationOutcome.Succeeded)
            .ToListAsync(cancellationToken);
        var successfulBatchIds = successfulRecords.Select(record => record.BatchId).Distinct().ToList();
        var successfulBatches = await dbContext.LegacyMigrationBatches.AsNoTracking()
            .Where(item => successfulBatchIds.Contains(item.Id))
            .ToDictionaryAsync(item => item.Id, cancellationToken);
        var allRecords = await dbContext.LegacyMigrationRecords.AsNoTracking()
            .Where(record => record.SourceSystem == SourceSystem && record.SourceType == sourceType)
            .ToListAsync(cancellationToken);
        var nonTerminalBatchCount = await dbContext.LegacyMigrationBatches.AsNoTracking().CountAsync(item =>
            item.SourceKind == sourceKind && item.Mode == LegacyMigrationMode.Apply &&
            (item.Status == LegacyMigrationBatchStatus.Created || item.Status == LegacyMigrationBatchStatus.Running), cancellationToken);
        if (nonTerminalBatchCount > 0) errors.Add($"{sourceType}: {nonTerminalBatchCount} non-terminal apply batch(es) remain.");
        var successById = successfulRecords.GroupBy(record => record.LegacyId).ToDictionary(group => group.Key, group => group.ToList());
        var successfulIds = successfulRecords.Select(record => record.LegacyId).ToHashSet(StringComparer.Ordinal);
        var targetIds = sourceKind == LegacyMigrationSourceKind.Reimbursement
            ? await dbContext.ExpenseClaims.AsNoTracking().Where(item => item.LegacySource == SourceSystem && item.LegacyId != null)
                .Select(item => item.LegacyId!).ToListAsync(cancellationToken)
            : await dbContext.Receivables.AsNoTracking().Where(item => item.LegacySource == SourceSystem && item.LegacyId != null)
                .Select(item => item.LegacyId!).ToListAsync(cancellationToken);
        var sourceIds = sourceKind == LegacyMigrationSourceKind.Reimbursement
            ? (await dbContext.Reimbursements.AsNoTracking().Select(item => item.Id).ToListAsync(cancellationToken)).Select(id => id.ToString()).ToHashSet(StringComparer.Ordinal)
            : (await dbContext.CollectionRecords.AsNoTracking().Select(item => item.Id).ToListAsync(cancellationToken)).Select(id => id.ToString()).ToHashSet(StringComparer.Ordinal);
        AddIdentitySetErrors(sourceType, sourceIds, successfulIds, targetIds, errors);
        if (sourceKind == LegacyMigrationSourceKind.CollectionRecord)
        {
            var receiptIds = await dbContext.Receipts.AsNoTracking().Where(item => item.LegacySource == SourceSystem && item.LegacyId != null)
                .Select(item => item.LegacyId!).ToListAsync(cancellationToken);
            foreach (var duplicate in receiptIds.GroupBy(id => id).Where(group => group.Count() > 1).Select(group => group.Key))
                errors.Add($"CollectionRecord {duplicate}: multiple migrated Receipt targets exist.");
            foreach (var id in receiptIds.Except(sourceIds)) errors.Add($"CollectionRecord {id}: migrated Receipt has no current source.");
            foreach (var id in receiptIds.Except(successfulIds)) errors.Add($"CollectionRecord {id}: migrated Receipt has no authoritative successful apply record.");
        }
        List<LegacyReconciliationBucket> source;
        List<LegacyReconciliationBucket> target;

        if (sourceKind == LegacyMigrationSourceKind.Reimbursement)
        {
            var rows = await dbContext.Reimbursements.AsNoTracking().Include(item => item.Submitter).Include(item => item.ReviewedBy)
                .OrderBy(item => item.Id).ToListAsync(cancellationToken);
            source = rows.GroupBy(item => new { Status = MappedReimbursementStatus(item.Status), Currency = NormalizeCurrency(item.Currency) })
                .Select(group => new LegacyReconciliationBucket(group.Key.Status, group.Key.Currency, group.Count(), group.Sum(item => item.Amount))).ToList();
            var validIds = new List<string>();
            foreach (var row in rows)
            {
                var id = row.Id.ToString();
                var fingerprint = FingerprintReimbursement(row);
                if (!successById.TryGetValue(id, out var records) || records.Count != 1)
                {
                    errors.Add($"Reimbursement {id}: expected exactly one successful apply record; found {records?.Count ?? 0}.");
                    continue;
                }
                var record = records[0];
                if (record.SourceFingerprint != fingerprint || record.SuccessfulIdentity != StableSuccessfulIdentity(record) ||
                    !successfulBatches.TryGetValue(record.BatchId, out var sourceBatch) ||
                    record.ConfigHash != sourceBatch.ConfigHash || record.MappingVersion != sourceBatch.MappingVersion ||
                    record.TargetType != "ExpenseClaim" || !Guid.TryParse(record.TargetId, out var targetId))
                {
                    errors.Add($"Reimbursement {id}: successful fingerprint/config identity or target mapping is not current and valid.");
                    continue;
                }
                var claim = await dbContext.ExpenseClaims.AsNoTracking().Include(item => item.Items).ThenInclude(item => item.CostAllocations)
                    .SingleOrDefaultAsync(item => item.Id == targetId && item.LegacySource == SourceSystem && item.LegacyId == id, cancellationToken);
                if (claim == null || !TryReadReimbursementMapping(sourceBatch.SafeConfigSummaryJson, row.Category, out var costObjectId, out var category) ||
                    claim.Items.Count(item => !item.IsDeleted) != 1 || claim.Items.Single(item => !item.IsDeleted).CategoryCode != category ||
                    claim.Items.Single(item => !item.IsDeleted).CostObjectId != costObjectId)
                {
                    errors.Add($"Reimbursement {id}: target does not match its successful configuration mapping.");
                    continue;
                }
                var activeItem = claim.Items.Single(item => !item.IsDeleted);
                var costObject = await dbContext.CostObjects.AsNoTracking().Include(item => item.Project)
                    .SingleOrDefaultAsync(item => item.Id == costObjectId, cancellationToken);
                MapReimbursementStatus(row, out var expectedBusiness, out var expectedApproval, out var expectedPayment, []);
                var expectedCurrency = NormalizeCurrency(row.Currency);
                var expectedApproved = row.Status is ReimbursementStatus.Acknowledged or ReimbursementStatus.Reimbursed ? row.Amount : (decimal?)null;
                DateTime? expectedSubmittedAt = row.Status == ReimbursementStatus.Draft ? null : row.SubmittedAt;
                var expectedApprovedAt = row.Status is ReimbursementStatus.Acknowledged or ReimbursementStatus.Reimbursed ? row.ReviewedAt : null;
                var expectedPaidAt = row.Status == ReimbursementStatus.Reimbursed ? row.ReviewedAt : null;
                var expectedPaidBy = row.Status == ReimbursementStatus.Reimbursed ? row.ReviewedById : null;
                if (claim.SubmitterId != row.SubmitterId || claim.SubmitterDisplayName != Truncate(row.Submitter!.DisplayName, 100))
                    errors.Add($"Reimbursement {id}: submitter identity or display snapshot differs from canonical projection.");
                if (claim.ClaimNo != StableNumber("LEG-EXP", id, 30) || claim.Title != Truncate(row.Purpose, 200) ||
                    claim.Purpose != Truncate(Compose(row.Purpose, row.SupportingEmail), 1000) || claim.LegacySource != SourceSystem || claim.LegacyId != id)
                    errors.Add($"Reimbursement {id}: claim number, title, purpose, or legacy identity differs from canonical projection.");
                if (claim.SubmittedTotal != row.Amount || claim.ApprovedTotal != expectedApproved ||
                    activeItem.OriginalAmount != row.Amount || activeItem.ReimbursableAmount != row.Amount || activeItem.ApprovedAmount != expectedApproved ||
                    activeItem.CostObjectId != costObjectId)
                    errors.Add($"Reimbursement {id}: submitted, approved, item, or allocation amounts differ from canonical projection.");
                if (activeItem.Sequence != 1 || activeItem.ExpenseDate != row.ExpenseTime || activeItem.CategoryCode != Truncate(category, 50) ||
                    activeItem.Description != Truncate(Compose(row.Purpose, row.SupportingEmail, row.InvoiceSourceUrl), 500) || activeItem.Merchant != null ||
                    activeItem.PaymentMethod != null || activeItem.ExchangeRate != 1 || activeItem.OriginalCurrency != expectedCurrency ||
                    activeItem.PaidById != row.SubmitterId || activeItem.PaidByDisplayName != Truncate(row.Submitter.DisplayName, 100))
                    errors.Add($"Reimbursement {id}: item date/category/description/payment fields differ from canonical projection.");
                if (claim.BusinessStatus != expectedBusiness || claim.ApprovalStatus != expectedApproval ||
                    claim.InvoiceComplianceStatus != ExpenseInvoiceComplianceStatus.NotChecked || claim.PaymentStatus != expectedPayment)
                    errors.Add($"Reimbursement {id}: business, approval, invoice, or payment status differs from canonical projection.");
                if (claim.SubmittedAt != expectedSubmittedAt || claim.ApprovedAt != expectedApprovedAt || claim.PaidAt != expectedPaidAt ||
                    claim.PaidById != expectedPaidBy || claim.FinanceComment != Truncate(row.Comment, 500))
                    errors.Add($"Reimbursement {id}: submitted/approved/paid timestamps, paid-by, or finance comment differs from canonical projection.");
                if (!string.Equals(claim.ClaimCurrency, expectedCurrency, StringComparison.Ordinal) ||
                    costObject == null || costObject.CompanyEntityId != claim.CompanyEntityId || costObject.Project?.OwningCompanyEntityId != claim.CompanyEntityId ||
                    !string.Equals(costObject.Currency, claim.ClaimCurrency, StringComparison.Ordinal) ||
                    !string.Equals(costObject.Project?.Currency, claim.ClaimCurrency, StringComparison.Ordinal))
                    errors.Add($"Reimbursement {id}: currency, company, or project mapping is inconsistent.");
                if (await dbContext.ExpenseApprovalTasks.AsNoTracking().AnyAsync(task => task.ExpenseClaimId == claim.Id, cancellationToken))
                    errors.Add($"Reimbursement {id}: imported target has forbidden approval tasks.");
                if (await dbContext.Payments.AsNoTracking().AnyAsync(payment => payment.ExpenseClaimId == claim.Id, cancellationToken) ||
                    await dbContext.ProjectCosts.AsNoTracking().AnyAsync(cost => cost.SourceId == claim.Id.ToString(), cancellationToken))
                    errors.Add($"Reimbursement {id}: imported target has a forbidden Payment or ProjectCost side effect.");
                var attachmentErrors = await ValidateRequiredAttachmentsAsync(row, claim.Id, sourceBatch.SafeConfigSummaryJson, cancellationToken);
                if (attachmentErrors.Count > 0) errors.AddRange(attachmentErrors.Select(error => $"Reimbursement {id}: required attachment integrity failed ({error})."));
                validIds.Add(id);
            }
            var claims = await dbContext.ExpenseClaims.AsNoTracking()
                .Where(item => item.LegacySource == SourceSystem && validIds.Contains(item.LegacyId!)).ToListAsync(cancellationToken);
            target = claims.GroupBy(item => new { Status = item.BusinessStatus.ToString(), Currency = item.ClaimCurrency })
                .Select(group => new LegacyReconciliationBucket(group.Key.Status, group.Key.Currency, group.Count(), group.Sum(item => item.SubmittedTotal ?? 0))).ToList();
            if (claims.Count != rows.Count || claims.Sum(item => item.SubmittedTotal ?? 0) != rows.Sum(item => item.Amount))
                errors.Add("Reimbursement source-target count or decimal total does not match.");
            CompareBuckets(source, target, "Reimbursement", errors);
        }
        else
        {
            var rows = await dbContext.CollectionRecords.AsNoTracking().Include(item => item.Channel)
                .OrderBy(item => item.Id).ToListAsync(cancellationToken);
            var validIds = new List<string>();
            var amounts = new Dictionary<string, decimal>();
            foreach (var row in rows)
            {
                var id = row.Id.ToString();
                if (!successById.TryGetValue(id, out var records) || records.Count != 1)
                {
                    errors.Add($"CollectionRecord {id}: expected exactly one successful apply record; found {records?.Count ?? 0}.");
                    continue;
                }
                var record = records[0];
                if (!successfulBatches.TryGetValue(record.BatchId, out var sourceBatch) ||
                    !TryReadCollectionMapping(sourceBatch.SafeConfigSummaryJson, row.Id, out var mapping) ||
                    record.SourceFingerprint != FingerprintCollection(row) || record.ConfigHash != sourceBatch.ConfigHash ||
                    record.MappingVersion != sourceBatch.MappingVersion || record.SuccessfulIdentity != StableSuccessfulIdentity(record) || record.TargetType != "Receivable" ||
                    !Guid.TryParse(record.TargetId, out var targetId))
                {
                    errors.Add($"CollectionRecord {id}: successful fingerprint/config identity or target mapping is not current and valid.");
                    continue;
                }
                var mappedTarget = await dbContext.Receivables.AsNoTracking().Include(item => item.SalesInvoice).ThenInclude(item => item!.SalesContract)
                    .SingleOrDefaultAsync(item => item.Id == targetId && item.LegacySource == SourceSystem && item.LegacyId == id, cancellationToken);
                if (mappedTarget == null || mappedTarget.SalesInvoiceId != mapping.SalesInvoiceId || mappedTarget.CustomerId != mapping.CustomerId ||
                    mappedTarget.ProjectId != mapping.ProjectId || mappedTarget.SalesInvoice?.SellerCompanyEntityId != mapping.CompanyEntityId ||
                    (await dbContext.Receipts.AsNoTracking().Where(item => item.LegacySource == SourceSystem && item.LegacyId == id)
                        .AnyAsync(item => item.FinanceAccountId != mapping.FinanceAccountId || item.CompanyEntityId != mapping.CompanyEntityId, cancellationToken)))
                {
                    errors.Add($"CollectionRecord {id}: target does not match its successful configuration mapping.");
                    continue;
                }
                var expected = ConvertMinor(row.ExpectedAmount, mapping.CurrencyExponent);
                var actual = ConvertMinor(row.ActualAmount, mapping.CurrencyExponent);
                var receipts = await dbContext.Receipts.AsNoTracking().Include(item => item.Allocations)
                    .Where(item => item.LegacySource == SourceSystem && item.LegacyId == id).ToListAsync(cancellationToken);
                var financialErrors = await ValidateCollectionTargetAsync(row, mapping, sourceBatch.OperatorId,
                    sourceBatch.OperatorDisplayName, mappedTarget, receipts, expected, actual, cancellationToken);
                errors.AddRange(financialErrors.Select(error => $"CollectionRecord {id}: {error}"));
                var attachmentErrors = await ValidateRequiredAttachmentsAsync(row, mappedTarget.Id,
                    receipts.SingleOrDefault()?.Id, sourceBatch.SafeConfigSummaryJson, cancellationToken);
                if (attachmentErrors.Count > 0) errors.AddRange(attachmentErrors.Select(error => $"CollectionRecord {id}: required attachment integrity failed ({error})."));
                validIds.Add(id);
                amounts[id] = expected;
            }
            source = rows.GroupBy(item => new { Status = MappedCollectionStatus(item.Status), Currency = NormalizeCurrency(item.Channel?.Currency ?? string.Empty) })
                .Select(group => new LegacyReconciliationBucket(group.Key.Status, group.Key.Currency, group.Count(),
                    group.Sum(item => amounts.GetValueOrDefault(item.Id.ToString())))).ToList();
            var receivables = await dbContext.Receivables.AsNoTracking()
                .Where(item => item.LegacySource == SourceSystem && validIds.Contains(item.LegacyId!)).ToListAsync(cancellationToken);
            target = receivables.GroupBy(item => new { Status = item.Status.ToString(), item.Currency })
                .Select(group => new LegacyReconciliationBucket(group.Key.Status, group.Key.Currency, group.Count(), group.Sum(item => item.OriginalAmount))).ToList();
            if (receivables.Count != rows.Count || receivables.Sum(item => item.OriginalAmount) != amounts.Values.Sum())
                errors.Add("CollectionRecord source-target count or decimal total does not match.");
            CompareBuckets(source, target, "CollectionRecord", errors);
        }

        foreach (var group in allRecords.Where(record => record.Mode == LegacyMigrationMode.Apply && record.LegacyId != "batch")
                     .GroupBy(record => record.LegacyId))
        {
            var unresolved = group.Where(record => record.Outcome is LegacyMigrationOutcome.Failed or LegacyMigrationOutcome.Conflict)
                .Where(record => record.ResolvedAt == null || record.SupersededByRecordId == null).ToList();
            if (unresolved.Count > 0)
                errors.Add($"{sourceType} {group.Key}: unresolved failure or conflict remains across migration batches.");
            foreach (var resolved in group.Where(record => record.ResolvedAt != null || record.SupersededByRecordId != null))
            {
                var superseding = group.SingleOrDefault(record => record.Id == resolved.SupersededByRecordId);
                if (superseding == null || superseding.Outcome is not (LegacyMigrationOutcome.Succeeded or LegacyMigrationOutcome.Skipped) ||
                    superseding.SourceFingerprint != resolved.SourceFingerprint || superseding.MappingVersion != resolved.MappingVersion)
                    errors.Add($"{sourceType} {group.Key}: resolved failure does not reference a matching successful supersession.");
            }
        }

        report = report with
        {
            Source = source,
            Target = target,
            Succeeded = successfulRecords.Count,
            Failed = errors.Count,
            MissingAttachments = errors.Count(item => item.Contains("attachment", StringComparison.OrdinalIgnoreCase)),
            UnresolvedReferences = errors.Count(item => item.Contains("unresolved", StringComparison.OrdinalIgnoreCase)),
            InvariantErrors = errors.Distinct().ToList(),
            GeneratedAt = DateTime.UtcNow
        };
        if (batch != null && persistReport)
        {
            var trackedBatch = await dbContext.LegacyMigrationBatches.SingleAsync(item => item.Id == batch.Id, cancellationToken);
            trackedBatch.ReconciliationJson = LegacyMigrationHashing.SafeJson(report);
            trackedBatch.UpdateTime = DateTime.UtcNow;
            await dbContext.SaveChangesAsync(cancellationToken);
        }
        return report;
    }

    private async Task<Dictionary<string, IReadOnlyDictionary<string, string>>> LoadAttachmentEvidenceAsync(
        LegacyMigrationRunRequest request,
        string mappingVersion,
        string evidenceConfigHash,
        CancellationToken cancellationToken)
    {
        if (!request.EvidenceBatchId.HasValue) return [];
        var evidenceBatch = await dbContext.LegacyMigrationBatches.AsNoTracking().SingleOrDefaultAsync(batch =>
            batch.Id == request.EvidenceBatchId && batch.SourceKind == request.SourceKind && batch.Mode == LegacyMigrationMode.DryRun,
            cancellationToken) ?? throw new ArgumentException("The attachment evidence batch is not a matching dry run.");
        if (evidenceBatch.Status is not (LegacyMigrationBatchStatus.Completed or LegacyMigrationBatchStatus.CompletedWithFailures) ||
            evidenceBatch.MappingVersion != mappingVersion || evidenceBatch.EvidenceConfigHash != evidenceConfigHash)
            throw new ArgumentException("The attachment evidence batch mapping/configuration is incomplete or does not match apply.");
        var records = await dbContext.LegacyMigrationRecords.AsNoTracking()
            .Where(record => record.BatchId == request.EvidenceBatchId && record.Outcome == LegacyMigrationOutcome.Succeeded && record.AttachmentEvidenceJson != null)
            .ToListAsync(cancellationToken);
        if (request.LegacyIds is { Count: > 0 } && records.Select(record => int.Parse(record.LegacyId)).ToHashSet().IsSupersetOf(request.LegacyIds) == false)
            throw new ArgumentException("The attachment evidence batch does not cover every explicitly requested source.");
        var result = new Dictionary<string, IReadOnlyDictionary<string, string>>();
        foreach (var record in records)
        {
            var evidence = LegacyMigrationJson.Deserialize<List<LegacyAttachmentResult>>(record.AttachmentEvidenceJson!) ?? [];
            result[record.LegacyId] = evidence.Where(item => item.Success && item.Sha256 != null && item.SourceField != null)
                .ToDictionary(item => item.SourceField!, item => item.Sha256!);
        }
        return result;
    }

    private async Task<(int Payments, int ProjectCosts, int LedgerTransactions)> CaptureSideEffectsAsync(CancellationToken cancellationToken) =>
        (await dbContext.Payments.CountAsync(cancellationToken), await dbContext.ProjectCosts.CountAsync(cancellationToken),
            await dbContext.Transactions.CountAsync(cancellationToken));

    private async Task<List<LegacyMigrationItemResult>> RunReimbursementsAsync(
        LegacyMigrationBatch batch,
        Guid executionLease,
        LegacyMigrationRunRequest request,
        User actor,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> evidence,
        CancellationToken cancellationToken)
    {
        var options = request.Reimbursement!;
        var query = dbContext.Reimbursements.AsNoTracking().Include(item => item.Submitter).Include(item => item.ReviewedBy).AsQueryable();
        if (request.LegacyIds is { Count: > 0 }) query = query.Where(item => request.LegacyIds.Contains(item.Id));
        else if (request.Cursor.HasValue) query = query.Where(item => item.Id > request.Cursor.Value);
        var sources = await query.OrderBy(item => item.Id).Take(request.BatchSize).ToListAsync(cancellationToken);
        var results = new List<LegacyMigrationItemResult>();
        foreach (var source in sources)
            results.Add(await ExecuteAggregateAsync(batch, executionLease, source.Id.ToString(), "Reimbursement", sourceFingerprint: FingerprintReimbursement(source), createdFiles =>
                MigrateReimbursementAsync(batch, source, options, actor, request.RetryChangedSource,
                    evidence.GetValueOrDefault(source.Id.ToString()), createdFiles, cancellationToken), cancellationToken));
        foreach (var missingId in MissingRequestedIds(request.LegacyIds, sources.Select(source => source.Id)))
            results.Add(await RecordMissingSourceAsync(batch, executionLease, missingId.ToString(), "Reimbursement", cancellationToken));
        return results;
    }

    private async Task<LegacyMigrationItemResult> MigrateReimbursementAsync(
        LegacyMigrationBatch batch,
        Reimbursement source,
        LegacyReimbursementOptions options,
        User actor,
        bool retryChangedSource,
        IReadOnlyDictionary<string, string>? attachmentEvidence,
        ICollection<string> createdFiles,
        CancellationToken cancellationToken)
    {
        var legacyId = source.Id.ToString();
        var fingerprint = FingerprintReimbursement(source);
        var existing = await ExistingSuccessAsync("Reimbursement", legacyId, cancellationToken);
        var idempotent = CheckExisting(existing, fingerprint, batch, retryChangedSource);
        if (idempotent != null)
        {
            dbContext.LegacyMigrationRecords.Add(NewSkippedRecord(batch, existing!, fingerprint));
            await dbContext.SaveChangesAsync(cancellationToken);
            return idempotent;
        }

        if (source.Amount <= 0) throw new LegacyMigrationException("INVALID_AMOUNT", "Legacy reimbursement amount must be positive.");
        var currency = NormalizeCurrency(source.Currency);
        var costObject = await dbContext.CostObjects.Include(item => item.Project).SingleOrDefaultAsync(item => item.Id == options.CostObjectId, cancellationToken)
            ?? throw new LegacyMigrationException("COST_OBJECT_NOT_FOUND", "The explicitly mapped cost object was not found.");
        if (await dbContext.ExpenseClaims.AnyAsync(claim => claim.LegacySource == SourceSystem && claim.LegacyId == legacyId, cancellationToken))
            throw new LegacyMigrationException("TARGET_IDENTITY_CONFLICT", "A target expense claim already uses this legacy identity.");
        if (!costObject.IsActive || costObject.Project is not { Status: ProjectStatus.Active })
            throw new LegacyMigrationException("PROJECT_NOT_ACTIVE", "The mapped cost object and project must be active.");
        if (!costObject.CompanyEntityId.HasValue || costObject.Project.OwningCompanyEntityId != costObject.CompanyEntityId)
            throw new LegacyMigrationException("COMPANY_MAPPING_INVALID", "The mapped project and cost object company relationship is invalid.");
        if (!string.Equals(costObject.Currency, currency, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(costObject.Project.Currency, currency, StringComparison.OrdinalIgnoreCase))
            throw new LegacyMigrationException("CURRENCY_MAPPING_INVALID", "The reimbursement currency does not match the mapped cost object/project currency.");
        if (source.Submitter is null)
            throw new LegacyMigrationException("SUBMITTER_NOT_FOUND", "The legacy reimbursement submitter no longer exists.");

        var category = options.CategoryMappings.FirstOrDefault(pair => string.Equals(pair.Key, source.Category, StringComparison.OrdinalIgnoreCase)).Value;
        var warnings = new List<string>();
        if (string.IsNullOrWhiteSpace(category))
        {
            category = options.ExplicitFallbackCategory;
            if (string.IsNullOrWhiteSpace(category))
                throw new LegacyMigrationException("CATEGORY_UNMAPPED", "The reimbursement category has no explicit mapping.");
            warnings.Add($"Explicit fallback category '{category}' was used.");
        }
        MapReimbursementStatus(source, out var businessStatus, out var approvalStatus, out var paymentStatus, warnings);
        var claimId = Guid.NewGuid();
        var title = Truncate(source.Purpose, 200);
        var evidence = new
        {
            source.SupportingEmail,
            source.InvoiceSourceUrl,
            source.Comment,
            source.ReviewedById,
            ReviewerDisplayName = source.ReviewedBy?.DisplayName,
            source.ReviewedAt,
            OriginalStatus = source.Status.ToString(),
            Warning = source.Status == ReimbursementStatus.Reimbursed ? "ImportedWithoutLedgerEvidence" : null
        };
        if (source.Status == ReimbursementStatus.Reimbursed) warnings.Add("ImportedWithoutLedgerEvidence");

        var record = NewRecord(batch, "Reimbursement", legacyId, fingerprint, "ExpenseClaim", claimId.ToString());
        if (!string.IsNullOrWhiteSpace(source.InvoicePath) && attachmentEvidence?.GetValueOrDefault(nameof(source.InvoicePath)) == null && batch.Mode == LegacyMigrationMode.Apply)
            throw new LegacyMigrationException("ATTACHMENT_EVIDENCE_REQUIRED", "A successful dry-run hash is required before applying an attachment-bearing reimbursement.", retryable: true);
        if (batch.Mode == LegacyMigrationMode.DryRun)
        {
            if (source.Status == ReimbursementStatus.Reimbursed)
                warnings.Add("Dry run only: migration will import historical paid state without Payment/ProjectCost/Ledger effects.");
            var evidenceResults = await ProcessReimbursementAttachmentAsync(source, claimId, options, actor, false, null, cancellationToken);
            AddAttachmentWarnings(evidenceResults, warnings);
            record.AttachmentEvidenceJson = LegacyMigrationHashing.SafeJson(evidenceResults);
            record.Outcome = LegacyMigrationOutcome.Succeeded;
            record.WarningSummary = JoinWarnings(warnings);
            dbContext.LegacyMigrationRecords.Add(record);
            AddAttachmentFailures(batch, record, "Reimbursement", legacyId, evidenceResults);
            await dbContext.SaveChangesAsync(cancellationToken);
            return Result(record, warnings);
        }

        var claim = new ExpenseClaim
        {
            Id = claimId,
            ClaimNo = StableNumber("LEG-EXP", legacyId, 30),
            SubmitterId = source.SubmitterId,
            SubmitterDisplayName = Truncate(source.Submitter.DisplayName, 100),
            CompanyEntityId = costObject.CompanyEntityId,
            Title = title,
            Purpose = Truncate(Compose(source.Purpose, source.SupportingEmail), 1000),
            ClaimCurrency = currency,
            SubmittedTotal = source.Amount,
            ApprovedTotal = source.Status is ReimbursementStatus.Acknowledged or ReimbursementStatus.Reimbursed ? source.Amount : null,
            BusinessStatus = businessStatus,
            ApprovalStatus = approvalStatus,
            InvoiceComplianceStatus = ExpenseInvoiceComplianceStatus.NotChecked,
            PaymentStatus = paymentStatus,
            SubmittedAt = source.Status == ReimbursementStatus.Draft ? null : source.SubmittedAt,
            ApprovedAt = source.Status is ReimbursementStatus.Acknowledged or ReimbursementStatus.Reimbursed ? source.ReviewedAt : null,
            PaidAt = source.Status == ReimbursementStatus.Reimbursed ? source.ReviewedAt : null,
            PaidById = source.Status == ReimbursementStatus.Reimbursed ? source.ReviewedById : null,
            FinanceComment = Truncate(source.Comment, 500),
            LegacySource = SourceSystem,
            LegacyId = legacyId,
            LegacyMigrationMetadataJson = LegacyMigrationHashing.SafeJson(evidence)
        };
        var item = new ExpenseItem
        {
            Sequence = 1,
            ExpenseDate = source.ExpenseTime,
            CategoryCode = Truncate(category, 50),
            Description = Truncate(Compose(source.Purpose, source.SupportingEmail, source.InvoiceSourceUrl), 500),
            OriginalAmount = source.Amount,
            OriginalCurrency = currency,
            ExchangeRate = 1,
            ReimbursableAmount = source.Amount,
            ApprovedAmount = claim.ApprovedTotal,
            PaidById = source.SubmitterId,
            PaidByDisplayName = Truncate(source.Submitter.DisplayName, 100),
            CostObjectId = costObject.Id
        };
        claim.Items.Add(item);
        claim.StatusHistory.Add(new ExpenseClaimStatusHistory
        {
            ToStatus = businessStatus,
            ActorId = actor.Id,
            ActorDisplayName = actor.DisplayName,
            Reason = Truncate($"Imported legacy status {source.Status}; no approval tasks or posting side effects were created. {JoinWarnings(warnings)}", 500),
            OccurredAt = source.ReviewedAt ?? source.SubmittedAt
        });
        dbContext.ExpenseClaims.Add(claim);
        dbContext.LegacyMigrationRecords.Add(record);
        var attachmentResults = await ProcessReimbursementAttachmentAsync(source, claimId, options, actor, true, attachmentEvidence, cancellationToken);
        TrackCreatedFiles(attachmentResults, createdFiles);
        EnsureRequiredAttachmentsSucceeded(attachmentResults);
        record.AttachmentEvidenceJson = LegacyMigrationHashing.SafeJson(attachmentResults);
        record.Outcome = LegacyMigrationOutcome.Succeeded;
        record.SuccessfulIdentity = StableSuccessfulIdentity(record);
        record.WarningSummary = JoinWarnings(warnings);
        auditService.Append("ExpenseClaim", claimId.ToString(), "LegacyImported", actor, metadata: evidence, correlationId: batch.Id.ToString());
        outboxService.Enqueue("LegacyReimbursementImported", new { BatchId = batch.Id, LegacyId = legacyId, ExpenseClaimId = claimId }, batch.Id.ToString());
        await dbContext.SaveChangesAsync(cancellationToken);
        return Result(record, warnings);
    }

    private async Task<List<LegacyMigrationItemResult>> RunCollectionsAsync(
        LegacyMigrationBatch batch,
        Guid executionLease,
        LegacyMigrationRunRequest request,
        User actor,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> evidence,
        CancellationToken cancellationToken)
    {
        var options = request.Collection!;
        var query = dbContext.CollectionRecords.AsNoTracking().Include(item => item.Channel).AsQueryable();
        if (request.LegacyIds is { Count: > 0 }) query = query.Where(item => request.LegacyIds.Contains(item.Id));
        else if (request.Cursor.HasValue) query = query.Where(item => item.Id > request.Cursor.Value);
        var sources = await query.OrderBy(item => item.Id).Take(request.BatchSize).ToListAsync(cancellationToken);
        var results = new List<LegacyMigrationItemResult>();
        foreach (var source in sources)
            results.Add(await ExecuteAggregateAsync(batch, executionLease, source.Id.ToString(), "CollectionRecord", sourceFingerprint: FingerprintCollection(source), createdFiles =>
                MigrateCollectionAsync(batch, source, options, actor, request.RetryChangedSource,
                    evidence.GetValueOrDefault(source.Id.ToString()), createdFiles, cancellationToken), cancellationToken));
        foreach (var missingId in MissingRequestedIds(request.LegacyIds, sources.Select(source => source.Id)))
            results.Add(await RecordMissingSourceAsync(batch, executionLease, missingId.ToString(), "CollectionRecord", cancellationToken));
        return results;
    }

    private async Task<LegacyMigrationItemResult> MigrateCollectionAsync(
        LegacyMigrationBatch batch,
        CollectionRecord source,
        LegacyCollectionOptions options,
        User actor,
        bool retryChangedSource,
        IReadOnlyDictionary<string, string>? attachmentEvidence,
        ICollection<string> createdFiles,
        CancellationToken cancellationToken)
    {
        var legacyId = source.Id.ToString();
        var fingerprint = FingerprintCollection(source);
        var existing = await ExistingSuccessAsync("CollectionRecord", legacyId, cancellationToken);
        var idempotent = CheckExisting(existing, fingerprint, batch, retryChangedSource);
        if (idempotent != null)
        {
            dbContext.LegacyMigrationRecords.Add(NewSkippedRecord(batch, existing!, fingerprint));
            await dbContext.SaveChangesAsync(cancellationToken);
            return idempotent;
        }
        if (!options.RecordMappings.TryGetValue(source.Id, out var mapping))
            throw new LegacyMigrationException("COLLECTION_MAPPING_MISSING", "No explicit mapping was supplied for this collection record.");
        if (mapping.CurrencyExponent is < 0 or > 4)
            throw new LegacyMigrationException("CURRENCY_EXPONENT_INVALID", "Currency exponent must be between 0 and 4.");
        if (source.Channel is null)
            throw new LegacyMigrationException("COLLECTION_CHANNEL_NOT_FOUND", "The legacy collection channel was not found.");
        if (source.ExpectedAmount < 0 || source.ActualAmount < 0)
            throw new LegacyMigrationException("INVALID_AMOUNT", "Legacy collection amounts cannot be negative.");

        var invoice = await dbContext.SalesInvoices.AsNoTracking().Include(item => item.SalesContract)
            .SingleOrDefaultAsync(item => item.Id == mapping.SalesInvoiceId, cancellationToken)
            ?? throw new LegacyMigrationException("SALES_INVOICE_NOT_FOUND", "The explicitly mapped sales invoice was not found.");
        if (await dbContext.Receivables.AnyAsync(item => item.LegacySource == SourceSystem && item.LegacyId == legacyId, cancellationToken) ||
            await dbContext.Receipts.AnyAsync(item => item.LegacySource == SourceSystem && item.LegacyId == legacyId, cancellationToken))
            throw new LegacyMigrationException("TARGET_IDENTITY_CONFLICT", "A target receivable or receipt already uses this legacy identity.");
        var invoiceReceivable = await dbContext.Receivables.AsNoTracking().SingleOrDefaultAsync(item => item.SalesInvoiceId == invoice.Id, cancellationToken);
        var customerExists = await dbContext.Customers.AnyAsync(item => item.Id == mapping.CustomerId, cancellationToken);
        var project = await dbContext.Projects.AsNoTracking().SingleOrDefaultAsync(item => item.Id == mapping.ProjectId, cancellationToken);
        var companyExists = await dbContext.CompanyEntities.AnyAsync(item => item.Id == mapping.CompanyEntityId, cancellationToken);
        var account = await dbContext.FinanceAccounts.AsNoTracking().SingleOrDefaultAsync(item => item.Id == mapping.FinanceAccountId, cancellationToken);
        if (!customerExists) throw new LegacyMigrationException("CUSTOMER_NOT_FOUND", "The explicitly mapped customer was not found.");
        if (project is null) throw new LegacyMigrationException("PROJECT_NOT_FOUND", "The explicitly mapped project was not found.");
        if (!companyExists) throw new LegacyMigrationException("COMPANY_NOT_FOUND", "The explicitly mapped company was not found.");
        if (account is null) throw new LegacyMigrationException("FINANCE_ACCOUNT_NOT_FOUND", "The explicitly mapped finance account was not found.");
        var currency = NormalizeCurrency(source.Channel.Currency);
        if (project.Status != ProjectStatus.Active || project.CustomerId != mapping.CustomerId || project.OwningCompanyEntityId != mapping.CompanyEntityId ||
            invoice.CustomerId != mapping.CustomerId || invoice.SellerCompanyEntityId != mapping.CompanyEntityId || invoice.SalesContract?.ProjectId != mapping.ProjectId ||
            account.CompanyEntityId != mapping.CompanyEntityId || account.IsArchived || account.AccountType != FinanceAccountType.Asset ||
            !string.Equals(project.Currency, currency, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(invoice.Currency, currency, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(account.Currency, currency, StringComparison.OrdinalIgnoreCase))
            throw new LegacyMigrationException("RELATIONSHIP_MAPPING_INVALID", "The mapped invoice/customer/project/company/account relationships, direction, or currency are inconsistent.");

        var expected = ConvertMinor(source.ExpectedAmount, mapping.CurrencyExponent);
        var actual = ConvertMinor(source.ActualAmount, mapping.CurrencyExponent);
        var warnings = new List<string>();
        MapCollectionStatus(source.Status, expected, actual, out var receivableStatus, out var receiptStatus, out var allocate, warnings);
        if (invoiceReceivable != null)
        {
            if (invoiceReceivable.ProjectId != mapping.ProjectId || invoiceReceivable.CustomerId != mapping.CustomerId ||
                !string.Equals(invoiceReceivable.Currency, currency, StringComparison.OrdinalIgnoreCase) || invoiceReceivable.OriginalAmount != expected)
                throw new LegacyMigrationException("RECEIVABLE_MAPPING_INVALID", "The explicitly resolved receivable does not match the mapped invoice/project/customer/currency/amount.");
            if (invoiceReceivable.LegacySource != null || invoiceReceivable.SettledAmount != 0 || invoiceReceivable.Status != ReceivableStatus.Open)
                throw new LegacyMigrationException("RECEIVABLE_NOT_MIGRATABLE", "The explicitly resolved receivable already has migration identity or settlement state.");
            if (await dbContext.ReceiptAllocations.AnyAsync(item => item.ReceivableId == invoiceReceivable.Id && item.Status == ReceiptAllocationStatus.Active, cancellationToken))
                throw new LegacyMigrationException("RECEIVABLE_NOT_MIGRATABLE", "The explicitly resolved receivable already has active receipt allocations.");
            warnings.Add("Existing exact sales-invoice receivable was resolved and adopted.");
        }
        var receivableId = invoiceReceivable?.Id ?? Guid.NewGuid();
        var receiptId = actual > 0 ? Guid.NewGuid() : (Guid?)null;
        var record = NewRecord(batch, "CollectionRecord", legacyId, fingerprint, "Receivable", receivableId.ToString());
        var metadata = new
        {
            source.TransactionId, source.PaidDate, source.DueDate, source.Remark,
            source.InvoicePath, source.ReceiptPath, source.SwiftReceiptPath,
            OriginalStatus = source.Status.ToString(), mapping.CurrencyExponent,
            Warning = actual > 0 ? "ImportedWithoutLedgerEvidence" : null,
            ReceiptId = receiptId
        };
        if (actual > 0) warnings.Add("ImportedWithoutLedgerEvidence");
        if (actual > 0 && source.PaidDate == null) warnings.Add("Paid date was missing; legacy creation time was used as received evidence time.");
        if (invoice.GrossAmount != expected) warnings.Add("Legacy expected amount differs from the mapped sales invoice gross amount.");
        var sourceAttachmentFields = new[]
        {
            (nameof(source.InvoicePath), source.InvoicePath),
            (nameof(source.ReceiptPath), source.ReceiptPath),
            (nameof(source.SwiftReceiptPath), source.SwiftReceiptPath)
        };
        if (batch.Mode == LegacyMigrationMode.Apply && sourceAttachmentFields.Any(item => !string.IsNullOrWhiteSpace(item.Item2) && attachmentEvidence?.GetValueOrDefault(item.Item1) == null))
            throw new LegacyMigrationException("ATTACHMENT_EVIDENCE_REQUIRED", "Successful dry-run hashes are required before applying an attachment-bearing collection record.", retryable: true);

        if (batch.Mode == LegacyMigrationMode.DryRun)
        {
            if (actual > 0)
                warnings.Add("Dry run only: migration will import historical receipt/allocation evidence without Ledger effects.");
            var attachmentResults = await ProcessCollectionAttachmentsAsync(source, receivableId, receiptId, options, actor, false, null, cancellationToken);
            AddAttachmentWarnings(attachmentResults, warnings);
            record.AttachmentEvidenceJson = LegacyMigrationHashing.SafeJson(attachmentResults);
            record.Outcome = LegacyMigrationOutcome.Succeeded;
            record.WarningSummary = JoinWarnings(warnings);
            dbContext.LegacyMigrationRecords.Add(record);
            AddAttachmentFailures(batch, record, "CollectionRecord", legacyId, attachmentResults);
            await dbContext.SaveChangesAsync(cancellationToken);
            return Result(record, warnings);
        }

        var receivable = invoiceReceivable == null
            ? new Receivable
            {
                Id = receivableId,
                SalesInvoiceId = invoice.Id,
                ProjectId = mapping.ProjectId,
                CustomerId = mapping.CustomerId,
                Currency = currency,
                OriginalAmount = expected,
                DueDate = source.DueDate
            }
            : await dbContext.Receivables.SingleAsync(item => item.Id == invoiceReceivable.Id, cancellationToken);
        receivable.SettledAmount = allocate ? actual : 0;
        receivable.Status = receivableStatus;
        receivable.LegacySource = SourceSystem;
        receivable.LegacyId = legacyId;
        receivable.LegacyMigrationMetadataJson = LegacyMigrationHashing.SafeJson(metadata);
        if (invoiceReceivable == null) dbContext.Receivables.Add(receivable);
        if (actual > 0)
        {
            var receipt = new Receipt
            {
                Id = receiptId!.Value,
                ReceiptNo = StableNumber("LEG-RCT", legacyId, 30),
                CompanyEntityId = mapping.CompanyEntityId,
                CustomerId = mapping.CustomerId,
                FinanceAccountId = mapping.FinanceAccountId,
                Amount = actual,
                Currency = currency,
                ReceivedAt = source.PaidDate ?? source.CreateTime,
                BankReference = Truncate(source.TransactionId, 200),
                Description = Truncate(source.Remark, 500),
                Status = receiptStatus,
                LedgerTransactionId = null,
                CreatedById = actor.Id,
                ConfirmedById = receiptStatus == ReceiptStatus.Confirmed ? actor.Id : null,
                ConfirmedAt = receiptStatus == ReceiptStatus.Confirmed ? source.PaidDate ?? source.CreateTime : null,
                LegacySource = SourceSystem,
                LegacyId = legacyId,
                LegacyMigrationMetadataJson = LegacyMigrationHashing.SafeJson(metadata)
            };
            if (allocate)
            {
                receipt.Allocations.Add(new ReceiptAllocation
                {
                    ReceivableId = receivableId,
                    Amount = actual,
                    Status = ReceiptAllocationStatus.Active,
                    AllocatedById = actor.Id,
                    AllocatedByDisplayName = actor.DisplayName,
                    AllocatedAt = source.PaidDate ?? source.CreateTime
                });
            }
            dbContext.Receipts.Add(receipt);
        }
        dbContext.LegacyMigrationRecords.Add(record);
        var attachments = await ProcessCollectionAttachmentsAsync(source, receivableId, receiptId, options, actor, true, attachmentEvidence, cancellationToken);
        TrackCreatedFiles(attachments, createdFiles);
        EnsureRequiredAttachmentsSucceeded(attachments);
        record.AttachmentEvidenceJson = LegacyMigrationHashing.SafeJson(attachments);
        record.Outcome = LegacyMigrationOutcome.Succeeded;
        record.SuccessfulIdentity = StableSuccessfulIdentity(record);
        record.WarningSummary = JoinWarnings(warnings);
        auditService.Append("Receivable", receivableId.ToString(), "LegacyImported", actor, metadata: metadata, correlationId: batch.Id.ToString());
        outboxService.Enqueue("LegacyCollectionImported", new { BatchId = batch.Id, LegacyId = legacyId, ReceivableId = receivableId, ReceiptId = receiptId }, batch.Id.ToString());
        await dbContext.SaveChangesAsync(cancellationToken);
        return Result(record, warnings);
    }

    private async Task<LegacyMigrationItemResult> RecordMissingSourceAsync(
        LegacyMigrationBatch batch,
        Guid executionLease,
        string legacyId,
        string sourceType,
        CancellationToken cancellationToken) =>
        await ExecuteAggregateAsync(batch, executionLease, legacyId, sourceType, new string('0', 64),
            _ => throw new LegacyMigrationException("SOURCE_NOT_FOUND", "The requested legacy source record was not found."),
            cancellationToken);

    private static IEnumerable<int> MissingRequestedIds(IReadOnlyList<int>? requestedIds, IEnumerable<int> foundIds) =>
        requestedIds is { Count: > 0 } ? requestedIds.Except(foundIds) : [];

    private async Task<LegacyMigrationItemResult> ExecuteAggregateAsync(
        LegacyMigrationBatch batch,
        Guid executionLease,
        string legacyId,
        string sourceType,
        string sourceFingerprint,
        Func<ICollection<string>, Task<LegacyMigrationItemResult>> action,
        CancellationToken cancellationToken)
    {
        var createdFiles = new List<string>();
        var previousBatch = dbContext.ChangeTracker.Entries<LegacyMigrationBatch>()
            .SingleOrDefault(entry => entry.Entity.Id == batch.Id);
        if (previousBatch != null) previousBatch.State = EntityState.Detached;
        await using var transaction = dbContext.Database.IsRelational()
            ? await dbContext.Database.BeginTransactionAsync(cancellationToken)
            : null;
        try
        {
            dbContext.ChangeTracker.Clear();
            var persistedBatch = await dbContext.LegacyMigrationBatches.SingleAsync(item => item.Id == batch.Id, cancellationToken);
            EnsureLease(persistedBatch, executionLease);
            var result = await action(createdFiles);
            EnsureLease(persistedBatch, executionLease);
            if (batch.Mode == LegacyMigrationMode.Apply && result.Outcome is LegacyMigrationOutcome.Succeeded or LegacyMigrationOutcome.Skipped)
            {
                var resolutionRecord = dbContext.ChangeTracker.Entries<LegacyMigrationRecord>()
                    .Select(entry => entry.Entity).Where(record =>
                        record.BatchId == batch.Id && record.SourceType == sourceType && record.LegacyId == legacyId)
                    .OrderByDescending(record => record.CreationTime).ThenByDescending(record => record.Id).First();
                await ResolveSupersededAttemptsAsync(sourceType, legacyId, resolutionRecord, batch.OperatorId, cancellationToken);
            }
            persistedBatch.ProcessedCount++;
            persistedBatch.Cursor = legacyId;
            Count(persistedBatch, result);
            persistedBatch.UpdateTime = DateTime.UtcNow;
            await dbContext.SaveChangesAsync(cancellationToken);
            CopyBatchCounts(persistedBatch, batch, legacyId);
            if (transaction != null) await transaction.CommitAsync(cancellationToken);
            return result;
        }
        catch (Exception exception)
        {
            if (transaction != null) await transaction.RollbackAsync(CancellationToken.None);
            var uncommittedPaths = createdFiles.Concat(dbContext.ChangeTracker.Entries<Attachment>()
                .Where(entry => entry.State == EntityState.Added).Select(entry => entry.Entity.StoragePath)).Distinct().ToList();
            foreach (var path in uncommittedPaths)
            {
                try { attachmentRegistrar.DeleteNewlyCreatedFile(path); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            dbContext.ChangeTracker.Clear();
            if (exception is OperationCanceledException or LegacyMigrationLeaseLostException) throw;
            var authoritativeBatch = await dbContext.LegacyMigrationBatches.AsNoTracking()
                .SingleAsync(item => item.Id == batch.Id, CancellationToken.None);
            EnsureLease(authoritativeBatch, executionLease);
            if (exception is DbUpdateException or DbUpdateConcurrencyException)
            {
                var winner = await ExistingSuccessAsync(sourceType, legacyId, CancellationToken.None);
                if (winner != null && winner.SourceFingerprint == sourceFingerprint &&
                    winner.ConfigHash == batch.ConfigHash && winner.MappingVersion == batch.MappingVersion)
                {
                    var skipped = NewSkippedRecord(batch, winner, sourceFingerprint);
                    dbContext.LegacyMigrationRecords.Add(skipped);
                    var winningBatch = await dbContext.LegacyMigrationBatches.SingleAsync(item => item.Id == batch.Id, CancellationToken.None);
                    EnsureLease(winningBatch, executionLease);
                    await ResolveSupersededAttemptsAsync(sourceType, legacyId, skipped, actorId: batch.OperatorId, CancellationToken.None);
                    winningBatch.ProcessedCount++;
                    winningBatch.SkippedCount++;
                    winningBatch.Cursor = legacyId;
                    winningBatch.UpdateTime = DateTime.UtcNow;
                    await dbContext.SaveChangesAsync(CancellationToken.None);
                    CopyBatchCounts(winningBatch, batch, legacyId);
                    return Result(skipped, []);
                }
            }
            var migrationException = exception as LegacyMigrationException;
            var isPersistenceRace = exception is DbUpdateException or DbUpdateConcurrencyException;
            var code = migrationException?.Code ?? (isPersistenceRace ? "PERSISTENCE_CONCURRENCY" : "UNEXPECTED_ERROR");
            var detail = Sanitize(migrationException?.Message ?? "The aggregate could not be migrated.");
            var attemptedFingerprint = sourceFingerprint;
            var outcome = code is "SOURCE_CHANGED" or "CONFIG_CHANGED" ? LegacyMigrationOutcome.Conflict : LegacyMigrationOutcome.Failed;
            var record = new LegacyMigrationRecord
            {
                BatchId = batch.Id,
                SourceSystem = SourceSystem,
                SourceType = sourceType,
                LegacyId = legacyId,
                SourceFingerprint = attemptedFingerprint,
                MappingVersion = batch.MappingVersion,
                ConfigHash = batch.ConfigHash,
                Mode = batch.Mode,
                Outcome = outcome,
                ErrorSummary = detail
            };
            dbContext.LegacyMigrationRecords.Add(record);
            dbContext.LegacyMigrationFailures.Add(new LegacyMigrationFailure
            {
                BatchId = batch.Id,
                RecordId = record.Id,
                SourceSystem = SourceSystem,
                SourceType = sourceType,
                LegacyId = legacyId,
                Stage = StageFor(code),
                ErrorCode = code,
                SanitizedDetail = detail,
                Retryable = migrationException?.Retryable ?? isPersistenceRace || code == "UNEXPECTED_ERROR"
            });
            var persistedBatch = await dbContext.LegacyMigrationBatches.SingleAsync(item => item.Id == batch.Id, cancellationToken);
            persistedBatch.ProcessedCount++;
            persistedBatch.FailedCount++;
            persistedBatch.Cursor = legacyId;
            persistedBatch.UpdateTime = DateTime.UtcNow;
            await dbContext.SaveChangesAsync(cancellationToken);
            CopyBatchCounts(persistedBatch, batch, legacyId);
            return new LegacyMigrationItemResult(legacyId, outcome, null, null, [], code, detail);
        }
    }

    private async Task ResolveSupersededAttemptsAsync(
        string sourceType,
        string legacyId,
        LegacyMigrationRecord resolutionRecord,
        string actorId,
        CancellationToken cancellationToken)
    {
        var resolvedAt = DateTime.UtcNow;
        var authoritativeFingerprint = resolutionRecord.SourceFingerprint;
        var authoritativeMappingVersion = resolutionRecord.MappingVersion;
        var unresolvedRecordIds = await dbContext.LegacyMigrationRecords.AsNoTracking()
            .Where(record => record.Id != resolutionRecord.Id && record.SourceSystem == SourceSystem &&
                record.SourceType == sourceType && record.LegacyId == legacyId && record.Mode == LegacyMigrationMode.Apply &&
                (record.Outcome == LegacyMigrationOutcome.Failed || record.Outcome == LegacyMigrationOutcome.Conflict) &&
                record.ResolvedAt == null)
            .Select(record => record.Id).ToListAsync(cancellationToken);
        unresolvedRecordIds = (await dbContext.LegacyMigrationRecords.AsNoTracking()
            .Where(record => unresolvedRecordIds.Contains(record.Id) && record.SourceFingerprint == authoritativeFingerprint &&
                record.MappingVersion == authoritativeMappingVersion).Select(record => record.Id).ToListAsync(cancellationToken));
        if (unresolvedRecordIds.Count > 0)
        {
            var updated = await dbContext.LegacyMigrationRecords.Where(record => unresolvedRecordIds.Contains(record.Id)).ExecuteUpdateAsync(setters => setters
                .SetProperty(record => record.SupersededByRecordId, resolutionRecord.Id)
                .SetProperty(record => record.ResolvedAt, resolvedAt)
                .SetProperty(record => record.ResolvedById, actorId)
                .SetProperty(record => record.ResolutionReason, "Superseded by successful or idempotently skipped retry with matching current fingerprint/configuration."), cancellationToken);
            if (updated != unresolvedRecordIds.Count)
                throw new DbUpdateConcurrencyException("A failed migration attempt changed during supersession.");
        }
        var failures = await dbContext.LegacyMigrationFailures.Where(failure =>
            failure.SourceSystem == SourceSystem && failure.SourceType == sourceType && failure.LegacyId == legacyId &&
            failure.ResolvedAt == null && (failure.RecordId == null || unresolvedRecordIds.Contains(failure.RecordId.Value)))
            .ToListAsync(cancellationToken);
        foreach (var failure in failures)
        {
            failure.SupersededByRecordId = resolutionRecord.Id;
            failure.ResolvedAt = resolvedAt;
            failure.ResolvedById = actorId;
            failure.ResolutionReason = "Superseded by successful or idempotently skipped retry with matching current fingerprint/configuration.";
        }
    }

    internal async Task ExecuteLeaseGuardedAggregateForTestAsync(
        Guid batchId,
        Guid executionLease,
        string legacyId,
        Func<Task> beforeAction,
        CancellationToken cancellationToken = default) =>
        await ExecuteAggregateAsync(
            await dbContext.LegacyMigrationBatches.AsNoTracking().SingleAsync(item => item.Id == batchId, cancellationToken),
            executionLease,
            legacyId,
            "Reimbursement",
            new string('0', 64),
            async _ =>
            {
                await beforeAction();
                dbContext.ExpenseClaims.Add(new ExpenseClaim
                {
                    ClaimNo = StableNumber("LEASE-TEST", legacyId, 30),
                    SubmitterId = (await dbContext.LegacyMigrationBatches.AsNoTracking().SingleAsync(item => item.Id == batchId, cancellationToken)).OperatorId,
                    SubmitterDisplayName = "lease-test",
                    Title = "lease-test"
                });
                return new LegacyMigrationItemResult(legacyId, LegacyMigrationOutcome.Succeeded, "ExpenseClaim", null, [], null, null);
            },
            cancellationToken);

    private static void EnsureLease(LegacyMigrationBatch batch, Guid executionLease)
    {
        if (batch.Status != LegacyMigrationBatchStatus.Running || batch.ExecutionLease != executionLease)
            throw new LegacyMigrationLeaseLostException();
    }

    private async Task<LegacyMigrationRecord?> ExistingSuccessAsync(string sourceType, string legacyId, CancellationToken cancellationToken)
    {
        var successes = await dbContext.LegacyMigrationRecords.AsNoTracking().Where(record =>
            record.SourceSystem == SourceSystem && record.SourceType == sourceType && record.LegacyId == legacyId &&
            record.Mode == LegacyMigrationMode.Apply && record.Outcome == LegacyMigrationOutcome.Succeeded).Take(2).ToListAsync(cancellationToken);
        if (successes.Count > 1)
            throw new LegacyMigrationException("DUPLICATE_SUCCESS_RECORD", "Multiple authoritative successful migration records exist for this source.");
        return successes.SingleOrDefault();
    }

    private static LegacyMigrationItemResult? CheckExisting(
        LegacyMigrationRecord? existing,
        string fingerprint,
        LegacyMigrationBatch batch,
        bool retryChangedSource)
    {
        if (existing == null) return null;
        if (existing.SourceFingerprint == fingerprint && existing.ConfigHash == batch.ConfigHash && existing.MappingVersion == batch.MappingVersion)
            return new LegacyMigrationItemResult(existing.LegacyId, LegacyMigrationOutcome.Skipped, existing.TargetType, existing.TargetId, [], null, null);
        if (!retryChangedSource)
            throw new LegacyMigrationException(existing.SourceFingerprint != fingerprint ? "SOURCE_CHANGED" : "CONFIG_CHANGED",
                "A successful migration exists with different source data or mapping configuration. Explicit retry/override is required.");
        throw new LegacyMigrationException("OVERRIDE_REQUIRES_NEW_IDENTITY",
            "A successful target is immutable. Resolve or remove it under an audited operator procedure before retrying.");
    }

    private LegacyMigrationRecord NewRecord(LegacyMigrationBatch batch, string sourceType, string legacyId, string fingerprint, string targetType, string targetId) => new()
    {
        BatchId = batch.Id,
        SourceSystem = SourceSystem,
        SourceType = sourceType,
        LegacyId = legacyId,
        TargetType = targetType,
        TargetId = targetId,
        SourceFingerprint = fingerprint,
        MappingVersion = batch.MappingVersion,
        ConfigHash = batch.ConfigHash,
        Mode = batch.Mode,
        Outcome = LegacyMigrationOutcome.Succeeded
    };

    private static LegacyMigrationRecord NewSkippedRecord(LegacyMigrationBatch batch, LegacyMigrationRecord existing, string fingerprint) => new()
    {
        BatchId = batch.Id,
        SourceSystem = existing.SourceSystem,
        SourceType = existing.SourceType,
        LegacyId = existing.LegacyId,
        TargetType = existing.TargetType,
        TargetId = existing.TargetId,
        SourceFingerprint = fingerprint,
        MappingVersion = batch.MappingVersion,
        ConfigHash = batch.ConfigHash,
        Mode = batch.Mode,
        Outcome = LegacyMigrationOutcome.Skipped,
        WarningSummary = "IdempotentSuccessAlreadyExists"
    };

    private async Task<IReadOnlyList<LegacyAttachmentResult>> ProcessReimbursementAttachmentAsync(
        Reimbursement source, Guid ownerId, LegacyReimbursementOptions options, User actor, bool apply,
        IReadOnlyDictionary<string, string>? expected, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(source.InvoicePath)) return [];
        return [await attachmentRegistrar.ValidateOrRegisterAsync(new LegacyAttachmentCandidate(
            SourceSystem, "Reimbursement", source.Id.ToString(), nameof(source.InvoicePath), source.InvoicePath,
            AttachmentOwnerType.ExpenseClaim, ownerId.ToString(), AttachmentCategory.Invoice),
            options.ApprovedAttachmentRoots, actor, apply, expected?.GetValueOrDefault(nameof(source.InvoicePath)), cancellationToken)];
    }

    private async Task<IReadOnlyList<LegacyAttachmentResult>> ProcessCollectionAttachmentsAsync(
        CollectionRecord source, Guid receivableId, Guid? receiptId, LegacyCollectionOptions options, User actor, bool apply,
        IReadOnlyDictionary<string, string>? expected, CancellationToken cancellationToken)
    {
        var candidates = new[]
        {
            (nameof(source.InvoicePath), source.InvoicePath, AttachmentCategory.Invoice,
                receiptId: false),
            (nameof(source.ReceiptPath), source.ReceiptPath, AttachmentCategory.Receipt,
                receiptId: true),
            (nameof(source.SwiftReceiptPath), source.SwiftReceiptPath, AttachmentCategory.SwiftEvidence,
                receiptId: true)
        };
        var results = new List<LegacyAttachmentResult>();
        foreach (var candidate in candidates.Where(item => !string.IsNullOrWhiteSpace(item.Item2)))
        {
            var useReceipt = candidate.receiptId && receiptId.HasValue;
            results.Add(await attachmentRegistrar.ValidateOrRegisterAsync(new LegacyAttachmentCandidate(
                SourceSystem, "CollectionRecord", source.Id.ToString(), candidate.Item1, candidate.Item2!,
                useReceipt ? AttachmentOwnerType.Receipt : AttachmentOwnerType.Receivable,
                (useReceipt ? receiptId!.Value : receivableId).ToString(), candidate.Item3), options.ApprovedAttachmentRoots,
                actor, apply, expected?.GetValueOrDefault(candidate.Item1), cancellationToken));
        }
        return results;
    }

    private static string MappedReimbursementStatus(ReimbursementStatus status) => status switch
    {
        ReimbursementStatus.Draft => ExpenseClaimBusinessStatus.Draft.ToString(),
        ReimbursementStatus.Applying => ExpenseClaimBusinessStatus.FinanceReview.ToString(),
        ReimbursementStatus.Acknowledged => ExpenseClaimBusinessStatus.PaymentPending.ToString(),
        ReimbursementStatus.Reimbursed => ExpenseClaimBusinessStatus.Paid.ToString(),
        ReimbursementStatus.Rejected => ExpenseClaimBusinessStatus.Rejected.ToString(),
        ReimbursementStatus.Revoked => ExpenseClaimBusinessStatus.Withdrawn.ToString(),
        _ => status.ToString()
    };

    private static string MappedCollectionStatus(CollectionRecordStatus status) => status switch
    {
        CollectionRecordStatus.Pending or CollectionRecordStatus.Overdue => ReceivableStatus.Open.ToString(),
        CollectionRecordStatus.Partial => ReceivableStatus.PartiallySettled.ToString(),
        CollectionRecordStatus.Settled => ReceivableStatus.Settled.ToString(),
        CollectionRecordStatus.Cancelled => ReceivableStatus.Cancelled.ToString(),
        _ => status.ToString()
    };

    private static void AddIdentitySetErrors(
        string sourceType,
        IReadOnlySet<string> sourceIds,
        IReadOnlySet<string> successfulIds,
        IReadOnlyList<string> targetIds,
        ICollection<string> errors)
    {
        foreach (var duplicate in targetIds.GroupBy(id => id).Where(group => group.Count() > 1).Select(group => group.Key))
            errors.Add($"{sourceType} {duplicate}: multiple migrated targets exist.");
        var distinctTargetIds = targetIds.ToHashSet(StringComparer.Ordinal);
        foreach (var id in sourceIds.Except(successfulIds)) errors.Add($"{sourceType} {id}: current source is missing an authoritative successful apply record.");
        foreach (var id in sourceIds.Except(distinctTargetIds)) errors.Add($"{sourceType} {id}: current source is missing its migrated target.");
        foreach (var id in successfulIds.Except(sourceIds)) errors.Add($"{sourceType} {id}: successful apply record has no current source.");
        foreach (var id in successfulIds.Except(distinctTargetIds)) errors.Add($"{sourceType} {id}: successful apply record has no migrated target.");
        foreach (var id in distinctTargetIds.Except(sourceIds)) errors.Add($"{sourceType} {id}: migrated target has no current source.");
        foreach (var id in distinctTargetIds.Except(successfulIds)) errors.Add($"{sourceType} {id}: migrated target has no authoritative successful apply record.");
    }

    private async Task<List<string>> ValidateCollectionTargetAsync(
        CollectionRecord source,
        LegacyCollectionMapping mapping,
        string operatorId,
        string operatorDisplayName,
        Receivable receivable,
        IReadOnlyList<Receipt> receipts,
        decimal expected,
        decimal actual,
        CancellationToken cancellationToken)
    {
        var errors = new List<string>();
        MapCollectionStatus(source.Status, expected, actual, out var expectedReceivableStatus, out var expectedReceiptStatus, out var allocate, []);
        var currency = NormalizeCurrency(source.Channel?.Currency ?? string.Empty);
        var relationshipValid = await dbContext.Receivables.AsNoTracking().AnyAsync(item => item.Id == receivable.Id &&
            item.Project!.CustomerId == mapping.CustomerId && item.Project.OwningCompanyEntityId == mapping.CompanyEntityId &&
            item.Project.Currency == currency && item.CustomerId == mapping.CustomerId && item.Currency == currency &&
            item.SalesInvoiceId == mapping.SalesInvoiceId && item.SalesInvoice!.CustomerId == mapping.CustomerId &&
            item.SalesInvoice.SellerCompanyEntityId == mapping.CompanyEntityId && item.SalesInvoice.Currency == currency &&
            item.SalesInvoice.SalesContract!.ProjectId == mapping.ProjectId, cancellationToken);
        if (!relationshipValid || receivable.OriginalAmount != expected || receivable.SettledAmount != (allocate ? actual : 0) ||
            receivable.Status != expectedReceivableStatus || receivable.DueDate != source.DueDate ||
            receivable.LegacySource != SourceSystem || receivable.LegacyId != source.Id.ToString())
            errors.Add("receivable invoice/project/customer/company/currency/amount/status/due-date or legacy identity differs from canonical projection.");
        if ((actual > 0 && receipts.Count != 1) || (actual == 0 && receipts.Count != 0))
            errors.Add("required Receipt existence does not match the source status and amount.");
        foreach (var receipt in receipts)
        {
            if (receipt.LedgerTransactionId.HasValue)
                errors.Add("Receipt must not be associated with a Ledger transaction.");
            var receiptRelationshipValid = await dbContext.Receipts.AsNoTracking().AnyAsync(item => item.Id == receipt.Id &&
                item.CompanyEntityId == mapping.CompanyEntityId && item.CustomerId == mapping.CustomerId &&
                item.FinanceAccountId == mapping.FinanceAccountId && item.FinanceAccount!.CompanyEntityId == mapping.CompanyEntityId &&
                item.FinanceAccount.AccountType == FinanceAccountType.Asset && item.FinanceAccount.Currency == currency && item.Currency == currency,
                cancellationToken);
            var expectedReceivedAt = source.PaidDate ?? source.CreateTime;
            var expectedConfirmationActor = expectedReceiptStatus == ReceiptStatus.Confirmed ? operatorId : null;
            if (!receiptRelationshipValid || receipt.ReceiptNo != StableNumber("LEG-RCT", source.Id.ToString(), 30) ||
                receipt.Amount != actual || receipt.Status != expectedReceiptStatus || receipt.ReceivedAt != expectedReceivedAt ||
                receipt.BankReference != Truncate(source.TransactionId, 200) || receipt.Description != Truncate(source.Remark, 500) ||
                receipt.LegacySource != SourceSystem || receipt.LegacyId != source.Id.ToString())
                errors.Add("Receipt number/company/customer/account/amount/currency/date/reference/description/status or legacy identity differs from canonical projection.");
            if (receipt.ConfirmedById != expectedConfirmationActor ||
                receipt.ConfirmedAt != (expectedReceiptStatus == ReceiptStatus.Confirmed ? expectedReceivedAt : null))
                errors.Add("Receipt confirmation actor or timestamp differs from canonical projection.");
            var activeAmount = receipt.Allocations.Where(item => item.Status == ReceiptAllocationStatus.Active).Sum(item => item.Amount);
            if (activeAmount > receipt.Amount || activeAmount != (allocate ? actual : 0))
                errors.Add("active Receipt allocations are inconsistent or exceed the Receipt amount.");
            if (receipt.Allocations.Any(item => item.ReceivableId != receivable.Id || item.Amount != actual ||
                    item.Status != ReceiptAllocationStatus.Active || item.AllocatedById != operatorId ||
                    item.AllocatedByDisplayName != operatorDisplayName || item.AllocatedAt != expectedReceivedAt || item.CancelledAt != null))
                errors.Add("Receipt allocation receivable/amount/status/actor/time differs from canonical projection.");
        }
        var totalActive = await dbContext.ReceiptAllocations.AsNoTracking()
            .Where(item => item.ReceivableId == receivable.Id && item.Status == ReceiptAllocationStatus.Active)
            .SumAsync(item => item.Amount, cancellationToken);
        if (receivable.SettledAmount != totalActive || totalActive != (allocate ? actual : 0))
            errors.Add("Receivable settled amount differs from active allocation sum.");
        return errors;
    }

    private static void CompareBuckets(
        IReadOnlyList<LegacyReconciliationBucket> source,
        IReadOnlyList<LegacyReconciliationBucket> target,
        string sourceType,
        ICollection<string> errors)
    {
        var keys = source.Select(item => (item.Status, item.Currency)).Concat(target.Select(item => (item.Status, item.Currency))).Distinct();
        foreach (var key in keys)
        {
            var sourceBucket = source.SingleOrDefault(item => item.Status == key.Status && item.Currency == key.Currency);
            var targetBucket = target.SingleOrDefault(item => item.Status == key.Status && item.Currency == key.Currency);
            if (sourceBucket?.Count != targetBucket?.Count || sourceBucket?.Total != targetBucket?.Total)
                errors.Add($"{sourceType} status/currency {key.Status}/{key.Currency}: source-target count or decimal total does not match.");
        }
    }

    private static void MapReimbursementStatus(Reimbursement source,
        out ExpenseClaimBusinessStatus business, out ExpenseApprovalStatus approval,
        out ExpensePaymentStatus payment, List<string> warnings)
    {
        payment = ExpensePaymentStatus.NotStarted;
        (business, approval) = source.Status switch
        {
            ReimbursementStatus.Draft => (ExpenseClaimBusinessStatus.Draft, ExpenseApprovalStatus.NotStarted),
            ReimbursementStatus.Applying => (ExpenseClaimBusinessStatus.FinanceReview, ExpenseApprovalStatus.Pending),
            ReimbursementStatus.Acknowledged => (ExpenseClaimBusinessStatus.PaymentPending, ExpenseApprovalStatus.Approved),
            ReimbursementStatus.Reimbursed => (ExpenseClaimBusinessStatus.Paid, ExpenseApprovalStatus.Approved),
            ReimbursementStatus.Rejected => (ExpenseClaimBusinessStatus.Rejected, ExpenseApprovalStatus.Rejected),
            ReimbursementStatus.Revoked => (ExpenseClaimBusinessStatus.Withdrawn, ExpenseApprovalStatus.Cancelled),
            _ => throw new LegacyMigrationException("STATUS_UNMAPPED", "The reimbursement status has no safe mapping.")
        };
        if (source.Status == ReimbursementStatus.Reimbursed) payment = ExpensePaymentStatus.Paid;
        if (source.Status is ReimbursementStatus.Applying or ReimbursementStatus.Acknowledged)
            warnings.Add("No approval tasks were imported; historical state is evidence only.");
    }

    private static void MapCollectionStatus(CollectionRecordStatus source, decimal expected, decimal actual,
        out ReceivableStatus receivable, out ReceiptStatus receipt, out bool allocate, List<string> warnings)
    {
        allocate = false;
        receipt = actual > 0 ? ReceiptStatus.Confirmed : ReceiptStatus.Draft;
        switch (source)
        {
            case CollectionRecordStatus.Pending:
            case CollectionRecordStatus.Overdue:
                receivable = ReceivableStatus.Open;
                if (actual > 0) warnings.Add("Pending/overdue source has an actual amount; receipt is preserved without allocation.");
                return;
            case CollectionRecordStatus.Partial:
                if (actual <= 0 || actual >= expected)
                    throw new LegacyMigrationException("PARTIAL_AMOUNT_INCONSISTENT", "Partial status requires actual amount greater than zero and below expected amount.");
                receivable = ReceivableStatus.PartiallySettled;
                allocate = true;
                return;
            case CollectionRecordStatus.Settled:
                if (actual != expected || expected <= 0)
                    throw new LegacyMigrationException("SETTLED_AMOUNT_INCONSISTENT", "Settled status requires positive actual amount equal to expected amount.");
                receivable = ReceivableStatus.Settled;
                allocate = true;
                return;
            case CollectionRecordStatus.Cancelled:
                receivable = ReceivableStatus.Cancelled;
                receipt = ReceiptStatus.Cancelled;
                if (actual > 0) warnings.Add("Cancelled source has an actual amount; it is preserved as a cancelled receipt without allocation.");
                return;
            default:
                throw new LegacyMigrationException("STATUS_UNMAPPED", "The collection status has no safe mapping.");
        }
    }

    private static string ComputeEvidenceConfigHash(LegacyMigrationRunRequest request)
    {
        var roots = request.SourceKind == LegacyMigrationSourceKind.Reimbursement
            ? request.Reimbursement!.ApprovedAttachmentRoots
            : request.Collection!.ApprovedAttachmentRoots;
        return LegacyMigrationHashing.ConfigHash(new
        {
            request.SourceKind,
            MappingVersion = request.SourceKind == LegacyMigrationSourceKind.Reimbursement ? request.Reimbursement!.MappingVersion : request.Collection!.MappingVersion,
            ApprovedAttachmentRootHashes = roots.Select(LegacyMigrationHashing.Sha256).Order()
        });
    }

    private static (string MappingVersion, string ConfigHash, string SafeSummary) ValidateAndDescribeRequest(LegacyMigrationRunRequest request)
    {
        object summary;
        string mappingVersion;
        var selectedIds = request.LegacyIds?.Distinct().Order().ToArray();
        if (request.SourceKind == LegacyMigrationSourceKind.Reimbursement)
        {
            var options = request.Reimbursement ?? throw new ArgumentException("Reimbursement mapping options are required.");
            if (options.CategoryMappings.Count > request.BatchSize)
                throw new ArgumentException("Category mapping count must not exceed BatchSize.");
            mappingVersion = RequiredVersion(options.MappingVersion);
            summary = new
            {
                options.CostObjectId,
                CategoryMappings = options.CategoryMappings.OrderBy(pair => pair.Key),
                options.ExplicitFallbackCategory,
                options.MappingVersion,
                SelectedLegacyIds = selectedIds,
                options.ApprovedAttachmentRoots,
                ApprovedAttachmentRootHashes = options.ApprovedAttachmentRoots.Select(LegacyMigrationHashing.Sha256).Order()
            };
        }
        else
        {
            var options = request.Collection ?? throw new ArgumentException("Collection mapping options are required.");
            if (options.RecordMappings.Count > request.BatchSize)
                throw new ArgumentException("Collection mapping count must not exceed BatchSize.");
            mappingVersion = RequiredVersion(options.MappingVersion);
            if (options.RecordMappings.Any(pair => pair.Value.LegacyRecordId != pair.Key))
                throw new ArgumentException("Collection mapping keys must match legacy record IDs.");
            summary = new
            {
                RecordMappings = options.RecordMappings.OrderBy(pair => pair.Key).Select(pair => pair.Value),
                options.MappingVersion,
                SelectedLegacyIds = selectedIds,
                options.ApprovedAttachmentRoots,
                ApprovedAttachmentRootHashes = options.ApprovedAttachmentRoots.Select(LegacyMigrationHashing.Sha256).Order()
            };
        }
        return (mappingVersion, LegacyMigrationHashing.ConfigHash(summary), LegacyMigrationHashing.SafeJson(summary));
    }

    private static string RequiredVersion(string version) => string.IsNullOrWhiteSpace(version) || version.Length > 100
        ? throw new ArgumentException("A mapping version of at most 100 characters is required.")
        : version.Trim();

    private async Task<List<string>> ValidateRequiredAttachmentsAsync(
        Reimbursement source,
        Guid claimId,
        string safeSummary,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(source.InvoicePath)) return [];
        var roots = ReadApprovedRoots(safeSummary);
        return await ValidateRequiredAttachmentsAsync("Reimbursement", source.Id.ToString(), roots,
            [new(nameof(source.InvoicePath), source.InvoicePath, AttachmentOwnerType.ExpenseClaim, claimId.ToString(), AttachmentCategory.Invoice)], cancellationToken);
    }

    private async Task<List<string>> ValidateRequiredAttachmentsAsync(
        CollectionRecord source,
        Guid receivableId,
        Guid? receiptId,
        string safeSummary,
        CancellationToken cancellationToken)
    {
        var roots = ReadApprovedRoots(safeSummary);
        var expected = new List<LegacyAttachmentExpectation>();
        if (!string.IsNullOrWhiteSpace(source.InvoicePath))
            expected.Add(new(nameof(source.InvoicePath), source.InvoicePath, AttachmentOwnerType.Receivable, receivableId.ToString(), AttachmentCategory.Invoice));
        if (!string.IsNullOrWhiteSpace(source.ReceiptPath))
            expected.Add(new(nameof(source.ReceiptPath), source.ReceiptPath, receiptId.HasValue ? AttachmentOwnerType.Receipt : AttachmentOwnerType.Receivable,
                (receiptId ?? receivableId).ToString(), AttachmentCategory.Receipt));
        if (!string.IsNullOrWhiteSpace(source.SwiftReceiptPath))
            expected.Add(new(nameof(source.SwiftReceiptPath), source.SwiftReceiptPath, receiptId.HasValue ? AttachmentOwnerType.Receipt : AttachmentOwnerType.Receivable,
                (receiptId ?? receivableId).ToString(), AttachmentCategory.SwiftEvidence));
        return await ValidateRequiredAttachmentsAsync("CollectionRecord", source.Id.ToString(), roots, expected, cancellationToken);
    }

    private async Task<List<string>> ValidateRequiredAttachmentsAsync(
        string sourceType,
        string legacyId,
        IReadOnlyList<string> approvedRoots,
        IReadOnlyList<LegacyAttachmentExpectation> expected,
        CancellationToken cancellationToken)
    {
        var errors = new List<string>();
        var registrations = await dbContext.LegacyAttachmentRegistrations.AsNoTracking()
            .Where(item => item.SourceSystem == SourceSystem && item.SourceType == sourceType && item.LegacyId == legacyId)
            .ToListAsync(cancellationToken);
        foreach (var attachment in expected)
        {
            var matches = registrations.Where(item => item.SourceField == attachment.SourceField).ToList();
            if (matches.Count != 1)
            {
                errors.Add("registration-count");
                continue;
            }
            var error = await attachmentRegistrar.ValidateRegisteredIntegrityAsync(matches[0], new LegacyAttachmentCandidate(
                SourceSystem, sourceType, legacyId, attachment.SourceField, attachment.LegacyPath, attachment.OwnerType,
                attachment.OwnerId, attachment.Category), attachment.LegacyPath, approvedRoots, cancellationToken);
            if (error != null) errors.Add(error);
        }
        if (registrations.Any(item => expected.All(attachment => attachment.SourceField != item.SourceField)))
            errors.Add("unexpected-registration");
        return errors;
    }

    private static IReadOnlyList<string> ReadApprovedRoots(string safeSummary)
    {
        try
        {
            using var document = JsonDocument.Parse(safeSummary);
            return document.RootElement.TryGetProperty("approvedAttachmentRoots", out var roots)
                ? roots.EnumerateArray().Select(root => root.GetString()).Where(root => !string.IsNullOrWhiteSpace(root)).Cast<string>().ToList()
                : [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private sealed record LegacyAttachmentExpectation(string SourceField, string LegacyPath, AttachmentOwnerType OwnerType, string OwnerId, AttachmentCategory Category);

    private static bool TryReadReimbursementMapping(
        string safeSummary,
        string sourceCategory,
        out int costObjectId,
        out string category)
    {
        costObjectId = 0;
        category = string.Empty;
        try
        {
            using var document = JsonDocument.Parse(safeSummary);
            var root = document.RootElement;
            if (!root.TryGetProperty("costObjectId", out var costObject)) return false;
            costObjectId = costObject.GetInt32();
            if (root.TryGetProperty("categoryMappings", out var mappings))
            {
                foreach (var pair in mappings.EnumerateArray())
                {
                    if (string.Equals(pair.GetProperty("key").GetString(), sourceCategory, StringComparison.OrdinalIgnoreCase))
                    {
                        category = pair.GetProperty("value").GetString() ?? string.Empty;
                        break;
                    }
                }
            }
            if (string.IsNullOrWhiteSpace(category) && root.TryGetProperty("explicitFallbackCategory", out var fallback) && fallback.ValueKind == JsonValueKind.String)
                category = fallback.GetString() ?? string.Empty;
            return costObjectId > 0 && !string.IsNullOrWhiteSpace(category);
        }
        catch (JsonException) { return false; }
    }

    private static bool TryReadCollectionMapping(string safeSummary, int legacyId, out LegacyCollectionMapping mapping)
    {
        mapping = default!;
        try
        {
            using var document = JsonDocument.Parse(safeSummary);
            if (!document.RootElement.TryGetProperty("recordMappings", out var mappings)) return false;
            var element = mappings.EnumerateArray().SingleOrDefault(item =>
                item.TryGetProperty("legacyRecordId", out var id) && id.GetInt32() == legacyId);
            var value = element.ValueKind == JsonValueKind.Undefined
                ? null
                : LegacyMigrationJson.Deserialize<LegacyCollectionMapping>(element.GetRawText());
            if (value == null) return false;
            mapping = value;
            return true;
        }
        catch (JsonException) { return false; }
    }

    private static string FingerprintReimbursement(Reimbursement source) => LegacyMigrationHashing.Fingerprint(new
    {
        source.Id, source.SubmitterId, source.Submitter?.DisplayName, source.ExpenseTime, source.SubmittedAt,
        source.Purpose, source.SupportingEmail, source.InvoicePath, source.Amount, source.Currency,
        source.Category, source.InvoiceSourceUrl, source.Status, source.Comment, source.ReviewedById,
        ReviewerName = source.ReviewedBy?.DisplayName, source.ReviewedAt
    });

    private static string FingerprintCollection(CollectionRecord source) => LegacyMigrationHashing.Fingerprint(new
    {
        source.Id, source.ChannelId, source.ExpectedAmount, source.ActualAmount, source.DueDate,
        source.PaidDate, source.ReceiptPath, source.InvoicePath, source.TransactionId,
        source.SwiftReceiptPath, source.Remark, source.Status, source.CreateTime,
        Currency = source.Channel?.Currency
    });

    private static void TrackCreatedFiles(IEnumerable<LegacyAttachmentResult> results, ICollection<string> createdFiles)
    {
        foreach (var path in results.Select(item => item.NewlyCreatedStoragePath).Where(item => item != null))
            createdFiles.Add(path!);
    }

    private static void EnsureRequiredAttachmentsSucceeded(IEnumerable<LegacyAttachmentResult> results)
    {
        var failure = results.FirstOrDefault(item => !item.Success);
        if (failure != null)
            throw new LegacyMigrationException(failure.ErrorCode ?? "ATTACHMENT_ERROR",
                failure.Detail ?? "A required attachment could not be registered.", retryable: true);
    }

    private static decimal ConvertMinor(long amount, int exponent) => amount / Pow10(exponent);
    private static decimal Pow10(int exponent) => exponent switch { 0 => 1m, 1 => 10m, 2 => 100m, 3 => 1000m, 4 => 10000m, _ => throw new LegacyMigrationException("CURRENCY_EXPONENT_INVALID", "Currency exponent must be between 0 and 4.") };
    private static string NormalizeCurrency(string currency) => string.IsNullOrWhiteSpace(currency) || currency.Trim().Length is < 3 or > 10
        ? throw new LegacyMigrationException("CURRENCY_INVALID", "The legacy currency code is invalid.")
        : currency.Trim().ToUpperInvariant();
    private static string Compose(params string?[] values) => string.Join(" | ", values.Where(value => !string.IsNullOrWhiteSpace(value)).Select(value => value!.Trim()));
    private static string Truncate(string? value, int max) => string.IsNullOrWhiteSpace(value) ? string.Empty : value.Trim()[..Math.Min(value.Trim().Length, max)];
    private static string StableNumber(string prefix, string legacyId, int max) { var value = $"{prefix}-{legacyId}"; return value[..Math.Min(value.Length, max)]; }
    private static string? JoinWarnings(IEnumerable<string> warnings) { var result = string.Join("; ", warnings.Distinct()); return string.IsNullOrEmpty(result) ? null : Truncate(result, 2000); }
    private static string StableSuccessfulIdentity(LegacyMigrationRecord record) => $"{record.SourceSystem}|{record.SourceType}|{record.LegacyId}";
    private static void AddAttachmentWarnings(IEnumerable<LegacyAttachmentResult> results, List<string> warnings) { foreach (var result in results.Where(result => !result.Success)) warnings.Add($"{result.ErrorCode}: {result.Detail}"); }
    private void AddAttachmentFailures(LegacyMigrationBatch batch, LegacyMigrationRecord record, string sourceType, string legacyId, IEnumerable<LegacyAttachmentResult> results)
    {
        foreach (var result in results.Where(result => !result.Success))
            dbContext.LegacyMigrationFailures.Add(new LegacyMigrationFailure
            {
                BatchId = batch.Id,
                RecordId = record.Id,
                SourceSystem = SourceSystem,
                SourceType = sourceType,
                LegacyId = legacyId,
                Stage = LegacyMigrationStage.Attachment,
                ErrorCode = result.ErrorCode ?? "ATTACHMENT_ERROR",
                SanitizedDetail = Sanitize(result.Detail ?? "Attachment validation failed."),
                Retryable = true
            });
    }
    private static LegacyMigrationItemResult Result(LegacyMigrationRecord record, List<string> warnings) => new(record.LegacyId, record.Outcome, record.TargetType, record.TargetId, warnings, null, null);
    private static void Count(LegacyMigrationBatch batch, LegacyMigrationItemResult result) { if (result.Outcome == LegacyMigrationOutcome.Succeeded) batch.SucceededCount++; else if (result.Outcome == LegacyMigrationOutcome.Skipped) batch.SkippedCount++; else batch.FailedCount++; batch.WarningCount += result.Warnings.Count; }
    private static void CopyBatchCounts(LegacyMigrationBatch persisted, LegacyMigrationBatch batch, string cursor)
    {
        batch.ProcessedCount = persisted.ProcessedCount;
        batch.SucceededCount = persisted.SucceededCount;
        batch.SkippedCount = persisted.SkippedCount;
        batch.FailedCount = persisted.FailedCount;
        batch.WarningCount = persisted.WarningCount;
        batch.Cursor = cursor;
    }

    private static string Sanitize(string detail)
    {
        var sanitized = detail.Replace(Environment.CurrentDirectory, "<application-root>", StringComparison.OrdinalIgnoreCase);
        foreach (var token in sanitized.Split([' ', ';', ',', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries).Where(Path.IsPathRooted).Distinct())
            sanitized = sanitized.Replace(token, "<redacted-path>", StringComparison.Ordinal);
        return Truncate(sanitized, 2000);
    }
    private static LegacyMigrationStage StageFor(string code) => code.StartsWith("ATTACHMENT_", StringComparison.Ordinal) ? LegacyMigrationStage.Attachment : code is "SOURCE_CHANGED" or "CONFIG_CHANGED" ? LegacyMigrationStage.Fingerprint : code.Contains("MAPPING", StringComparison.Ordinal) || code.EndsWith("_NOT_FOUND", StringComparison.Ordinal) ? LegacyMigrationStage.Mapping : LegacyMigrationStage.Validation;

    private static Task<Dictionary<int, int>> ReadCollectionExponentsAsync(string safeSummary, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var document = JsonDocument.Parse(safeSummary);
        var result = new Dictionary<int, int>();
        if (document.RootElement.TryGetProperty("recordMappings", out var mappings))
            foreach (var mapping in mappings.EnumerateArray())
                result[mapping.GetProperty("legacyRecordId").GetInt32()] = mapping.GetProperty("currencyExponent").GetInt32();
        return Task.FromResult(result);
    }
}
