using Aiursoft.EmployeeCenter.Services.Auditing;
using Aiursoft.EmployeeCenter.Services.Currencies;
using Aiursoft.EmployeeCenter.Services.Documents;
using Aiursoft.EmployeeCenter.Services.Expenses;
using Aiursoft.EmployeeCenter.Services.FileStorage;
using Aiursoft.EmployeeCenter.Services.Invoices;
using Aiursoft.EmployeeCenter.Services.Messaging;
using Aiursoft.EmployeeCenter.Services.ProjectManagement;
using Aiursoft.EmployeeCenter.Sqlite;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Caching.Memory;

namespace Aiursoft.EmployeeCenter.Tests;

[TestClass]
public class ExpenseItemEvidenceServiceTests
{
    private SqliteConnection _connection = null!;
    private SqliteContext _db = null!;
    private StorageService _storage = null!;
    private ExpenseItemEvidenceService _evidence = null!;
    private InvoiceDocumentService _invoices = null!;
    private User _actor = null!;
    private ExpenseClaim _claim = null!;
    private ExpenseItem _item = null!;
    private string _root = null!;

    [TestInitialize]
    public async Task Initialize()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        await _connection.OpenAsync();
        _db = new SqliteContext(new DbContextOptionsBuilder<SqliteContext>().UseSqlite(_connection).Options);
        await _db.Database.EnsureCreatedAsync();
        _actor = new User { Id = "evidence-applicant", UserName = "evidence-applicant", DisplayName = "Applicant", AvatarRelativePath = User.DefaultAvatarPath };
        _claim = new ExpenseClaim { ClaimNo = "EVIDENCE-1", SubmitterId = _actor.Id, SubmitterDisplayName = _actor.DisplayName, Title = "Return train", ClaimCurrency = "CNY" };
        _item = NewItem(_claim, 1, 146);
        _db.AddRange(_actor, _claim, _item, new CurrencyDefinition { Code = "CNY", Name = "Yuan", Symbol = "¥", DecimalPlaces = 2 });
        await _db.SaveChangesAsync();
        _root = Path.Combine(Directory.GetCurrentDirectory(), "evidence-test-files", Guid.NewGuid().ToString("N"));
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Storage:Path"] = _root }).Build();
        _storage = new StorageService(new FeatureFoldersProvider(new StorageRootPathProvider(config)), new FileLockProvider(new MemoryCache(new MemoryCacheOptions())), new EphemeralDataProtectionProvider(), config);
        var audit = new AuditService(_db); var outbox = new OutboxService(_db);
        var attachments = new AttachmentService(_db, _storage, new AttachmentAccessService(_db, new ProjectQueryService(_db)), audit, outbox);
        _invoices = new InvoiceDocumentService(_db, _storage, audit, outbox, new CurrencyService(_db));
        var cleanup = new ExpenseEvidenceCleanupService(_db, audit, outbox);
        _evidence = new ExpenseItemEvidenceService(_db, attachments, _invoices, cleanup, audit);
    }

    [TestCleanup]
    public async Task Cleanup()
    {
        await _db.DisposeAsync(); await _connection.DisposeAsync();
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
    }

    [TestMethod]
    public async Task NewInvoicesAreItemOwnedAndAwaitOcrWithoutManualCoverage()
    {
        await Register("outbound.pdf", AttachmentCategory.Invoice);
        await Register("return.pdf", AttachmentCategory.Invoice);
        await Register("itinerary.pdf", AttachmentCategory.TripRecord);
        await Register("screenshot.png", AttachmentCategory.ConsumptionDetail);

        Assert.AreEqual(4, await _db.ExpenseItemEvidenceLinks.CountAsync());
        Assert.AreEqual(2, await _db.InvoiceDocuments.CountAsync());
        Assert.IsTrue(await _db.InvoiceDocuments.AllAsync(document => document.ExpenseItemId == _item.Id));
        Assert.AreEqual(0, await _db.InvoiceAllocations.CountAsync());
        Assert.AreEqual(0m, (await ExpenseInvoiceCompliance.EvaluateAsync(_db, _claim.Id)).Items.Single().Covered);
    }

    [TestMethod]
    public async Task SupportingOnlyNeverCreatesInvoiceOrCoverage()
    {
        await Register("receipt.pdf", AttachmentCategory.PaymentRecord);
        Assert.AreEqual(0, await _db.InvoiceDocuments.CountAsync());
        Assert.IsFalse((await ExpenseInvoiceCompliance.EvaluateAsync(_db, _claim.Id)).IsCompliant);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => ExpenseInvoiceCompliance.RequireAsync(_db, _claim.Id));
    }

    [TestMethod]
    public async Task KeywordSuggestionDoesNotOverrideConfirmedCategoryOrAllocateInvoiceAmounts()
    {
        await Register("滴滴电子发票.pdf", AttachmentCategory.Invoice);
        await Register("滴滴出行行程报销单.pdf", AttachmentCategory.TripRecord);
        await Register("bank-statement.PDF", AttachmentCategory.PaymentRecord);
        await Register("receipt.pdf", AttachmentCategory.Receipt);
        await Register("invoice-reference.pdf", AttachmentCategory.General);
        Assert.AreEqual(1, await _db.InvoiceDocuments.CountAsync());
        Assert.AreEqual(5, await _db.ExpenseItemEvidenceLinks.CountAsync());
        Assert.AreEqual(0, await _db.InvoiceAllocations.CountAsync());
        Assert.IsFalse((await ExpenseInvoiceCompliance.EvaluateAsync(_db, _claim.Id)).IsCompliant);
    }

    [TestMethod]
    public async Task RegistrationEnforcesCategoryFormatAndSizeEvenWithoutBrowserValidation()
    {
        var auditBefore = await _db.AuditEntries.CountAsync();
        var version = _claim.Version;
        var invoiceZip = await Store("invoice.zip");
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _evidence.RegisterAsync(_claim.Id, _item.Id,
            invoiceZip, "invoice.zip", AttachmentCategory.Invoice, _actor));
        var oversizedPath = await Store("bank-statement.pdf");
        await using (var file = new FileStream(_storage.GetFilePhysicalPath(oversizedPath, true), FileMode.Open))
            file.SetLength(ExpenseEvidenceFilePolicy.MaximumBytes + 1);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _evidence.RegisterAsync(_claim.Id, _item.Id,
            oversizedPath, "bank-statement.pdf", AttachmentCategory.PaymentRecord, _actor));
        _db.ChangeTracker.Clear();
        Assert.AreEqual(0, await _db.Attachments.CountAsync());
        Assert.AreEqual(0, await _db.ExpenseItemEvidenceLinks.CountAsync());
        Assert.AreEqual(auditBefore, await _db.AuditEntries.CountAsync());
        Assert.AreEqual(version, (await _db.ExpenseClaims.FindAsync(_claim.Id))!.Version);
        var emptyPath = await Store("empty.pdf");
        await using (var file = new FileStream(_storage.GetFilePhysicalPath(emptyPath, true), FileMode.Open)) file.SetLength(0);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _evidence.RegisterAsync(_claim.Id, _item.Id,
            emptyPath, "empty.pdf", AttachmentCategory.Invoice, _actor));
    }

    [TestMethod]
    public void FilePolicyHasExplicitFormatsAndAllowsExactSizeLimit()
    {
        ExpenseEvidenceFilePolicy.ValidateSize(ExpenseEvidenceFilePolicy.MaximumBytes);
        Assert.ThrowsExactly<InvalidOperationException>(() => ExpenseEvidenceFilePolicy.ValidateSize(0));
        Assert.ThrowsExactly<InvalidOperationException>(() => ExpenseEvidenceFilePolicy.ValidateSize(ExpenseEvidenceFilePolicy.MaximumBytes + 1));
        ExpenseEvidenceFilePolicy.ValidateNameAndCategory("invoice.PDF", AttachmentCategory.Invoice);
        ExpenseEvidenceFilePolicy.ValidateNameAndCategory("bank-statement.pdf", AttachmentCategory.PaymentRecord);
        CollectionAssert.AreEqual(ExpenseEvidenceFilePolicy.InvoiceExtensions.ToArray(), ExpenseEvidenceFilePolicy.SupportingExtensions.ToArray());
        foreach (var name in new[] { "invoice.docx", "invoice.xlsx", "invoice.zip", "invoice.pdf.exe", "invoice.svg" })
        {
            Assert.ThrowsExactly<InvalidOperationException>(() => ExpenseEvidenceFilePolicy.ValidateNameAndCategory(name, AttachmentCategory.Invoice));
            Assert.ThrowsExactly<InvalidOperationException>(() => ExpenseEvidenceFilePolicy.ValidateNameAndCategory(name, AttachmentCategory.PaymentRecord));
        }
        Assert.AreEqual(5, ExpenseEvidenceFilePolicy.FilenameRules.Count);
        Assert.IsTrue(ExpenseEvidenceFilePolicy.FilenameRules.Single(rule => rule.Category == AttachmentCategory.TripRecord).Keywords.Contains("行程报销单"));
        Assert.IsTrue(ExpenseEvidenceFilePolicy.FilenameRules.Single(rule => rule.Category == AttachmentCategory.ConsumptionDetail).Keywords.Contains("消费明细"));
        CollectionAssert.AreEquivalent(new[] { AttachmentCategory.Invoice, AttachmentCategory.General, AttachmentCategory.TripRecord, AttachmentCategory.PaymentRecord, AttachmentCategory.Receipt, AttachmentCategory.ConsumptionDetail, AttachmentCategory.SwiftEvidence, AttachmentCategory.PriorApproval, AttachmentCategory.Other }, ExpenseEvidenceFilePolicy.NewUploadCategories.ToArray());
    }

    [TestMethod]
    public async Task RegistrationResponseLossRetryReturnsSameAssociationAndDocument()
    {
        var path = await Store("renamed-in-vault.pdf");
        var one = await _evidence.RegisterAsync(_claim.Id, _item.Id, path, "original.pdf", AttachmentCategory.Invoice, _actor);
        var two = await _evidence.RegisterAsync(_claim.Id, _item.Id, path, "original.pdf", AttachmentCategory.Invoice, _actor);
        Assert.AreEqual(one.Id, two.Id);
        Assert.AreEqual(1, await _db.Attachments.CountAsync()); Assert.AreEqual(1, await _db.AttachmentLinks.CountAsync());
        Assert.AreEqual(1, await _db.ExpenseItemEvidenceLinks.CountAsync()); Assert.AreEqual(1, await _db.InvoiceDocuments.CountAsync());
        Assert.AreEqual("original.pdf", (await _db.Attachments.SingleAsync()).OriginalFileName);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _evidence.RegisterAsync(_claim.Id, _item.Id, path, "original.pdf", AttachmentCategory.General, _actor));
    }

    [TestMethod]
    public async Task SameItemDuplicateInvoiceUploadIsIgnoredAndReturnsExistingEvidence()
    {
        var firstPath = await StoreWithContent("first.pdf", "same-item-duplicate");
        var first = await _evidence.RegisterAsync(_claim.Id, _item.Id, firstPath, "first.pdf", AttachmentCategory.Invoice, _actor);
        var duplicatePath = await StoreWithContent("duplicate.pdf", "same-item-duplicate");
        var duplicate = await _evidence.RegisterAsync(_claim.Id, _item.Id, duplicatePath, "duplicate.pdf", AttachmentCategory.Invoice, _actor);

        Assert.AreEqual(first.Id, duplicate.Id);
        Assert.AreEqual(1, await _db.InvoiceDocuments.CountAsync());
        Assert.AreEqual(1, await _db.ExpenseItemEvidenceLinks.CountAsync(value => value.RemovedAt == null));
        Assert.AreEqual(1, await _db.Attachments.CountAsync());
        Assert.AreEqual(1, await _db.AttachmentLinks.CountAsync());
        Assert.IsTrue(await _db.AuditEntries.AnyAsync(value => value.Action == "DuplicateInvoiceUploadIgnored"));
    }

    [TestMethod]
    public async Task OneInvoiceCannotBeLinkedToAnotherExpenseItem()
    {
        var second = NewItem(_claim, 2, 50); _db.Add(second); await _db.SaveChangesAsync();
        var link = await Register("exclusive.pdf", AttachmentCategory.Invoice);

        var error = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            _evidence.LinkExistingAsync(_claim.Id, second.Id, [link.AttachmentLinkId], true, _actor));

        Assert.AreEqual(ExpenseItemEvidenceService.InvoiceAlreadyOwned, error.Message);
        Assert.AreEqual(_item.Id, (await DocumentFor(link)).ExpenseItemId);
        Assert.AreEqual(1, await _db.ExpenseItemEvidenceLinks.CountAsync(value => value.RemovedAt == null));
    }

    [TestMethod]
    public async Task GeneralConversionIsExplicitAndPreservesHistoryAndDocumentIdentity()
    {
        var general = await Register("historical.pdf", AttachmentCategory.General);
        Assert.AreEqual(0, await _db.InvoiceDocuments.CountAsync());
        var first = (await _evidence.LinkExistingAsync(_claim.Id, _item.Id, [general.AttachmentLinkId], true, _actor)).Single();
        var second = (await _evidence.LinkExistingAsync(_claim.Id, _item.Id, [general.AttachmentLinkId], true, _actor)).Single();
        Assert.AreEqual(first.Id, second.Id);
        Assert.AreEqual(2, await _db.AttachmentLinks.CountAsync()); Assert.AreEqual(1, await _db.Attachments.CountAsync());
        Assert.AreEqual(1, await _db.InvoiceDocuments.CountAsync());
        Assert.IsNull((await _db.AttachmentLinks.SingleAsync(value => value.Id == general.AttachmentLinkId)).RemovedAt);
        Assert.IsFalse((await ExpenseInvoiceCompliance.EvaluateAsync(_db, _claim.Id)).IsCompliant);
    }

    [TestMethod]
    public async Task UnlinkingExclusiveEvidenceRemovesItFromTheClaimButKeepsAuditRecords()
    {
        var link = await Register("wrong.pdf", AttachmentCategory.Invoice);
        var attachment = await _db.Attachments.SingleAsync();
        await _evidence.UnlinkAsync(_claim.Id, _item.Id, link.AttachmentLinkId, _actor);
        Assert.IsNotNull((await _db.AttachmentLinks.SingleAsync()).RemovedAt);
        Assert.IsNotNull((await _db.Attachments.SingleAsync()).DeletedAt);
        Assert.IsTrue(File.Exists(_storage.GetFilePhysicalPath(attachment.StoragePath, true)));
        Assert.AreEqual(1, await _db.InvoiceDocuments.CountAsync());
        Assert.AreEqual(DocumentProcessingJobStatus.Cancelled, (await _db.DocumentProcessingJobs.SingleAsync()).Status);
        Assert.AreEqual(0, (await ExpenseInvoiceCompliance.EvaluateAsync(_db, _claim.Id)).InvalidAttachmentIds.Count);
        await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => _evidence.RegisterAsync(_claim.Id, _item.Id, attachment.StoragePath, attachment.OriginalFileName, AttachmentCategory.Invoice, _actor));
    }

    [TestMethod]
    public async Task WrongOwnerCrossClaimDeletedItemAndTypeSpoofFailBeforeRegistration()
    {
        var path = await Store("safe.pdf");
        var stranger = new User { Id = "other", DisplayName = "Other", AvatarRelativePath = User.DefaultAvatarPath };
        await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => _evidence.RegisterAsync(_claim.Id, _item.Id, path, "safe.pdf", AttachmentCategory.Invoice, stranger));
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _evidence.RegisterAsync(_claim.Id, _item.Id, path, "safe.pdf", (AttachmentCategory)999, _actor));
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _evidence.RegisterAsync(_claim.Id, _item.Id, path, "../bad.pdf", AttachmentCategory.Invoice, _actor));
        _item.IsDeleted = true; await _db.SaveChangesAsync();
        await Assert.ThrowsExactlyAsync<KeyNotFoundException>(() => _evidence.RegisterAsync(_claim.Id, _item.Id, path, "safe.pdf", AttachmentCategory.Invoice, _actor));
        _item.IsDeleted = false; _claim.BusinessStatus = ExpenseClaimBusinessStatus.FinanceReview; await _db.SaveChangesAsync();
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _evidence.RegisterAsync(_claim.Id, _item.Id, path, "safe.pdf", AttachmentCategory.Invoice, _actor));
        Assert.AreEqual(0, await _db.Attachments.CountAsync());
    }

    [TestMethod]
    public async Task ExistingSelectionRejectsCrossClaimAndBatchRollsBack()
    {
        var local = await Register("local.pdf", AttachmentCategory.General);
        var otherClaim = new ExpenseClaim { ClaimNo = "EVIDENCE-2", Title = "Other", SubmitterId = _actor.Id, SubmitterDisplayName = _actor.DisplayName };
        var otherItem = NewItem(otherClaim, 1, 50); _db.AddRange(otherClaim, otherItem); await _db.SaveChangesAsync();
        var remote = await _evidence.RegisterAsync(otherClaim.Id, otherItem.Id, await Store("remote.pdf"), "remote.pdf", AttachmentCategory.General, _actor);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _evidence.LinkExistingAsync(_claim.Id, _item.Id, [local.AttachmentLinkId, remote.AttachmentLinkId], true, _actor));
        Assert.AreEqual(0, await _db.InvoiceDocuments.CountAsync());
        var path = (await _db.Attachments.SingleAsync(value => value.Links.Any(link => link.Id == remote.AttachmentLinkId))).StoragePath;
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _evidence.RegisterAsync(_claim.Id, _item.Id, path, "remote.pdf", AttachmentCategory.General, _actor));
    }

    [TestMethod]
    public async Task MalformedOfdRollsBackRegistrationLinksJobsAndAudit()
    {
        var path = await Store("invalid.ofd");
        var auditBefore = await _db.AuditEntries.CountAsync();
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => _evidence.RegisterAsync(_claim.Id, _item.Id, path, "invalid.ofd", AttachmentCategory.Invoice, _actor));
        _db.ChangeTracker.Clear();
        Assert.AreEqual(0, await _db.Attachments.CountAsync()); Assert.AreEqual(0, await _db.AttachmentLinks.CountAsync());
        Assert.AreEqual(0, await _db.InvoiceDocuments.CountAsync()); Assert.AreEqual(0, await _db.ExpenseItemEvidenceLinks.CountAsync());
        Assert.AreEqual(auditBefore, await _db.AuditEntries.CountAsync());
    }

    [TestMethod]
    public async Task StaleItemRootRejectsMutationWithoutExtraEvidence()
    {
        var existing = await Register("existing.pdf", AttachmentCategory.General);
        await _db.ExpenseItems.Where(value => value.Id == _item.Id).ExecuteUpdateAsync(setters => setters.SetProperty(value => value.Version, value => value.Version + 1));
        await Assert.ThrowsExactlyAsync<DbUpdateConcurrencyException>(() => _evidence.LinkExistingAsync(_claim.Id, _item.Id, [existing.AttachmentLinkId], false, _actor));
        _db.ChangeTracker.Clear();
        Assert.AreEqual(1, await _db.ExpenseItemEvidenceLinks.CountAsync());
    }

    [TestMethod]
    public async Task RejectedDeletedOrNonVaultExistingAttachmentsCannotBeSelected()
    {
        var link = await Register("safe.pdf", AttachmentCategory.General);
        var attachment = await _db.Attachments.SingleAsync();
        attachment.ScanStatus = AttachmentScanStatus.Rejected; await _db.SaveChangesAsync();
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _evidence.LinkExistingAsync(_claim.Id, _item.Id, [link.AttachmentLinkId], false, _actor));
        attachment.ScanStatus = AttachmentScanStatus.NotScanned; attachment.DeletedAt = DateTime.UtcNow; await _db.SaveChangesAsync();
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _evidence.LinkExistingAsync(_claim.Id, _item.Id, [link.AttachmentLinkId], false, _actor));
        Assert.AreEqual(0, await _db.InvoiceDocuments.CountAsync());
    }

    [TestMethod]
    public async Task SupportingFileCannotBeConvertedBySpoofingItsCategory()
    {
        var link = await Register("payment.pdf", AttachmentCategory.PaymentRecord);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _evidence.LinkExistingAsync(_claim.Id, _item.Id, [link.AttachmentLinkId], true, _actor));
        Assert.AreEqual(0, await _db.InvoiceDocuments.CountAsync());
        Assert.AreEqual(AttachmentCategory.PaymentRecord, (await _db.AttachmentLinks.SingleAsync()).Category);
    }

    [TestMethod]
    public async Task UnlinkingPromotedInvoicePreservesItsOriginalGeneralEvidence()
    {
        var general = await Register("shared.pdf", AttachmentCategory.General);
        var promoted = (await _evidence.LinkExistingAsync(_claim.Id, _item.Id, [general.AttachmentLinkId], true, _actor)).Single();
        var invoiceLink = await _db.AttachmentLinks.SingleAsync(link => link.AttachmentId == general.AttachmentLink!.AttachmentId && link.Category == AttachmentCategory.Invoice);
        await _evidence.UnlinkAsync(_claim.Id, _item.Id, invoiceLink.Id, _actor);
        _db.ChangeTracker.Clear();
        Assert.IsNull((await _db.AttachmentLinks.FindAsync(general.AttachmentLinkId))!.RemovedAt);
        Assert.IsNotNull((await _db.AttachmentLinks.FindAsync(invoiceLink.Id))!.RemovedAt);
        Assert.IsNull((await _db.Attachments.SingleAsync()).DeletedAt);
        Assert.IsNotNull((await _db.ExpenseItemEvidenceLinks.FindAsync(promoted.Id))!.RemovedAt);
    }

    [TestMethod]
    public async Task ExistingInvoiceCannotBeLinkedAsSupportingEvidence()
    {
        var invoice = await Register("invoice.pdf", AttachmentCategory.Invoice);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _evidence.LinkExistingAsync(_claim.Id, _item.Id, [invoice.AttachmentLinkId], false, _actor));
        Assert.AreEqual(AttachmentCategory.Invoice, (await _db.AttachmentLinks.SingleAsync()).Category);
    }

    [TestMethod]
    public async Task LegacyOfficeEvidenceRemainsAuditableButCannotBeNewlyLinkedAndBatchIsAtomic()
    {
        var safe = await Register("safe.pdf", AttachmentCategory.PaymentRecord);
        var priorEvidence = await _db.ExpenseItemEvidenceLinks.SingleAsync(value => value.AttachmentLinkId == safe.AttachmentLinkId && value.ExpenseItemId == _item.Id);
        priorEvidence.RemovedAt = DateTime.UtcNow; await _db.SaveChangesAsync();
        var legacyAttachment = new Attachment
        {
            StorageArea = AttachmentStorageArea.Vault, ScanStatus = AttachmentScanStatus.NotScanned, Size = 100,
            StoragePath = "legacy/audit.xlsx", OriginalFileName = "audit.xlsx", Sha256 = new string('c', 64),
            UploadedById = _actor.Id, UploadedByDisplayName = _actor.DisplayName,
            Links = { new AttachmentLink { OwnerType = AttachmentOwnerType.ExpenseClaim, OwnerId = _claim.Id.ToString(), Category = AttachmentCategory.PaymentRecord, CreatedById = _actor.Id, CreatedByDisplayName = _actor.DisplayName } }
        };
        _db.Attachments.Add(legacyAttachment); await _db.SaveChangesAsync();
        var legacyLink = legacyAttachment.Links.Single();
        Assert.AreEqual("audit.xlsx", (await _db.AttachmentLinks.Include(value => value.Attachment).SingleAsync(value => value.Id == legacyLink.Id)).Attachment!.OriginalFileName);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _evidence.LinkExistingAsync(_claim.Id, _item.Id, [safe.AttachmentLinkId, legacyLink.Id], false, _actor));
        _db.ChangeTracker.Clear();
        Assert.IsFalse(await _db.ExpenseItemEvidenceLinks.AnyAsync(value => value.AttachmentLinkId == safe.AttachmentLinkId && value.ExpenseItemId == _item.Id && value.RemovedAt == null));
        Assert.IsFalse(await _db.ExpenseItemEvidenceLinks.AnyAsync(value => value.AttachmentLinkId == legacyLink.Id && value.ExpenseItemId == _item.Id && value.RemovedAt == null));
        Assert.IsNull((await _db.AttachmentLinks.Include(value => value.Attachment).SingleAsync(value => value.Id == legacyLink.Id)).Attachment!.DeletedAt);
    }

    [TestMethod]
    public async Task UnlinkingExclusiveEvidenceDoesNotAllowRelinkingADeletedFile()
    {
        var link = await Register("support.pdf", AttachmentCategory.General);
        await _evidence.UnlinkAsync(_claim.Id, _item.Id, link.AttachmentLinkId, _actor);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            _evidence.LinkExistingAsync(_claim.Id, _item.Id, [link.AttachmentLinkId], false, _actor));
        Assert.AreEqual(1, await _db.ExpenseItemEvidenceLinks.CountAsync());
        Assert.IsNotNull((await _db.AttachmentLinks.FindAsync(link.AttachmentLinkId))!.RemovedAt);
        Assert.IsNotNull((await _db.Attachments.SingleAsync()).DeletedAt);
        Assert.AreEqual(2, await _db.AuditEntries.CountAsync(value => value.Action == "ItemEvidenceLinked" || value.Action == "ItemEvidenceUnlinked"));
    }

    [TestMethod]
    public async Task SqliteUpgradeAndDownKeepLegacyEvidenceUnassignedAndBothProvidersHaveNoPendingModel()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:"); await connection.OpenAsync();
        await using var db = new SqliteContext(new DbContextOptionsBuilder<SqliteContext>().UseSqlite(connection).Options);
        var migrations = db.Database.GetMigrations().ToArray();
        var evidenceMigration = migrations.Single(value => value.EndsWith("AddExpenseItemEvidenceLinks", StringComparison.Ordinal));
        var previousMigration = migrations[Array.IndexOf(migrations, evidenceMigration) - 1];
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync(previousMigration);
        db.Attachments.Add(new Attachment { StoragePath = "legacy/read-only.pdf", OriginalFileName = "read-only.pdf", Sha256 = new string('a', 64), Links = { new AttachmentLink { OwnerType = AttachmentOwnerType.ExpenseClaim, OwnerId = Guid.NewGuid().ToString(), Category = AttachmentCategory.General } } });
        await db.SaveChangesAsync();
        await migrator.MigrateAsync(evidenceMigration);
        Assert.AreEqual(1, await db.AttachmentLinks.CountAsync());
        Assert.AreEqual(0, await db.ExpenseItemEvidenceLinks.CountAsync());
        Assert.IsFalse(db.Database.HasPendingModelChanges());
        await migrator.MigrateAsync(previousMigration);
        await migrator.MigrateAsync(evidenceMigration);
        using var mysql = new Aiursoft.EmployeeCenter.MySql.MySqlContext(new DbContextOptionsBuilder<Aiursoft.EmployeeCenter.MySql.MySqlContext>()
            .UseMySql("Server=localhost;Database=evidence;User=root;", new MySqlServerVersion(new Version(8, 0, 0))).Options);
        Assert.IsFalse(mysql.Database.HasPendingModelChanges());
        var sql = mysql.GetService<IMigrator>().GenerateScript(toMigration: mysql.Database.GetMigrations().Single(value => value.EndsWith("AddExpenseItemEvidenceLinks", StringComparison.Ordinal)));
        StringAssert.Contains(sql, "ExpenseItemEvidenceLinks");
    }

    private ExpenseItem NewItem(ExpenseClaim claim, int sequence, decimal amount) => new() { ExpenseClaim = claim, Sequence = sequence, ExpenseDate = DateTime.UtcNow.Date, CategoryCode = "Transport", Description = "Train", OriginalAmount = amount, ReimbursableAmount = amount };
    private Task<string> Store(string name) => StoreWithContent(name, Guid.NewGuid().ToString());
    private async Task<string> StoreWithContent(string name, string content)
    {
        var path = $"business-attachments/{_actor.Id}/{Guid.NewGuid():N}-{name}";
        await _storage.SaveFromStream(path, new MemoryStream(System.Text.Encoding.UTF8.GetBytes($"%PDF-1.4 {content}")), true);
        return path;
    }
    private async Task<ExpenseItemEvidenceLink> Register(string name, AttachmentCategory category) => await _evidence.RegisterAsync(_claim.Id, _item.Id, await Store(name), name, category, _actor);
    private async Task<InvoiceDocument> DocumentFor(ExpenseItemEvidenceLink link) => await _db.InvoiceDocuments.SingleAsync(value => value.PrimaryAttachment!.Links.Any(claimLink => claimLink.Id == link.AttachmentLinkId));
    private async Task Confirm(InvoiceDocument document, decimal amount) => await _invoices.ConfirmAsync(document.Id, document.Version, InvoiceDocumentType.Other, null, Guid.NewGuid().ToString("N"), "Rail company", "SELLER-TAX", null, DateTime.UtcNow.Date.AddDays(-1), null, null, amount, "CNY", _actor);
    private async Task ConfirmAllocate(ExpenseItemEvidenceLink link, ExpenseItem item, decimal amount)
    {
        var document = await DocumentFor(link); await Confirm(document, amount);
        var candidates = await _db.InvoiceDuplicateCandidates.Where(value => value.Disposition != InvoiceDuplicateDisposition.Cleared).ToListAsync();
        if (candidates.Count > 0)
        {
            var reviewer = new User { Id = "independent-finance", DisplayName = "Finance", AvatarRelativePath = User.DefaultAvatarPath };
            _db.Users.Add(reviewer); await _db.SaveChangesAsync();
            foreach (var candidate in candidates)
                await new InvoiceDuplicateService(_db, new AuditService(_db), new OutboxService(_db)).ResolveAsync(candidate.Id, candidate.Version, InvoiceDuplicateDisposition.Cleared, "Distinct outward and return journeys reviewed", reviewer, true);
        }
        await _invoices.AllocateAsync(document.Id, item.Id, amount, _actor);
    }
}
