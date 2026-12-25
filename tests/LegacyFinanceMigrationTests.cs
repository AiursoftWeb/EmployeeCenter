using Aiursoft.EmployeeCenter.Services;
using Aiursoft.EmployeeCenter.Services.Auditing;
using Aiursoft.EmployeeCenter.Services.FileStorage;
using Aiursoft.EmployeeCenter.Services.LegacyMigration;
using Aiursoft.EmployeeCenter.Services.Messaging;
using Aiursoft.EmployeeCenter.Sqlite;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;

namespace Aiursoft.EmployeeCenter.Tests;

[TestClass]
public class LegacyFinanceMigrationTests
{
    private SqliteConnection _connection = null!;
    private SqliteContext _db = null!;
    private LegacyFinanceMigrationService _service = null!;
    private LegacyAttachmentRegistrar _registrar = null!;
    private GlobalSettingsService _settings = null!;
    private User _operator = null!;
    private User _submitter = null!;
    private CostObject _costObject = null!;
    private string _storageRoot = null!;
    private string _legacyRoot = null!;
    private StorageService _storage = null!;

    [TestInitialize]
    public async Task Initialize()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        await _connection.OpenAsync();
        _db = new SqliteContext(new DbContextOptionsBuilder<SqliteContext>().UseSqlite(_connection).Options);
        await _db.Database.EnsureCreatedAsync();
        var root = Path.Combine(Environment.CurrentDirectory, "test-artifacts", $"legacy-{Guid.NewGuid():N}");
        _storageRoot = Path.Combine(root, "storage");
        _legacyRoot = Path.Combine(root, "legacy");
        Directory.CreateDirectory(_legacyRoot);
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Storage:Path"] = _storageRoot,
            [$"GlobalSettings:{Aiursoft.EmployeeCenter.Configuration.SettingsMap.LegacyFinanceMigrationEnabled}"] = "True",
            [$"GlobalSettings:{Aiursoft.EmployeeCenter.Configuration.SettingsMap.LegacyReimbursementWritesEnabled}"] = "False",
            [$"GlobalSettings:{Aiursoft.EmployeeCenter.Configuration.SettingsMap.LegacyCollectionWritesEnabled}"] = "False"
        }).Build();
        _storage = new StorageService(new FeatureFoldersProvider(new StorageRootPathProvider(configuration)),
            new FileLockProvider(new MemoryCache(new MemoryCacheOptions())), new EphemeralDataProtectionProvider(), configuration);
        _settings = new GlobalSettingsService(_db, configuration, _storage, new MemoryCache(new MemoryCacheOptions()),
            new EphemeralDataProtectionProvider(), NullLogger<GlobalSettingsService>.Instance);
        _registrar = new LegacyAttachmentRegistrar(_db, _storage);
        _service = new LegacyFinanceMigrationService(_db, new LegacyCutoverPolicy(_settings, _db), _registrar,
            new AuditService(_db), new OutboxService(_db));

        _operator = User("legacy-operator", "Legacy Operator");
        _submitter = User("legacy-submitter", "Legacy Submitter");
        var company = new CompanyEntity { CompanyName = "Legacy Company", EntityCode = "LEGACY-COMPANY", BaseCurrency = "CNY", CanOwnProjects = true };
        var customer = new Customer { Code = "LEGACY-CUSTOMER", LegalName = "Legacy Customer", BaseCurrency = "CNY", CompanyEntity = new CompanyEntity { CompanyName = "Test Customer Company", EntityCode = $"TEST-CUSTOMER-{Guid.NewGuid():N}", CustomerCode = $"TEST-CUSTOMER-{Guid.NewGuid():N}", CanBeCustomer = true, IsActive = true } };
        var project = new Project { Code = "LEGACY-PROJECT", Name = "Legacy Project", Type = ProjectType.SoftwareDevelopment,
            Status = ProjectStatus.Active, Customer = customer, OwningCompanyEntity = company, Currency = "CNY", ManagerId = _operator.Id };
        _costObject = new CostObject { Code = "LEGACY-COST", Name = "Legacy Cost", Project = project, CompanyEntity = company,
            Currency = "CNY", IsActive = true };
        project.CostObject = _costObject;
        _db.AddRange(_operator, _submitter, project);
        await _db.SaveChangesAsync();
    }

    [TestCleanup]
    public async Task Cleanup()
    {
        await _db.DisposeAsync();
        await _connection.DisposeAsync();
        var root = Directory.GetParent(_storageRoot)?.FullName;
        if (root != null && Directory.Exists(root)) Directory.Delete(root, recursive: true);
    }

    [TestMethod]
    public async Task ReimbursementApplyMapsHistoryIdempotentlyWithoutPostingSideEffects()
    {
        var legacy = new Reimbursement { SubmitterId = _submitter.Id, ExpenseTime = DateTime.UtcNow.Date.AddDays(-5),
            SubmittedAt = DateTime.UtcNow.AddDays(-4), Purpose = "Legacy taxi", Amount = 123.45m, Currency = "CNY",
            Category = "Taxi", Status = ReimbursementStatus.Reimbursed, ReviewedById = _operator.Id, ReviewedAt = DateTime.UtcNow.AddDays(-2), Comment = "Paid historically" };
        _db.Reimbursements.Add(legacy);
        await _db.SaveChangesAsync();
        var request = ReimbursementRequest(legacy.Id);
        var result = await _service.RunAsync(request, _operator);
        Assert.AreEqual(LegacyMigrationOutcome.Succeeded, result.Items.Single().Outcome);
        var claim = await _db.ExpenseClaims.Include(item => item.Items).SingleAsync();
        Assert.AreEqual(123.45m, claim.SubmittedTotal);
        Assert.AreEqual(ExpenseClaimBusinessStatus.Paid, claim.BusinessStatus);
        Assert.AreEqual(ExpensePaymentStatus.Paid, claim.PaymentStatus);
        Assert.AreEqual(123.45m, claim.Items.Single().ReimbursableAmount);
        Assert.AreEqual(_costObject.Id, claim.Items.Single().CostObjectId);
        Assert.AreEqual(0, claim.Items.Single().CostAllocations.Count);
        Assert.AreEqual(0, await _db.Payments.CountAsync());
        Assert.AreEqual(0, await _db.ProjectCosts.CountAsync());
        Assert.AreEqual(0, await _db.Transactions.CountAsync());
        Assert.AreEqual(0, await _db.ExpenseApprovalTasks.CountAsync());
        Assert.Contains("ImportedWithoutLedgerEvidence", claim.LegacyMigrationMetadataJson!);

        _db.ChangeTracker.Clear();
        var rerun = await _service.RunAsync(request, _operator);
        Assert.AreEqual(LegacyMigrationOutcome.Skipped, rerun.Items.Single().Outcome);
        Assert.AreEqual(1, await _db.ExpenseClaims.CountAsync());
    }

    [TestMethod]
    public async Task ApplyAttachmentValidationFailureRollsBackTargetAndIsRetryable()
    {
        var legacy = await AddReimbursementAsync("Missing attachment", 20m);
        legacy.InvoicePath = "missing.pdf";
        await _db.SaveChangesAsync();
        var dryRun = await _service.RunAsync(ReimbursementRequest(legacy.Id) with { Mode = LegacyMigrationMode.DryRun }, _operator);
        Assert.AreEqual(LegacyMigrationOutcome.Succeeded, dryRun.Items.Single().Outcome);
        Assert.IsTrue(await _db.LegacyMigrationFailures.AnyAsync(item => item.BatchId == dryRun.BatchId && item.ErrorCode == "ATTACHMENT_MISSING"));

        _db.ChangeTracker.Clear();
        var apply = await _service.RunAsync(ReimbursementRequest(legacy.Id) with { EvidenceBatchId = dryRun.BatchId }, _operator);
        Assert.AreEqual(LegacyMigrationOutcome.Failed, apply.Items.Single().Outcome);
        Assert.AreEqual("ATTACHMENT_EVIDENCE_REQUIRED", apply.Items.Single().ErrorCode);
        Assert.AreEqual(0, await _db.ExpenseClaims.CountAsync());
        Assert.IsTrue(await _db.LegacyMigrationFailures.AnyAsync(item => item.BatchId == apply.BatchId && item.Retryable));
    }

    [TestMethod]
    public async Task ReimbursementChangedSourceConflictsAndDoesNotMutateTarget()
    {
        var legacy = new Reimbursement { SubmitterId = _submitter.Id, ExpenseTime = DateTime.UtcNow.Date,
            Purpose = "Original", Amount = 10m, Currency = "CNY", Category = "Taxi", Status = ReimbursementStatus.Draft };
        _db.Reimbursements.Add(legacy);
        await _db.SaveChangesAsync();
        await _service.RunAsync(ReimbursementRequest(legacy.Id), _operator);
        _db.ChangeTracker.Clear();
        legacy = await _db.Reimbursements.FindAsync(legacy.Id) ?? throw new AssertFailedException();
        legacy.Amount = 11m;
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();
        var result = await _service.RunAsync(ReimbursementRequest(legacy.Id), _operator);
        Assert.AreEqual(LegacyMigrationOutcome.Conflict, result.Items.Single().Outcome);
        Assert.AreEqual("SOURCE_CHANGED", result.Items.Single().ErrorCode);
        Assert.AreEqual(10m, (await _db.ExpenseClaims.SingleAsync()).SubmittedTotal);
    }

    [TestMethod]
    public async Task CollectionExponentAndPartialAllocationAreExactWithoutLedgerEffects()
    {
        var (record, mapping) = await CreateCollectionAsync(expectedMinor: 1250, actualMinor: 500, exponent: 1, CollectionRecordStatus.Partial);
        var result = await _service.RunAsync(CollectionRequest(record.Id, mapping), _operator);
        Assert.AreEqual(LegacyMigrationOutcome.Succeeded, result.Items.Single().Outcome);
        var receivable = await _db.Receivables.SingleAsync();
        var receipt = await _db.Receipts.Include(item => item.Allocations).SingleAsync();
        Assert.AreEqual(125m, receivable.OriginalAmount);
        Assert.AreEqual(50m, receipt.Amount);
        Assert.AreEqual(50m, receivable.SettledAmount);
        Assert.AreEqual(50m, receipt.Allocations.Single().Amount);
        Assert.AreEqual(ReceivableStatus.PartiallySettled, receivable.Status);
        Assert.IsNull(receipt.LedgerTransactionId);
        Assert.AreEqual(0, await _db.Transactions.CountAsync());
        Assert.AreEqual(0, await _db.ProjectCosts.CountAsync());
        Assert.AreEqual(0, await _db.Payments.CountAsync());
    }

    [TestMethod]
    public async Task CollectionCanResolveExactUnsettledInvoiceReceivable()
    {
        var (record, mapping) = await CreateCollectionAsync(1000, 1000, 2, CollectionRecordStatus.Settled);
        var existing = new Receivable
        {
            SalesInvoiceId = mapping.SalesInvoiceId,
            ProjectId = mapping.ProjectId,
            CustomerId = mapping.CustomerId,
            Currency = "CNY",
            OriginalAmount = 10m,
            DueDate = record.DueDate
        };
        _db.Receivables.Add(existing);
        await _db.SaveChangesAsync();
        var result = await _service.RunAsync(CollectionRequest(record.Id, mapping), _operator);
        Assert.AreEqual(LegacyMigrationOutcome.Succeeded, result.Items.Single().Outcome);
        Assert.AreEqual(1, await _db.Receivables.CountAsync());
        Assert.AreEqual(existing.Id, (await _db.Receipts.Include(item => item.Allocations).SingleAsync()).Allocations.Single().ReceivableId);
        Assert.AreEqual("EmployeeCenterLegacy", (await _db.Receivables.FindAsync(existing.Id))?.LegacySource);
    }

    [TestMethod]
    public async Task CollectionUnresolvedMappingFailsOnlyThatAggregate()
    {
        var (record, _) = await CreateCollectionAsync(100, 100, 2, CollectionRecordStatus.Settled);
        var result = await _service.RunAsync(CollectionRequest(record.Id, null), _operator);
        Assert.AreEqual(LegacyMigrationOutcome.Failed, result.Items.Single().Outcome);
        Assert.AreEqual("COLLECTION_MAPPING_MISSING", result.Items.Single().ErrorCode);
        Assert.AreEqual(0, await _db.Receivables.CountAsync());
        Assert.AreEqual(1, await _db.LegacyMigrationFailures.CountAsync());
    }

    [TestMethod]
    public async Task SettledCollectionMismatchFailsWithoutTargets()
    {
        var (record, mapping) = await CreateCollectionAsync(100, 90, 2, CollectionRecordStatus.Settled);
        var result = await _service.RunAsync(CollectionRequest(record.Id, mapping), _operator);
        Assert.AreEqual("SETTLED_AMOUNT_INCONSISTENT", result.Items.Single().ErrorCode);
        Assert.AreEqual(0, await _db.Receivables.CountAsync());
        Assert.AreEqual(0, await _db.Receipts.CountAsync());
    }

    [TestMethod]
    public async Task AttachmentRegistrarRejectsTraversalAndMissingAndIsIdempotent()
    {
        var candidate = new LegacyAttachmentCandidate("EmployeeCenterLegacy", "Reimbursement", "42", "InvoicePath", "../escape.pdf",
            AttachmentOwnerType.ExpenseClaim, Guid.NewGuid().ToString(), AttachmentCategory.Invoice);
        var traversal = await _registrar.ValidateOrRegisterAsync(candidate, [_legacyRoot], _operator, false);
        Assert.AreEqual("ATTACHMENT_PATH_OUTSIDE_ROOT", traversal.ErrorCode);
        var missing = await _registrar.ValidateOrRegisterAsync(candidate with { LegacyPath = "missing.pdf" }, [_legacyRoot], _operator, false);
        Assert.AreEqual("ATTACHMENT_MISSING", missing.ErrorCode);

        await File.WriteAllTextAsync(Path.Combine(_legacyRoot, "invoice.pdf"), "invoice evidence");
        var owner = new ExpenseClaim { ClaimNo = "LEG-ATTACH", SubmitterId = _submitter.Id, SubmitterDisplayName = _submitter.DisplayName, Title = "Attachment" };
        _db.ExpenseClaims.Add(owner);
        await _db.SaveChangesAsync();
        var valid = candidate with { LegacyPath = "invoice.pdf", OwnerId = owner.Id.ToString() };
        var dryRun = await _registrar.ValidateOrRegisterAsync(valid, [_legacyRoot], _operator, false);
        var first = await _registrar.ValidateOrRegisterAsync(valid, [_legacyRoot], _operator, true, dryRun.Sha256);
        await _db.SaveChangesAsync();
        var second = await _registrar.ValidateOrRegisterAsync(valid, [_legacyRoot], _operator, true, dryRun.Sha256);
        Assert.IsTrue(first.Success);
        Assert.IsTrue(second.Success && second.Skipped);
        Assert.AreEqual(first.Sha256, second.Sha256);
        Assert.AreEqual(1, await _db.Attachments.CountAsync());
        Assert.AreEqual(1, await _db.AttachmentLinks.CountAsync());
    }

    [TestMethod]
    public async Task AttachmentChangedBetweenDryRunAndApplyIsReportedWithoutTargetSideEffects()
    {
        var path = Path.Combine(_legacyRoot, "changing.pdf");
        await File.WriteAllTextAsync(path, "before");
        var legacy = new Reimbursement { SubmitterId = _submitter.Id, ExpenseTime = DateTime.UtcNow.Date,
            Purpose = "Attachment delta", InvoicePath = "changing.pdf", Amount = 20m, Currency = "CNY",
            Category = "Taxi", Status = ReimbursementStatus.Draft };
        _db.Reimbursements.Add(legacy);
        await _db.SaveChangesAsync();
        var dryRequest = ReimbursementRequest(legacy.Id) with { Mode = LegacyMigrationMode.DryRun };
        var dryRun = await _service.RunAsync(dryRequest, _operator);
        var evidenceRecord = await _db.LegacyMigrationRecords.SingleAsync(item => item.BatchId == dryRun.BatchId);
        StringAssert.Contains(evidenceRecord.AttachmentEvidenceJson!, "InvoicePath");
        await File.WriteAllTextAsync(path, "after");
        _db.ChangeTracker.Clear();
        var apply = await _service.RunAsync(ReimbursementRequest(legacy.Id) with { EvidenceBatchId = dryRun.BatchId }, _operator);
        Assert.AreEqual(LegacyMigrationOutcome.Failed, apply.Items.Single().Outcome);
        Assert.AreEqual("ATTACHMENT_CHANGED", apply.Items.Single().ErrorCode);
        Assert.AreEqual(0, await _db.Attachments.CountAsync());
        Assert.AreEqual(0, await _db.ExpenseClaims.CountAsync());
        Assert.IsTrue(await _db.LegacyMigrationFailures.AnyAsync(item => item.ErrorCode == "ATTACHMENT_CHANGED"));
    }

    [TestMethod]
    public async Task ReconciliationFindsNoInvariantErrorsForValidImport()
    {
        var legacy = await AddReimbursementAsync("Reconcile", 25m);
        var result = await _service.RunAsync(ReimbursementRequest(legacy.Id), _operator);
        var report = await _service.ReconcileAsync(result.BatchId);
        Assert.IsEmpty(report.InvariantErrors);
        Assert.AreEqual(1, report.Source.Sum(item => item.Count));
        Assert.AreEqual(1, report.Target.Sum(item => item.Count));
    }

    [TestMethod]
    public async Task FinalizationBlocksPartialAndEmptyCursorBatchesButAcceptsFullCoverage()
    {
        var first = await AddReimbursementAsync("First", 10m);
        var second = await AddReimbursementAsync("Second", 20m);
        await _service.RunAsync(ReimbursementRequest(first.Id), _operator);
        var partial = await _service.ReconcileForFinalizationAsync(LegacyMigrationSourceKind.Reimbursement);
        Assert.IsGreaterThan(0, partial.InvariantErrors.Count);
        Assert.IsTrue(partial.InvariantErrors.Any(item => item.Contains(second.Id.ToString(), StringComparison.Ordinal)));

        var empty = await _service.RunAsync(ReimbursementRequest(first.Id) with { LegacyIds = null, Cursor = second.Id }, _operator);
        Assert.IsEmpty(empty.Items);
        var afterEmpty = await _service.ReconcileForFinalizationAsync(LegacyMigrationSourceKind.Reimbursement);
        Assert.IsGreaterThan(0, afterEmpty.InvariantErrors.Count);

        await _service.RunAsync(ReimbursementRequest(second.Id), _operator);
        var complete = await _service.ReconcileForFinalizationAsync(LegacyMigrationSourceKind.Reimbursement);
        Assert.IsEmpty(complete.InvariantErrors);
        Assert.AreEqual(2, complete.Source.Sum(item => item.Count));
        Assert.AreEqual(2, complete.Target.Sum(item => item.Count));
    }

    [TestMethod]
    public async Task LaterCleanBatchDoesNotHideEarlierUnresolvedFailure()
    {
        var valid = await AddReimbursementAsync("Valid", 10m);
        var invalid = await AddReimbursementAsync("Invalid", -1m);
        var failed = await _service.RunAsync(ReimbursementRequest(invalid.Id), _operator);
        var persistedFailedBatch = await _db.LegacyMigrationBatches.AsNoTracking().SingleAsync(item => item.Id == failed.BatchId);
        Assert.AreEqual(LegacyMigrationBatchStatus.CompletedWithFailures, persistedFailedBatch.Status);
        Assert.AreEqual(1, persistedFailedBatch.ProcessedCount);
        Assert.AreEqual(1, persistedFailedBatch.FailedCount);
        Assert.IsNotNull(persistedFailedBatch.EndedAt);

        await _service.RunAsync(ReimbursementRequest(valid.Id), _operator);
        var report = await _service.ReconcileForFinalizationAsync(LegacyMigrationSourceKind.Reimbursement);
        Assert.IsTrue(report.InvariantErrors.Any(item => item.Contains("unresolved failure", StringComparison.OrdinalIgnoreCase)));
    }

    [TestMethod]
    public async Task MixedAggregateRunPersistsExactCompletedWithFailuresCounts()
    {
        var valid = await AddReimbursementAsync("Valid", 10m);
        var invalid = await AddReimbursementAsync("Invalid", -1m);
        var result = await _service.RunAsync(ReimbursementRequest(valid.Id) with { BatchSize = 2, LegacyIds = [valid.Id, invalid.Id] }, _operator);
        _db.ChangeTracker.Clear();
        var batch = await _db.LegacyMigrationBatches.SingleAsync(item => item.Id == result.BatchId);
        Assert.AreEqual(LegacyMigrationBatchStatus.CompletedWithFailures, batch.Status);
        Assert.AreEqual(2, batch.ProcessedCount);
        Assert.AreEqual(1, batch.SucceededCount);
        Assert.AreEqual(1, batch.FailedCount);
        Assert.AreEqual(0, batch.SkippedCount);
        Assert.IsNotNull(batch.EndedAt);
    }

    [TestMethod]
    public async Task AttachmentFailureRollsBackAndRetryCanSucceedWithoutOrphan()
    {
        var firstPath = Path.Combine(_legacyRoot, "first.pdf");
        await File.WriteAllTextAsync(firstPath, "first attachment");
        var (record, mapping) = await CreateCollectionAsync(100, 0, 2, CollectionRecordStatus.Pending);
        record.InvoicePath = "first.pdf";
        record.ReceiptPath = "second.pdf";
        await File.WriteAllTextAsync(Path.Combine(_legacyRoot, "second.pdf"), "before");
        await _db.SaveChangesAsync();
        var dryRun = await _service.RunAsync(CollectionRequest(record.Id, mapping) with { Mode = LegacyMigrationMode.DryRun }, _operator);
        await File.WriteAllTextAsync(Path.Combine(_legacyRoot, "second.pdf"), "after");
        _db.ChangeTracker.Clear();
        var apply = await _service.RunAsync(CollectionRequest(record.Id, mapping) with { EvidenceBatchId = dryRun.BatchId }, _operator);
        Assert.AreEqual(LegacyMigrationOutcome.Failed, apply.Items.Single().Outcome);
        Assert.AreEqual(0, await _db.Receivables.CountAsync());
        Assert.AreEqual(0, await _db.Attachments.CountAsync());
        Assert.AreEqual(0, Directory.Exists(_storageRoot) ? Directory.GetFiles(_storageRoot, "*", SearchOption.AllDirectories).Length : 0);

        _db.ChangeTracker.Clear();
        var fixedDryRun = await _service.RunAsync(CollectionRequest(record.Id, mapping) with { Mode = LegacyMigrationMode.DryRun }, _operator);
        var retry = await _service.RunAsync(CollectionRequest(record.Id, mapping) with { EvidenceBatchId = fixedDryRun.BatchId }, _operator);
        Assert.AreEqual(LegacyMigrationOutcome.Succeeded, retry.Items.Single().Outcome);
        Assert.AreEqual(1, await _db.Receivables.CountAsync());
        Assert.AreEqual(2, await _db.Attachments.CountAsync());
    }

    [TestMethod]
    public async Task ExplicitIdsOverBatchSizeAreRejectedBeforeBatchCreation()
    {
        var before = await _db.LegacyMigrationBatches.CountAsync();
        await Assert.ThrowsExactlyAsync<ArgumentException>(() => _service.RunAsync(
            ReimbursementRequest(1) with { BatchSize = 1, LegacyIds = [1, 2] }, _operator));
        await Assert.ThrowsExactlyAsync<ArgumentException>(() => _service.RunAsync(new LegacyMigrationRunRequest(
            LegacyMigrationSourceKind.CollectionRecord, LegacyMigrationMode.Apply, 1, null, [1, 2], null,
            new LegacyCollectionOptions(new Dictionary<int, LegacyCollectionMapping>(), "tests-v1", [_legacyRoot])), _operator));
        Assert.AreEqual(before, await _db.LegacyMigrationBatches.CountAsync());
    }

    [TestMethod]
    public async Task FailedAttachmentCanBeRetriedAfterFileIsFixed()
    {
        var path = Path.Combine(_legacyRoot, "retry.pdf");
        await File.WriteAllTextAsync(path, "before");
        var legacy = await AddReimbursementAsync("Attachment retry", 15m);
        legacy.InvoicePath = "retry.pdf";
        await _db.SaveChangesAsync();
        var dryRun = await _service.RunAsync(ReimbursementRequest(legacy.Id) with { Mode = LegacyMigrationMode.DryRun }, _operator);
        await File.WriteAllTextAsync(path, "after");
        _db.ChangeTracker.Clear();
        var failed = await _service.RunAsync(ReimbursementRequest(legacy.Id) with { EvidenceBatchId = dryRun.BatchId }, _operator);
        Assert.AreEqual(LegacyMigrationOutcome.Failed, failed.Items.Single().Outcome);
        Assert.AreEqual(0, await _db.ExpenseClaims.CountAsync());

        _db.ChangeTracker.Clear();
        var fixedDryRun = await _service.RunAsync(ReimbursementRequest(legacy.Id) with { Mode = LegacyMigrationMode.DryRun }, _operator);
        _db.ChangeTracker.Clear();
        var retry = await _service.RunAsync(ReimbursementRequest(legacy.Id) with { EvidenceBatchId = fixedDryRun.BatchId }, _operator);
        Assert.AreEqual(LegacyMigrationOutcome.Succeeded, retry.Items.Single().Outcome);
        Assert.AreEqual(1, await _db.ExpenseClaims.CountAsync());
        Assert.AreEqual(1, await _db.LegacyAttachmentRegistrations.CountAsync());
    }

    [TestMethod]
    public async Task FinalizationDetectsEarlierBatchMutationAndDeletedSourcesForBothKinds()
    {
        var first = await AddReimbursementAsync("Earlier", 10m);
        var second = await AddReimbursementAsync("Later", 20m);
        await _service.RunAsync(ReimbursementRequest(first.Id), _operator);
        await _service.RunAsync(ReimbursementRequest(second.Id), _operator);
        var firstClaim = await _db.ExpenseClaims.SingleAsync(item => item.LegacyId == first.Id.ToString());
        firstClaim.SubmittedTotal = 99m;
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();
        var mutated = await _service.ReconcileForFinalizationAsync(LegacyMigrationSourceKind.Reimbursement);
        Assert.IsTrue(mutated.InvariantErrors.Any(error => error.Contains(first.Id.ToString(), StringComparison.Ordinal)));

        var deleted = await _db.Reimbursements.FindAsync(first.Id) ?? throw new AssertFailedException();
        _db.Reimbursements.Remove(deleted);
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();
        var reimbursementDeleted = await _service.ReconcileForFinalizationAsync(LegacyMigrationSourceKind.Reimbursement);
        Assert.IsTrue(reimbursementDeleted.InvariantErrors.Any(error => error.Contains("no current source", StringComparison.OrdinalIgnoreCase)));

        var (collection, mapping) = await CreateCollectionAsync(100, 100, 2, CollectionRecordStatus.Settled);
        await _service.RunAsync(CollectionRequest(collection.Id, mapping), _operator);
        _db.CollectionRecords.Remove(await _db.CollectionRecords.FindAsync(collection.Id) ?? throw new AssertFailedException());
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();
        var collectionDeleted = await _service.ReconcileForFinalizationAsync(LegacyMigrationSourceKind.CollectionRecord);
        Assert.IsTrue(collectionDeleted.InvariantErrors.Any(error => error.Contains("no current source", StringComparison.OrdinalIgnoreCase)));
    }

    [TestMethod]
    public async Task FinalizationAllowsBothSourcesToBeCompletelyEmpty()
    {
        var reimbursement = await _service.ReconcileForFinalizationAsync(LegacyMigrationSourceKind.Reimbursement);
        var collection = await _service.ReconcileForFinalizationAsync(LegacyMigrationSourceKind.CollectionRecord);
        Assert.AreEqual(Guid.Empty, reimbursement.BatchId);
        Assert.AreEqual(Guid.Empty, collection.BatchId);
        Assert.IsEmpty(reimbursement.InvariantErrors);
        Assert.IsEmpty(collection.InvariantErrors);
    }

    [TestMethod]
    public async Task CollectionFinalizationValidatesEarlierTargetFinancialIntegrity()
    {
        var (first, firstMapping) = await CreateCollectionAsync(100, 100, 2, CollectionRecordStatus.Settled);
        await _service.RunAsync(CollectionRequest(first.Id, firstMapping), _operator);
        var (second, secondMapping) = await CreateCollectionAsync(200, 100, 2, CollectionRecordStatus.Partial);
        await _service.RunAsync(CollectionRequest(second.Id, secondMapping), _operator);
        var firstReceipt = await _db.Receipts.SingleAsync(item => item.LegacyId == first.Id.ToString());
        firstReceipt.Amount = 0.5m;
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();
        var report = await _service.ReconcileForFinalizationAsync(LegacyMigrationSourceKind.CollectionRecord);
        Assert.IsTrue(report.InvariantErrors.Any(error => error.Contains(first.Id.ToString(), StringComparison.Ordinal) &&
            error.Contains("Receipt", StringComparison.OrdinalIgnoreCase)));
    }

    [TestMethod]
    public async Task FinalizationBlocksAllCanonicalReimbursementFieldMutations()
    {
        var legacy = new Reimbursement
        {
            SubmitterId = _submitter.Id, ExpenseTime = DateTime.UtcNow.Date.AddDays(-3), SubmittedAt = DateTime.UtcNow.AddDays(-2),
            Purpose = "Canonical projection", SupportingEmail = "support@example.com", InvoiceSourceUrl = "https://example.com/invoice",
            Amount = 44m, Currency = "CNY", Category = "Taxi", Status = ReimbursementStatus.Acknowledged,
            ReviewedById = _operator.Id, ReviewedAt = DateTime.UtcNow.AddDays(-1), Comment = "approved"
        };
        _db.Reimbursements.Add(legacy);
        await _db.SaveChangesAsync();
        await _service.RunAsync(ReimbursementRequest(legacy.Id), _operator);
        var claim = await _db.ExpenseClaims.Include(item => item.Items)
            .SingleAsync(item => item.LegacyId == legacy.Id.ToString());
        claim.SubmitterDisplayName = "tampered";
        claim.ApprovedTotal = 43m;
        claim.ApprovedAt = DateTime.UtcNow;
        claim.Items.Single().ExpenseDate = DateTime.UtcNow;
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();
        var report = await _service.ReconcileForFinalizationAsync(LegacyMigrationSourceKind.Reimbursement);
        Assert.IsTrue(report.InvariantErrors.Any(error => error.Contains("submitter", StringComparison.OrdinalIgnoreCase)));
        Assert.IsTrue(report.InvariantErrors.Any(error => error.Contains("approved", StringComparison.OrdinalIgnoreCase)));
        Assert.IsTrue(report.InvariantErrors.Any(error => error.Contains("item date", StringComparison.OrdinalIgnoreCase)));
    }

    [TestMethod]
    public async Task CollectionFinalizationBlocksReceiptEvidenceAndDueDateMutations()
    {
        var (record, mapping) = await CreateCollectionAsync(100, 100, 2, CollectionRecordStatus.Settled);
        record.TransactionId = "BANK-REF";
        record.Remark = "receipt evidence";
        await _db.SaveChangesAsync();
        await _service.RunAsync(CollectionRequest(record.Id, mapping), _operator);
        var receivable = await _db.Receivables.SingleAsync(item => item.LegacyId == record.Id.ToString());
        var receipt = await _db.Receipts.SingleAsync(item => item.LegacyId == record.Id.ToString());
        receivable.DueDate = receivable.DueDate.AddDays(1);
        receipt.BankReference = "tampered";
        receipt.ConfirmedAt = receipt.ConfirmedAt?.AddMinutes(1);
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();
        var report = await _service.ReconcileForFinalizationAsync(LegacyMigrationSourceKind.CollectionRecord);
        Assert.IsTrue(report.InvariantErrors.Any(error => error.Contains("due-date", StringComparison.OrdinalIgnoreCase)));
        Assert.IsTrue(report.InvariantErrors.Any(error => error.Contains("reference", StringComparison.OrdinalIgnoreCase)));
        Assert.IsTrue(report.InvariantErrors.Any(error => error.Contains("confirmation", StringComparison.OrdinalIgnoreCase)));
    }

    [TestMethod]
    public async Task CollectionAttachmentIntegrityIsValidatedAtFinalization()
    {
        var path = Path.Combine(_legacyRoot, "collection-invoice.pdf");
        await File.WriteAllTextAsync(path, "collection-original");
        var (record, mapping) = await CreateCollectionAsync(100, 100, 2, CollectionRecordStatus.Settled);
        record.InvoicePath = "collection-invoice.pdf";
        await _db.SaveChangesAsync();
        var dryRun = await _service.RunAsync(CollectionRequest(record.Id, mapping) with { Mode = LegacyMigrationMode.DryRun }, _operator);
        await _service.RunAsync(CollectionRequest(record.Id, mapping) with { EvidenceBatchId = dryRun.BatchId }, _operator);
        await File.WriteAllTextAsync(path, "collection-mutated");
        _db.ChangeTracker.Clear();
        var report = await _service.ReconcileForFinalizationAsync(LegacyMigrationSourceKind.CollectionRecord);
        Assert.IsGreaterThan(0, report.MissingAttachments);
    }

    [TestMethod]
    public async Task InvalidEvidenceCreatesNoBatchAndCancellationDoesNotLeaveRunning()
    {
        var legacy = await AddReimbursementAsync("Evidence", 10m);
        var before = await _db.LegacyMigrationBatches.CountAsync();
        await Assert.ThrowsExactlyAsync<ArgumentException>(() => _service.RunAsync(
            ReimbursementRequest(legacy.Id) with { EvidenceBatchId = Guid.NewGuid() }, _operator));
        Assert.AreEqual(before, await _db.LegacyMigrationBatches.CountAsync());

        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsExactlyAsync<OperationCanceledException>(() => _service.RunAsync(ReimbursementRequest(legacy.Id), _operator, cancellation.Token));
        Assert.AreEqual(0, await _db.LegacyMigrationBatches.CountAsync(item => item.Status == LegacyMigrationBatchStatus.Running));
    }

    [TestMethod]
    public async Task AbandonRecoversRunningBatchAndConfigFalseFinalizeIsSatisfied()
    {
        var orphan = new LegacyMigrationBatch
        {
            SourceKind = LegacyMigrationSourceKind.Reimbursement, Mode = LegacyMigrationMode.Apply,
            Status = LegacyMigrationBatchStatus.Running, OperatorId = _operator.Id, OperatorDisplayName = _operator.DisplayName,
            MappingVersion = "orphan", ConfigHash = new string('a', 64), EvidenceConfigHash = new string('b', 64), SafeConfigSummaryJson = "{}"
        };
        _db.LegacyMigrationBatches.Add(orphan);
        await _db.SaveChangesAsync();
        await _service.AbandonBatchAsync(orphan.Id, _operator);
        _db.ChangeTracker.Clear();
        var recovered = await _db.LegacyMigrationBatches.SingleAsync(item => item.Id == orphan.Id);
        Assert.AreEqual(LegacyMigrationBatchStatus.Abandoned, recovered.Status);
        Assert.IsNull(recovered.ExecutionLease);
        Assert.AreEqual(_operator.Id, recovered.LeaseRevokedById);
        Assert.IsNotNull(recovered.EndedAt);
        await new LegacyCutoverPolicy(_settings, _db).ValidateFinalizationConfigurationAsync(LegacyMigrationSourceKind.Reimbursement);
    }

    [TestMethod]
    public async Task RevokedLeaseStopsAggregateAndCannotOverwriteAbandonedTerminalState()
    {
        var lease = Guid.NewGuid();
        var batch = new LegacyMigrationBatch
        {
            SourceKind = LegacyMigrationSourceKind.Reimbursement, Mode = LegacyMigrationMode.Apply,
            Status = LegacyMigrationBatchStatus.Running, ExecutionLease = lease, OperatorId = _operator.Id,
            OperatorDisplayName = _operator.DisplayName, MappingVersion = "lease-test", ConfigHash = new string('a', 64),
            EvidenceConfigHash = new string('b', 64), SafeConfigSummaryJson = "{}"
        };
        _db.LegacyMigrationBatches.Add(batch);
        await _db.SaveChangesAsync();
        await _service.AbandonBatchAsync(batch.Id, _operator);
        await Assert.ThrowsExactlyAsync<LegacyMigrationLeaseLostException>(() =>
            _service.ExecuteLeaseGuardedAggregateForTestAsync(batch.Id, lease, "999", () => Task.CompletedTask));
        _db.ChangeTracker.Clear();
        var persisted = await _db.LegacyMigrationBatches.SingleAsync(item => item.Id == batch.Id);
        Assert.AreEqual(LegacyMigrationBatchStatus.Abandoned, persisted.Status);
        Assert.IsNull(persisted.ExecutionLease);
        Assert.AreEqual(0, await _db.ExpenseClaims.CountAsync());
        Assert.AreEqual(0, await _db.LegacyMigrationRecords.CountAsync(item => item.BatchId == batch.Id));
    }

    [TestMethod]
    public async Task FinalizationAcceptsRetryableFailureSupersededByMatchingSkip()
    {
        var legacy = await AddReimbursementAsync("Retry semantics", 10m);
        await _service.RunAsync(ReimbursementRequest(legacy.Id), _operator);
        var success = await _db.LegacyMigrationRecords.SingleAsync(item => item.Outcome == LegacyMigrationOutcome.Succeeded);
        var failedBatch = NewTestBatch(LegacyMigrationSourceKind.Reimbursement, success.MappingVersion, success.ConfigHash);
        var failed = new LegacyMigrationRecord
        {
            Batch = failedBatch, SourceSystem = success.SourceSystem, SourceType = success.SourceType, LegacyId = success.LegacyId,
            SourceFingerprint = success.SourceFingerprint, MappingVersion = success.MappingVersion, ConfigHash = success.ConfigHash,
            Mode = LegacyMigrationMode.Apply, Outcome = LegacyMigrationOutcome.Failed, ErrorSummary = "retryable"
        };
        _db.AddRange(failedBatch, failed);
        _db.LegacyMigrationFailures.Add(new LegacyMigrationFailure
        {
            Batch = failedBatch, Record = failed, SourceSystem = success.SourceSystem, SourceType = success.SourceType, LegacyId = success.LegacyId,
            Stage = LegacyMigrationStage.Persistence, ErrorCode = "PERSISTENCE_CONCURRENCY", SanitizedDetail = "retryable", Retryable = true
        });
        await _db.SaveChangesAsync();
        await Task.Delay(5);
        await _service.RunAsync(ReimbursementRequest(legacy.Id), _operator);
        var report = await _service.ReconcileForFinalizationAsync(LegacyMigrationSourceKind.Reimbursement);
        Assert.IsFalse(report.InvariantErrors.Any(error => error.Contains("unresolved failure", StringComparison.OrdinalIgnoreCase)));
    }

    [TestMethod]
    public async Task FailedAggregateSuccessfulRetryIsExplicitlyResolvedAndNoLongerBlocks()
    {
        var legacy = await AddReimbursementAsync("Initially invalid", -1m);
        var failedRun = await _service.RunAsync(ReimbursementRequest(legacy.Id), _operator);
        var failed = await _db.LegacyMigrationRecords.SingleAsync(item => item.BatchId == failedRun.BatchId);
        Assert.IsNull(failed.ResolvedAt);
        legacy.Amount = 10m;
        _db.Entry(legacy).State = EntityState.Modified;
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();
        var successful = await _service.RunAsync(ReimbursementRequest(legacy.Id), _operator);
        var success = await _db.LegacyMigrationRecords.SingleAsync(item => item.BatchId == successful.BatchId);
        _db.ChangeTracker.Clear();
        var matchingFailedBatch = NewTestBatch(LegacyMigrationSourceKind.Reimbursement, success.MappingVersion, success.ConfigHash);
        var matchingFailure = new LegacyMigrationRecord
        {
            Batch = matchingFailedBatch, SourceSystem = success.SourceSystem, SourceType = success.SourceType, LegacyId = success.LegacyId,
            SourceFingerprint = success.SourceFingerprint, MappingVersion = success.MappingVersion, ConfigHash = success.ConfigHash,
            Mode = LegacyMigrationMode.Apply, Outcome = LegacyMigrationOutcome.Failed, ErrorSummary = "retryable"
        };
        _db.AddRange(matchingFailedBatch, matchingFailure);
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();
        failed = matchingFailure;
        var resolvingRun = await _service.RunAsync(ReimbursementRequest(legacy.Id), _operator);
        Assert.AreEqual(LegacyMigrationOutcome.Skipped, resolvingRun.Items.Single().Outcome, resolvingRun.Items.Single().Detail);
        _db.ChangeTracker.Clear();
        failed = await _db.LegacyMigrationRecords.SingleAsync(item => item.Id == failed.Id);
        Assert.IsNotNull(failed.SupersededByRecordId);
        Assert.IsNotNull(failed.ResolvedAt);
        var currentSuccess = await _db.LegacyMigrationRecords.SingleAsync(item => item.Outcome == LegacyMigrationOutcome.Succeeded && item.LegacyId == legacy.Id.ToString());
        var originalFailure = await _db.LegacyMigrationRecords.SingleAsync(item => item.BatchId == failedRun.BatchId);
        originalFailure.SourceFingerprint = currentSuccess.SourceFingerprint;
        originalFailure.SupersededByRecordId = failed.SupersededByRecordId;
        originalFailure.ResolvedAt = failed.ResolvedAt;
        originalFailure.ResolvedById = failed.ResolvedById;
        originalFailure.ResolutionReason = failed.ResolutionReason;
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();
        var report = await _service.ReconcileForFinalizationAsync(LegacyMigrationSourceKind.Reimbursement);
        Assert.IsFalse(report.InvariantErrors.Any(error => error.Contains("unresolved failure", StringComparison.OrdinalIgnoreCase)));
    }

    [TestMethod]
    public async Task MultiContextIdenticalApplyObservesAuthoritativeWinnerAsSkip()
    {
        var legacy = await AddReimbursementAsync("Concurrent winner", 10m);
        await _service.RunAsync(ReimbursementRequest(legacy.Id), _operator);
        await using var loserDb = new SqliteContext(new DbContextOptionsBuilder<SqliteContext>().UseSqlite(_connection).Options);
        var loserStorage = new StorageService(new FeatureFoldersProvider(new StorageRootPathProvider(new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?> { ["Storage:Path"] = _storageRoot }).Build())),
            new FileLockProvider(new MemoryCache(new MemoryCacheOptions())), new EphemeralDataProtectionProvider());
        var loserConfiguration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            [$"GlobalSettings:{Aiursoft.EmployeeCenter.Configuration.SettingsMap.LegacyFinanceMigrationEnabled}"] = "True",
            [$"GlobalSettings:{Aiursoft.EmployeeCenter.Configuration.SettingsMap.LegacyReimbursementWritesEnabled}"] = "False"
        }).Build();
        var loserSettings = new GlobalSettingsService(loserDb, loserConfiguration, loserStorage, new MemoryCache(new MemoryCacheOptions()),
            new EphemeralDataProtectionProvider(), NullLogger<GlobalSettingsService>.Instance);
        var loser = new LegacyFinanceMigrationService(loserDb, new LegacyCutoverPolicy(loserSettings, loserDb),
            new LegacyAttachmentRegistrar(loserDb, loserStorage), new AuditService(loserDb), new OutboxService(loserDb));
        var result = await loser.RunAsync(ReimbursementRequest(legacy.Id), await loserDb.Users.SingleAsync(item => item.Id == _operator.Id));
        Assert.AreEqual(LegacyMigrationOutcome.Skipped, result.Items.Single().Outcome);
        Assert.AreEqual(1, await loserDb.ExpenseClaims.CountAsync());
    }

    [TestMethod]
    public async Task AttachmentIntegrityDetectsSourceVaultAndLinkMutations()
    {
        var path = Path.Combine(_legacyRoot, "integrity.pdf");
        await File.WriteAllTextAsync(path, "original");
        var legacy = await AddReimbursementAsync("Integrity", 10m);
        legacy.InvoicePath = "integrity.pdf";
        await _db.SaveChangesAsync();
        var dryRun = await _service.RunAsync(ReimbursementRequest(legacy.Id) with { Mode = LegacyMigrationMode.DryRun }, _operator);
        await _service.RunAsync(ReimbursementRequest(legacy.Id) with { EvidenceBatchId = dryRun.BatchId }, _operator);
        var registration = await _db.LegacyAttachmentRegistrations.SingleAsync();
        var attachment = await _db.Attachments.SingleAsync();
        var vaultPath = _storage.GetFilePhysicalPath(attachment.StoragePath, isVault: true);

        await File.WriteAllTextAsync(path, "changed-source");
        var sourceReport = await _service.ReconcileForFinalizationAsync(LegacyMigrationSourceKind.Reimbursement);
        Assert.IsGreaterThan(0, sourceReport.MissingAttachments);
        await File.WriteAllTextAsync(path, "original");
        await File.WriteAllTextAsync(vaultPath, "changed-vault");
        _db.ChangeTracker.Clear();
        var vaultReport = await _service.ReconcileForFinalizationAsync(LegacyMigrationSourceKind.Reimbursement);
        Assert.IsGreaterThan(0, vaultReport.MissingAttachments);
        await File.WriteAllTextAsync(vaultPath, "original");
        var link = await _db.AttachmentLinks.SingleAsync(item => item.AttachmentId == registration.AttachmentId);
        link.RemovedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();
        var linkReport = await _service.ReconcileForFinalizationAsync(LegacyMigrationSourceKind.Reimbursement);
        Assert.IsGreaterThan(0, linkReport.MissingAttachments);
        link.RemovedAt = null;
        await _db.SaveChangesAsync();
        File.Delete(vaultPath);
        _db.ChangeTracker.Clear();
        var deletedReport = await _service.ReconcileForFinalizationAsync(LegacyMigrationSourceKind.Reimbursement);
        Assert.IsGreaterThan(0, deletedReport.MissingAttachments);
    }

    [TestMethod]
    public async Task LowerCamelCollectionSummaryCanBeParsedForRetry()
    {
        var mapping = new LegacyCollectionMapping(7, Guid.NewGuid(), 1, 2, 3, 4, 2);
        var batch = new LegacyMigrationBatch
        {
            SourceKind = LegacyMigrationSourceKind.CollectionRecord,
            Mode = LegacyMigrationMode.Apply,
            OperatorId = _operator.Id,
            OperatorDisplayName = _operator.DisplayName,
            MappingVersion = "web-json",
            ConfigHash = new string('a', 64),
            EvidenceConfigHash = new string('b', 64),
            SafeConfigSummaryJson = LegacyMigrationHashing.SafeJson(new { RecordMappings = new[] { mapping } })
        };
        var retry = Aiursoft.EmployeeCenter.Controllers.LegacyFinanceMigrationController.BuildRetryRequest(batch, 7);
        Assert.IsNotNull(retry?.Collection);
        Assert.AreEqual(mapping.SalesInvoiceId, retry.Collection.RecordMappings[7].SalesInvoiceId);
        Assert.AreEqual(mapping.CurrencyExponent, retry.Collection.RecordMappings[7].CurrencyExponent);
    }

    private LegacyMigrationBatch NewTestBatch(LegacyMigrationSourceKind sourceKind, string mappingVersion, string configHash) => new()
    {
        SourceKind = sourceKind, Mode = LegacyMigrationMode.Apply, Status = LegacyMigrationBatchStatus.CompletedWithFailures,
        StartedAt = DateTime.UtcNow, EndedAt = DateTime.UtcNow, OperatorId = _operator.Id, OperatorDisplayName = _operator.DisplayName,
        MappingVersion = mappingVersion, ConfigHash = configHash, EvidenceConfigHash = new string('c', 64), SafeConfigSummaryJson = "{}"
    };

    private async Task<Reimbursement> AddReimbursementAsync(string purpose, decimal amount)
    {
        var legacy = new Reimbursement { SubmitterId = _submitter.Id, ExpenseTime = DateTime.UtcNow.Date,
            Purpose = purpose, Amount = amount, Currency = "CNY", Category = "Taxi", Status = ReimbursementStatus.Draft };
        _db.Reimbursements.Add(legacy);
        await _db.SaveChangesAsync();
        return legacy;
    }

    private LegacyMigrationRunRequest ReimbursementRequest(int id) => new(LegacyMigrationSourceKind.Reimbursement,
        LegacyMigrationMode.Apply, 10, null, [id], new LegacyReimbursementOptions(_costObject.Id,
            new Dictionary<string, string> { ["Taxi"] = "Transport" }, null, "tests-v1", [_legacyRoot]), null);

    private LegacyMigrationRunRequest CollectionRequest(int id, LegacyCollectionMapping? mapping) => new(
        LegacyMigrationSourceKind.CollectionRecord, LegacyMigrationMode.Apply, 10, null, [id], null,
        new LegacyCollectionOptions(mapping == null ? new Dictionary<int, LegacyCollectionMapping>() : new Dictionary<int, LegacyCollectionMapping> { [id] = mapping }, "tests-v1", [_legacyRoot]));

    private async Task<(CollectionRecord Record, LegacyCollectionMapping Mapping)> CreateCollectionAsync(long expectedMinor, long actualMinor, int exponent, CollectionRecordStatus status)
    {
        var customer = await _db.Customers.Include(value => value.CompanyEntity).SingleAsync();
        var company = await _db.CompanyEntities.SingleAsync(value => value.Id != customer.CompanyEntityId);
        var project = await _db.Projects.SingleAsync();
        var account = new FinanceAccount { AccountName = "Legacy bank", AccountType = FinanceAccountType.Asset, CompanyEntityId = company.Id, Currency = "CNY" };
        var salesContract = new SalesContract { ContractNo = $"SC-{Guid.NewGuid():N}"[..30], Name = "Legacy sales", ProjectId = project.Id,
            SellerCompanyEntityId = company.Id, CustomerId = customer.Id, Currency = "CNY", ContractAmount = expectedMinor };
        var application = new InvoiceApplication { ApplicationNo = $"IA-{Guid.NewGuid():N}"[..30], SalesContract = salesContract,
            ApplicantId = _operator.Id, ApplicantDisplayName = _operator.DisplayName, RequestedAmount = expectedMinor, Currency = "CNY",
            RequestedInvoiceDate = DateTime.UtcNow.Date };
        var invoice = new SalesInvoice { InvoiceNo = $"INV-{Guid.NewGuid():N}", SalesContract = salesContract, InvoiceApplication = application,
            SellerCompanyEntityId = company.Id, CustomerId = customer.Id, InvoiceDate = DateTime.UtcNow.Date, DueDate = DateTime.UtcNow.Date,
            Currency = "CNY", GrossAmount = expectedMinor / (decimal)Math.Pow(10, exponent), Status = SalesInvoiceStatus.Issued };
        var archiveContract = new Contract { Name = "Legacy channel contract", FilePath = "legacy.pdf", Status = ContractStatus.Active };
        var channel = new CollectionChannel { PayerId = company.Id, PayeeId = company.Id, Contract = archiveContract,
            ReferenceAmount = expectedMinor, Currency = "CNY", PaymentMethod = "Bank", StartBillingDate = DateTime.UtcNow.Date,
            FirstPaymentDate = DateTime.UtcNow.Date, IsRecurring = true, Status = CollectionChannelStatus.Active };
        var record = new CollectionRecord { Channel = channel, ExpectedAmount = expectedMinor, ActualAmount = actualMinor,
            DueDate = DateTime.UtcNow.Date, PaidDate = actualMinor > 0 ? DateTime.UtcNow.Date : null, Status = status };
        _db.AddRange(account, invoice, record);
        await _db.SaveChangesAsync();
        return (record, new LegacyCollectionMapping(record.Id, invoice.Id, customer.Id, project.Id, company.Id, account.Id, exponent));
    }

    private static User User(string id, string name) => new() { Id = id, UserName = id, DisplayName = name, AvatarRelativePath = Entities.User.DefaultAvatarPath };
}
