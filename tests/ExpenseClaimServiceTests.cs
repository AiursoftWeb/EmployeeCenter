using Aiursoft.EmployeeCenter.Services.Auditing;
using System.Security.Cryptography;
using Aiursoft.EmployeeCenter.Services.Expenses;
using Aiursoft.EmployeeCenter.Services.FileStorage;
using Aiursoft.EmployeeCenter.Services.Messaging;
using Aiursoft.EmployeeCenter.Services.Payments;
using Aiursoft.EmployeeCenter.Services.Invoices;
using Aiursoft.EmployeeCenter.Services.ProjectFinance;
using Aiursoft.EmployeeCenter.Services.ProjectManagement;
using Aiursoft.EmployeeCenter.Sqlite;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Caching.Memory;

namespace Aiursoft.EmployeeCenter.Tests;

[TestClass]
public class ExpenseClaimServiceTests
{
    private SqliteConnection _connection = null!;
    private SqliteContext _db = null!;
    private ExpenseClaimService _service = null!;
    private ExpenseOcrValidationService _ocrGate = null!;
    private ProjectFinanceService _projectFinanceService = null!;
    private StorageService _storage = null!;
    private string _storageRoot = null!;
    private User _submitter = null!;
    private User _approver = null!;
    private User _finance = null!;
    private CompanyEntity _company = null!;
    private CostObject _costObject = null!;

    [TestInitialize]
    public async Task Initialize()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        await _connection.OpenAsync();
        var options = new DbContextOptionsBuilder<SqliteContext>().UseSqlite(_connection).Options;
        _db = new SqliteContext(options);
        await _db.Database.EnsureCreatedAsync();
        _storageRoot = Path.Combine(Path.GetTempPath(), $"EmployeeCenterExpenseInvoice_{Guid.NewGuid():N}");
        var storageConfiguration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Storage:Path"] = _storageRoot })
            .Build();
        _storage = new StorageService(
            new FeatureFoldersProvider(new StorageRootPathProvider(storageConfiguration)),
            new FileLockProvider(new MemoryCache(new MemoryCacheOptions())),
            new EphemeralDataProtectionProvider(),
            storageConfiguration);

        _approver = CreateUser("expense-approver", "Expense Approver");
        _finance = CreateUser("expense-finance", "Expense Finance");
        _submitter = CreateUser("expense-submitter", "Expense Submitter");
        _submitter.ManagerId = _approver.Id;
        _submitter.BankName = "Test Bank - Suzhou Branch";
        _submitter.BankAccountName = "Expense Submitter";
        _submitter.BankAccount = "6222022026000123456";
        _company = new CompanyEntity { CompanyName = "Expense Company", EntityCode = "EXPENSE-COMPANY", CanOwnProjects = true };
        var customer = new Customer { Code = "EXPENSE-CUSTOMER", LegalName = "Expense Customer", CompanyEntity = new CompanyEntity { CompanyName = "Test Customer Company", EntityCode = $"TEST-CUSTOMER-{Guid.NewGuid():N}", CustomerCode = $"TEST-CUSTOMER-{Guid.NewGuid():N}", CanBeCustomer = true, IsActive = true } };
        var project = new Project
        {
            Code = "PRJ-2026-5001",
            Name = "Expense Project",
            Type = ProjectType.SoftwareDevelopment,
            Status = ProjectStatus.Active,
            Customer = customer,
            OwningCompanyEntity = _company,
            ManagerId = _approver.Id
        };
        _costObject = new CostObject
        {
            Code = project.Code,
            Name = project.Name,
            Kind = CostObjectKind.Project,
            CompanyEntity = _company,
            Project = project
        };
        project.CostObject = _costObject;
        project.Members.Add(new ProjectMember
        {
            UserId = _submitter.Id,
            UserDisplayName = _submitter.DisplayName,
            Role = ProjectMemberRole.Member
        });
        _db.AddRange(_submitter, _approver, _finance, project,
            new CurrencyDefinition { Code = "CNY", Name = "Chinese Yuan", Symbol = "¥", DisplayOrder = 10 },
            new CurrencyDefinition { Code = "USD", Name = "US Dollar", Symbol = "$", DisplayOrder = 20 });
        await _db.SaveChangesAsync();
        var sequenceService = new DocumentSequenceService(_db);
        var auditService = new AuditService(_db);
        var outboxService = new OutboxService(_db);
        _projectFinanceService = new ProjectFinanceService(_db, auditService, outboxService, new Services.Currencies.CurrencyService(_db));
        var paymentService = new PaymentService(
            _db,
            sequenceService,
            _projectFinanceService,
            auditService,
            outboxService,
            new Services.Currencies.CurrencyService(_db));
        var evidenceCleanupService = new ExpenseEvidenceCleanupService(_db, auditService, outboxService);
        var currencyService = new Services.Currencies.CurrencyService(_db);
        var exchangeRateService = new Services.Currencies.ExchangeRateService(_db);
        _ocrGate = new ExpenseOcrValidationService(_db, new AuditService(_db), new OutboxService(_db));
        _service = new ExpenseClaimService(
            _db,
            sequenceService,
            auditService,
            outboxService,
            _projectFinanceService,
            paymentService,
            evidenceCleanupService,
            currencyService,
            exchangeRateService,
            new CityCatalogService());
    }

    [TestMethod]
    public async Task ProblemItemReturnsWholeClaimAndApplicantCanEditAndResubmit()
    {
        var claim = await CreateSubmittedClaimAsync((450m, ExpensePaymentSourceCodes.EmployeePersonalAdvance));
        var finance = await MoveToFinanceAsync(claim.Id);
        // Regression after submission models a pre-policy pending claim with insufficient evidence.
        var document = await _db.InvoiceDocuments.SingleAsync();
        document.VerificationStatus = InvoiceVerificationStatus.Pending;
        await _db.SaveChangesAsync();
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            _service.ActOnTaskAsync(finance.Id, ExpenseApprovalTaskStatus.Approved, "Blocked", _finance, true));
        await _service.ActOnTaskAsync(finance.Id, ExpenseApprovalTaskStatus.Returned, "Please supply an invoice", _finance, true);
        _db.ChangeTracker.Clear();
        claim = await _db.ExpenseClaims.Include(value => value.ApprovalTasks).SingleAsync(value => value.Id == claim.Id);
        Assert.AreEqual(ExpenseClaimBusinessStatus.Returned, claim.BusinessStatus);
        Assert.AreEqual(ExpenseApprovalTaskStatus.Returned, claim.ApprovalTasks.Single(task => task.Id == finance.Id).Status);
        Assert.IsFalse(await _db.Payments.AnyAsync());
        await _service.UpdateDraftAsync(claim.Id, claim.Version, "Corrected", "Added evidence", "CNY", _company.Id, _submitter);
        var restoredDocument = await _db.InvoiceDocuments.SingleAsync(value => value.Id == document.Id);
        restoredDocument.VerificationStatus = InvoiceVerificationStatus.MachineConfirmed;
        await _db.SaveChangesAsync();
        var restoredCompliance = await ExpenseInvoiceCompliance.EvaluateAsync(_db, claim.Id);
        Assert.IsTrue(restoredCompliance.IsCompliant, $"covered={string.Join(',', restoredCompliance.Items.Select(item => item.Covered))}; invalid={restoredCompliance.InvalidAttachmentIds.Count}");
        await _service.SubmitAsync(claim.Id, claim.Version, _submitter);
        await _ocrGate.EvaluateAsync(claim.Id);
        _db.ChangeTracker.Clear();
        var secondFinance = await MoveToFinanceAsync(claim.Id);
        Assert.AreEqual(2, secondFinance.Attempt);
        await _service.ActOnTaskAsync(secondFinance.Id, ExpenseApprovalTaskStatus.Approved, "Corrected evidence", _finance, true);
        Assert.AreEqual(4, await _db.ExpenseApprovalTasks.CountAsync());
        Assert.AreEqual(1, await _db.Payments.CountAsync());
    }

    [TestMethod]
    public async Task WithdrawnClaimCanBeEditedAndResubmittedWithFreshApprovalAttempt()
    {
        var claim = await CreateSubmittedClaimAsync((100m, ExpensePaymentSourceCodes.EmployeePersonalAdvance));
        Assert.AreEqual(ExpenseClaimBusinessStatus.ProjectApproval,
            (await _db.ExpenseClaims.FindAsync(claim.Id))!.BusinessStatus);
        _db.ChangeTracker.Clear();
        claim = await _db.ExpenseClaims.Include(item => item.ApprovalTasks).SingleAsync(item => item.Id == claim.Id);
        Assert.AreEqual(1, claim.ApprovalTasks.Max(task => task.Attempt));
        Assert.AreEqual(2, claim.ApprovalTasks.Count(task => task.Status is ExpenseApprovalTaskStatus.Pending or ExpenseApprovalTaskStatus.Waiting));

        await _service.WithdrawAsync(claim.Id, _submitter);
        _db.ChangeTracker.Clear();
        claim = await _db.ExpenseClaims.Include(item => item.ApprovalTasks).SingleAsync(item => item.Id == claim.Id);
        Assert.AreEqual(ExpenseClaimBusinessStatus.Withdrawn, claim.BusinessStatus);
        Assert.IsTrue(claim.ApprovalTasks.Where(task => task.Attempt == 1).All(task => task.Status == ExpenseApprovalTaskStatus.Cancelled));

        await _service.UpdateDraftAsync(claim.Id, claim.Version, "Withdrawn and corrected", "Updated after withdrawal", "CNY", _company.Id, _submitter);
        _db.ChangeTracker.Clear();
        claim = await _db.ExpenseClaims.SingleAsync(item => item.Id == claim.Id);
        Assert.AreEqual("Withdrawn and corrected", claim.Title);
        await _service.SubmitAsync(claim.Id, claim.Version, _submitter);
        Assert.AreEqual(ExpenseOcrGateOutcome.Promoted, await _ocrGate.EvaluateAsync(claim.Id));

        _db.ChangeTracker.Clear();
        claim = await _db.ExpenseClaims.Include(item => item.ApprovalTasks).SingleAsync(item => item.Id == claim.Id);
        Assert.AreEqual(ExpenseClaimBusinessStatus.ProjectApproval, claim.BusinessStatus);
        Assert.IsTrue(claim.ApprovalTasks.Where(task => task.Attempt == 1).All(task => task.Status == ExpenseApprovalTaskStatus.Cancelled));
        Assert.AreEqual(2, claim.ApprovalTasks.Max(task => task.Attempt));
        Assert.AreEqual(2, claim.ApprovalTasks.Count(task => task.Attempt == 2 && task.Status is ExpenseApprovalTaskStatus.Pending or ExpenseApprovalTaskStatus.Waiting));
        Assert.IsTrue(await _db.AuditEntries.AnyAsync(entry => entry.TargetId == claim.Id.ToString() && entry.Action == "Withdrawn"));
        Assert.IsTrue(await _db.AuditEntries.AnyAsync(entry => entry.TargetId == claim.Id.ToString() && entry.Action == "DraftUpdated"));
    }

    [TestMethod]
    public async Task ReturningUncoveredClaimRollsBackTaskAndAuditOnSaveFailure()
    {
        var claim = await CreateSubmittedClaimAsync((100m, ExpensePaymentSourceCodes.EmployeePersonalAdvance));
        var finance = await MoveToFinanceAsync(claim.Id);
        var document = await _db.InvoiceDocuments.SingleAsync();
        document.VerificationStatus = InvoiceVerificationStatus.Pending;
        await _db.SaveChangesAsync();
        var auditCount = await _db.AuditEntries.CountAsync();
        var outboxCount = await _db.OutboxMessages.CountAsync();
        var historyCount = await _db.ExpenseClaimStatusHistories.CountAsync();
        await _db.Database.ExecuteSqlRawAsync("""
            CREATE TRIGGER FailExpenseReturn BEFORE UPDATE ON ExpenseClaims
            WHEN NEW.BusinessStatus = 5
            BEGIN SELECT RAISE(ABORT, 'Simulated return failure'); END;
            """);
        await Assert.ThrowsExactlyAsync<DbUpdateException>(() => _service.ActOnTaskAsync(finance.Id,
            ExpenseApprovalTaskStatus.Returned, "Provide evidence", _finance, true));
        _db.ChangeTracker.Clear();
        Assert.AreEqual(ExpenseClaimBusinessStatus.FinanceReview, (await _db.ExpenseClaims.FindAsync(claim.Id))!.BusinessStatus);
        Assert.AreEqual(ExpenseApprovalTaskStatus.Pending, (await _db.ExpenseApprovalTasks.FindAsync(finance.Id))!.Status);
        Assert.AreEqual(auditCount, await _db.AuditEntries.CountAsync());
        Assert.AreEqual(outboxCount, await _db.OutboxMessages.CountAsync());
        Assert.AreEqual(historyCount, await _db.ExpenseClaimStatusHistories.CountAsync());
        await _db.Database.ExecuteSqlRawAsync("DROP TRIGGER FailExpenseReturn;");
    }

    [TestMethod]
    [DataRow("missing")]
    [DataRow("general")]
    [DataRow("payment-record")]
    [DataRow("itinerary")]
    [DataRow("unprocessed")]
    [DataRow("unconfirmed")]
    [DataRow("duplicate")]
    [DataRow("semantic-candidate")]
    [DataRow("no-allocation")]
    [DataRow("partial")]
    [DataRow("missing-company-item")]
    [DataRow("foreign-document")]
    [DataRow("foreign-item")]
    [DataRow("deleted-item")]
    [DataRow("workspace-attachment")]
    [DataRow("removed-link")]
    [DataRow("deleted-attachment")]
    [DataRow("rejected-attachment")]
    [DataRow("released-allocation")]
    [DataRow("document-overallocated")]
    [DataRow("currency-mismatch")]
    [DataRow("legacy-exception")]
    [DataRow("exact")]
    public async Task MandatoryEvidencePolicyUsesOnlyValidSameClaimInvoices(string scenario)
    {
        var claim = await _service.CreateDraftAsync("Mandatory invoices", null, "CNY", _company.Id, _submitter);
        await _service.AddItemAsync(claim.Id, DateTime.UtcNow.Date, "Other", "Personal", null,
            100m, "CNY", 1m, 100m, ExpensePaymentSourceCodes.EmployeePersonalAdvance, _costObject.Id, _submitter);
        await _service.AddItemAsync(claim.Id, DateTime.UtcNow.Date, "Other", "Company paid", null,
            25m, "CNY", 1m, 25m, ExpensePaymentSourceCodes.CompanyBankTransfer, _costObject.Id, _submitter);
        await ExpenseInvoiceFixture.AddConfirmedAsync(_db, claim.Id);
        var docs = await _db.InvoiceDocuments.Include(value => value.PrimaryAttachment)!.ThenInclude(value => value!.Links)
            .Include(value => value.Allocations).Where(value => value.ExpenseClaimId == claim.Id).OrderByDescending(value => value.GrossAmount).ToListAsync();
        var document = docs[0];
        var allocation = document.Allocations.SingleOrDefault();
        var link = document.PrimaryAttachment!.Links.Single();
        switch (scenario)
        {
            case "missing":
            case "legacy-exception":
                foreach (var doc in docs) doc.PrimaryAttachment!.Links.Single().RemovedAt = DateTime.UtcNow;
                break;
            case "general": link.Category = AttachmentCategory.General; break;
            case "payment-record": link.Category = AttachmentCategory.PaymentRecord; break;
            case "itinerary": link.Category = AttachmentCategory.TripRecord; break;
            case "unprocessed":
                if (allocation != null) _db.InvoiceAllocations.Remove(allocation); _db.InvoiceDocuments.Remove(document); break;
            case "unconfirmed": document.VerificationStatus = InvoiceVerificationStatus.Pending; break;
            case "duplicate": document.DuplicateStatus = InvoiceDuplicateStatus.IdentityDuplicate; break;
            case "semantic-candidate":
                _db.InvoiceDuplicateCandidates.Add(new InvoiceDuplicateCandidate
                {
                    FirstDocumentId = docs[0].Id, SecondDocumentId = docs[1].Id, RuleCode = "TEST", Reasons = "Unresolved",
                    DetectorVersion = "test", FirstDocumentFingerprint = docs[0].FileSha256, SecondDocumentFingerprint = docs[1].FileSha256
                });
                break;
            case "no-allocation": break;
            case "partial": document.GrossAmount = 99.99m; break;
            case "missing-company-item": docs[1].ExpenseItemId = null; break;
            case "foreign-document":
            case "foreign-item":
                var otherClaim = await _service.CreateDraftAsync("Other claim", null, "CNY", _company.Id, _submitter);
                if (scenario == "foreign-document") document.ExpenseClaimId = otherClaim.Id;
                else
                {
                    await _service.AddItemAsync(otherClaim.Id, DateTime.UtcNow.Date, "Other", "Other", null,
                        100m, "CNY", 1m, 100m, ExpensePaymentSourceCodes.EmployeePersonalAdvance, _costObject.Id, _submitter);
                    document.ExpenseItemId = (await _db.ExpenseItems.SingleAsync(value => value.ExpenseClaimId == otherClaim.Id)).Id;
                }
                break;
            case "deleted-item":
                (await _db.ExpenseItems.SingleAsync(value => value.Id == document.ExpenseItemId)).IsDeleted = true; break;
            case "workspace-attachment": document.PrimaryAttachment.StorageArea = AttachmentStorageArea.Workspace; break;
            case "removed-link": link.RemovedAt = DateTime.UtcNow; break;
            case "deleted-attachment": document.PrimaryAttachment.DeletedAt = DateTime.UtcNow; break;
            case "rejected-attachment": document.PrimaryAttachment.ScanStatus = AttachmentScanStatus.Rejected; break;
            case "released-allocation": document.ExpenseItemId = null; break;
            case "document-overallocated": document.GrossAmount = 99; break;
            case "currency-mismatch": document.Currency = "USD"; break;
        }
        if (scenario == "legacy-exception")
        {
            foreach (var item in await _db.ExpenseItems.Where(value => value.ExpenseClaimId == claim.Id).ToListAsync())
                _db.ExpenseNoInvoiceExceptions.Add(new ExpenseNoInvoiceException
                {
                    ExpenseItemId = item.Id, Status = NoInvoiceExceptionStatus.Approved, ReasonCode = NoInvoiceReasonCode.Emergency,
                    Explanation = "Old approval", RequestedById = _submitter.Id, RequestedByDisplayName = _submitter.DisplayName
                });
        }
        claim.InvoiceComplianceStatus = ExpenseInvoiceComplianceStatus.Compliant;
        await _db.SaveChangesAsync();
        var snapshot = await ExpenseInvoiceCompliance.EvaluateAsync(_db, claim.Id);
        Assert.AreEqual(scenario is "exact" or "no-allocation", snapshot.IsCompliant);
        Assert.AreEqual(scenario == "deleted-item" ? 1 : 2, snapshot.Items.Count);
        if (scenario == "partial") Assert.AreEqual(99.99m, snapshot.Items.Single(item => item.Required == 100m).Covered);
        if (scenario == "missing-company-item") Assert.IsFalse(snapshot.Items.Single(item => item.Required == 25m).IsCovered);
        var audits = await _db.AuditEntries.CountAsync();
        var outbox = await _db.OutboxMessages.CountAsync();
        var history = await _db.ExpenseClaimStatusHistories.CountAsync();
        if (scenario is "missing" or "general" or "payment-record" or "itinerary" or "unprocessed" or "missing-company-item" or "foreign-document" or "foreign-item" or "deleted-item" or "workspace-attachment" or "removed-link" or "deleted-attachment" or "rejected-attachment" or "released-allocation" or "legacy-exception")
        {
            var error = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _service.SubmitAsync(claim.Id, claim.Version, _submitter));
            Assert.AreEqual(ExpenseInvoiceCompliance.SubmissionRequiredMessage, error.Message);
            Assert.IsFalse(_db.ChangeTracker.HasChanges());
            Assert.AreEqual(ExpenseClaimBusinessStatus.Draft, claim.BusinessStatus);
            Assert.AreEqual(0, await _db.ExpenseApprovalTasks.CountAsync());
            Assert.AreEqual(0, await _db.ExpenseStandardEvaluations.CountAsync());
            Assert.AreEqual(0, await _db.Payments.CountAsync());
            Assert.AreEqual(audits, await _db.AuditEntries.CountAsync());
            Assert.AreEqual(outbox, await _db.OutboxMessages.CountAsync());
            Assert.AreEqual(history, await _db.ExpenseClaimStatusHistories.CountAsync());
        }
        else
        {
            await _service.SubmitAsync(claim.Id, claim.Version, _submitter);
            Assert.AreEqual(ExpenseClaimBusinessStatus.InvoiceRecognition, claim.BusinessStatus);
            Assert.AreEqual(0, await _db.ExpenseApprovalTasks.CountAsync());
        }
    }

    [TestMethod]
    public async Task SubmittedOfdInvoicesEnterRecognitionBeforeOcrConfirmation()
    {
        var claim = await _service.CreateDraftAsync("OFD recognition", null, "CNY", _company.Id, _submitter);
        var item = await _service.AddItemAndReturnAsync(
            claim.Id, DateTime.UtcNow.Date, "Other", "OFD invoice", null,
            100m, "CNY", 1m, 100m, ExpensePaymentSourceCodes.EmployeePersonalAdvance,
            _costObject.Id, _submitter, null);
        var attachment = new Attachment
        {
            StoragePath = $"business-attachments/{_submitter.Id}/{Guid.NewGuid():N}-invoice.ofd",
            OriginalFileName = "invoice.ofd",
            Sha256 = Guid.NewGuid().ToString("N"),
            Size = 1,
            UploadedById = _submitter.Id,
            UploadedByDisplayName = _submitter.DisplayName
        };
        attachment.Links.Add(new AttachmentLink
        {
            OwnerType = AttachmentOwnerType.ExpenseClaim,
            OwnerId = claim.Id.ToString(),
            Category = AttachmentCategory.Invoice,
            CreatedById = _submitter.Id,
            CreatedByDisplayName = _submitter.DisplayName
        });
        var document = new InvoiceDocument
        {
            ExpenseClaimId = claim.Id,
            ExpenseItemId = item.Id,
            PrimaryAttachment = attachment,
            FileSha256 = attachment.Sha256,
            Currency = "CNY",
            DocumentFormat = InvoiceDocumentFormat.Ofd,
            ProcessingStatus = InvoiceDocumentProcessingStatus.Queued
        };
        document.ProcessingJob = new DocumentProcessingJob
        {
            Status = DocumentProcessingJobStatus.Pending,
            ProcessorVersion = "invoice-ocr-v1"
        };
        _db.InvoiceDocuments.Add(document);
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();
        claim = await _db.ExpenseClaims.SingleAsync(value => value.Id == claim.Id);

        await _service.SubmitAsync(claim.Id, claim.Version, _submitter);

        Assert.AreEqual(ExpenseClaimBusinessStatus.InvoiceRecognition,
            (await _db.ExpenseClaims.FindAsync(claim.Id))!.BusinessStatus);
        Assert.AreEqual(0, await _db.ExpenseApprovalTasks.CountAsync());
    }

    [TestMethod]
    public async Task BareDraftRemainsEditableButCannotSubmitAnyCategoryWithoutInvoices()
    {
        var claim = await _service.CreateDraftAsync("No invoices", null, "CNY", _company.Id, _submitter);
        await _service.AddItemAsync(claim.Id, DateTime.UtcNow.Date, "Other", "Company paid", null,
            25m, "CNY", 1m, 25m, ExpensePaymentSourceCodes.CompanyBankTransfer, _costObject.Id, _submitter);
        await _service.UpdateDraftAsync(claim.Id, claim.Version, "Editable without invoices", "Preparing", "CNY", _company.Id, _submitter);
        var error = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _service.SubmitAsync(claim.Id, claim.Version, _submitter));
        Assert.AreEqual(ExpenseInvoiceCompliance.SubmissionRequiredMessage, error.Message);
        Assert.AreEqual(0, await _db.ExpenseApprovalTasks.CountAsync());
        Assert.IsFalse(_db.ChangeTracker.HasChanges());
        await _service.UpdateDraftAsync(claim.Id, claim.Version, "Still editable", "Upload next", "CNY", _company.Id, _submitter);
        Assert.AreEqual(ExpenseClaimBusinessStatus.Draft, claim.BusinessStatus);
    }

    [TestCleanup]
    public async Task Cleanup()
    {
        await _db.DisposeAsync();
        await _connection.DisposeAsync();
        if (Directory.Exists(_storageRoot)) Directory.Delete(_storageRoot, recursive: true);
    }

    [TestMethod]
    [DataRow(ExpenseTransportMode.HighSpeedRail)]
    [DataRow(ExpenseTransportMode.ConventionalRail)]
    [DataRow(ExpenseTransportMode.Airplane)]
    [DataRow(ExpenseTransportMode.Coach)]
    [DataRow(ExpenseTransportMode.Bus)]
    [DataRow(ExpenseTransportMode.Subway)]
    [DataRow(ExpenseTransportMode.Ferry)]
    [DataRow(ExpenseTransportMode.Other)]
    public async Task TransportPersistsTrimmedRouteNumericModeAndActualTicketAmount(ExpenseTransportMode mode)
    {
        var claim = await _service.CreateDraftAsync("Transport", null, "CNY", _company.Id, _submitter);
        await _service.AddItemAsync(claim.Id, DateTime.UtcNow.Date, ExpenseCategoryCodes.Transport, "Train", null,
            60m, "CNY", 99m, 9999m, ExpensePaymentSourceCodes.EmployeePersonalAdvance, _costObject.Id, _submitter,
            new ExpenseItemDetailsInput(Transport: new ExpenseTransportInput(" 苏州 ", " 上海 ", mode)));
        _db.ChangeTracker.Clear();
        var item = await _db.ExpenseItems.Include(value => value.TransportDetail).SingleAsync(value => value.ExpenseClaimId == claim.Id);
        Assert.AreEqual("苏州", item.TransportDetail?.Origin);
        Assert.AreEqual("上海", item.TransportDetail?.Destination);
        Assert.AreEqual(mode, item.TransportDetail?.Mode);
        Assert.AreEqual(60m, item.OriginalAmount);
        Assert.AreEqual(60m, item.ReimbursableAmount);
        Assert.AreEqual(1m, item.ExchangeRate);
        using var metadata = System.Text.Json.JsonDocument.Parse((await _db.AuditEntries.SingleAsync(value => value.Action == "ItemAdded")).MetadataJson!);
        var transport = metadata.RootElement.GetProperty("TypedDetails").GetProperty("Transport");
        Assert.AreEqual("苏州", transport.GetProperty("Origin").GetString());
        Assert.AreEqual("上海", transport.GetProperty("Destination").GetString());
        Assert.AreEqual((int)mode, transport.GetProperty("Mode").GetInt32());
        Assert.IsFalse(metadata.RootElement.GetProperty("ComputedOriginalAmount").GetBoolean());
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _service.SubmitAsync(claim.Id, claim.Version, _submitter));
        await ExpenseInvoiceFixture.AddConfirmedAsync(_db, claim.Id);
        await _service.SubmitAsync(claim.Id, claim.Version, _submitter);
    }

    [TestMethod]
    public async Task TransportUsesLockedOriginalToClaimRateWithoutRecalculatingTicketTotal()
    {
        _db.ExchangeRateDefinitions.Add(new ExchangeRateDefinition
        {
            FromCurrencyCode = "USD", ToCurrencyCode = "CNY", Rate = 7.2m,
            EffectiveFrom = DateTime.UtcNow.Date.AddDays(-1), CreatedById = _finance.Id, CreatedByDisplayName = _finance.DisplayName
        });
        await _db.SaveChangesAsync();
        var claim = await _service.CreateDraftAsync("Transport FX", null, "CNY", _company.Id, _submitter);
        await _service.AddItemAsync(claim.Id, DateTime.UtcNow.Date, ExpenseCategoryCodes.Transport, "Ticket", null,
            60m, "USD", 999m, 999m, ExpensePaymentSourceCodes.EmployeePersonalAdvance, _costObject.Id, _submitter,
            new ExpenseItemDetailsInput(Transport: new ExpenseTransportInput("Suzhou", "Shanghai", ExpenseTransportMode.HighSpeedRail)));
        _db.ChangeTracker.Clear();
        var item = await _db.ExpenseItems.SingleAsync(value => value.ExpenseClaimId == claim.Id);
        Assert.AreEqual(60m, item.OriginalAmount);
        Assert.AreEqual(7.2m, item.ExchangeRate);
        Assert.AreEqual(432m, item.ReimbursableAmount);
    }

    [TestMethod]
    public async Task TransportServiceRejectsMissingOrInvalidDetailWithoutMutationIncludingOldOverload()
    {
        var claim = await _service.CreateDraftAsync("Invalid transport", null, "CNY", _company.Id, _submitter);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _service.AddItemAsync(claim.Id, DateTime.UtcNow.Date,
            ExpenseCategoryCodes.Transport, "Ticket", null, 60, "CNY", 1, 60,
            ExpensePaymentSourceCodes.EmployeePersonalAdvance, _costObject.Id, _submitter));
        foreach (var input in new[]
        {
            new ExpenseTransportInput("", "B", ExpenseTransportMode.Bus),
            new ExpenseTransportInput("A", " ", ExpenseTransportMode.Bus),
            new ExpenseTransportInput(new string('x', 201), "B", ExpenseTransportMode.Bus),
            new ExpenseTransportInput("A", new string('x', 201), ExpenseTransportMode.Bus),
            new ExpenseTransportInput("A", "B", 0), new ExpenseTransportInput("A", "B", (ExpenseTransportMode)999)
        })
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _service.AddItemAsync(claim.Id, DateTime.UtcNow.Date,
                ExpenseCategoryCodes.Transport, "Ticket", null, 60, "CNY", 1, 60,
                ExpensePaymentSourceCodes.EmployeePersonalAdvance, _costObject.Id, _submitter, new ExpenseItemDetailsInput(Transport: input)));
        Assert.AreEqual(0, await _db.ExpenseItems.CountAsync());
        Assert.AreEqual(0, await _db.ExpenseTransportDetails.CountAsync());
        Assert.AreEqual(0, await _db.AuditEntries.CountAsync(value => value.Action == "ItemAdded"));
    }

    [TestMethod]
    public async Task StandardLodgingCityIsCanonicalAndCustomCityIsPendingNormalization()
    {
        var standardClaim = await _service.CreateDraftAsync("Standard lodging", null, "CNY", _company.Id, _submitter);
        await _service.AddItemAsync(
            standardClaim.Id, DateTime.UtcNow.Date, ExpenseCategoryCodes.Lodging, "Hotel", "Merchant",
            500m, "CNY", 1m, 500m, ExpensePaymentSourceCodes.EmployeePersonalAdvance, _costObject.Id, _submitter,
            new ExpenseItemDetailsInput(Lodging: new ExpenseLodgingInput(
                DateTime.UtcNow.Date.AddDays(-2), DateTime.UtcNow.Date.AddDays(-1), "Forged city", "Hotel", "320500")));
        _db.ChangeTracker.Clear();
        var standard = await _db.ExpenseLodgingDetails.SingleAsync(detail => detail.ExpenseItem!.ExpenseClaimId == standardClaim.Id);
        Assert.AreEqual("320500", standard.CityCode);
        Assert.AreEqual("苏州市", standard.City);
        Assert.AreEqual("江苏省", standard.CityProvince);
        Assert.IsFalse(standard.CityNeedsNormalization);

        var taiwanClaim = await _service.CreateDraftAsync("Taiwan lodging", null, "CNY", _company.Id, _submitter);
        await _service.AddItemAsync(
            taiwanClaim.Id, DateTime.UtcNow.Date, ExpenseCategoryCodes.Lodging, "Hotel", "Merchant",
            500m, "CNY", 1m, 500m, ExpensePaymentSourceCodes.EmployeePersonalAdvance, _costObject.Id, _submitter,
            new ExpenseItemDetailsInput(Lodging: new ExpenseLodgingInput(
                DateTime.UtcNow.Date.AddDays(-2), DateTime.UtcNow.Date.AddDays(-1), "Forged Taiwan city", "Hotel", "TW-TPE")));
        _db.ChangeTracker.Clear();
        var taiwan = await _db.ExpenseLodgingDetails.SingleAsync(detail => detail.ExpenseItem!.ExpenseClaimId == taiwanClaim.Id);
        Assert.AreEqual("TW-TPE", taiwan.CityCode);
        Assert.AreEqual("台北市", taiwan.City);
        Assert.AreEqual("台湾省", taiwan.CityProvince);
        Assert.IsFalse(taiwan.CityNeedsNormalization);

        var customClaim = await _service.CreateDraftAsync("Custom lodging", null, "CNY", _company.Id, _submitter);
        await _service.AddItemAsync(
            customClaim.Id, DateTime.UtcNow.Date, ExpenseCategoryCodes.Lodging, "Hotel", "Merchant",
            500m, "CNY", 1m, 500m, ExpensePaymentSourceCodes.EmployeePersonalAdvance, _costObject.Id, _submitter,
            new ExpenseItemDetailsInput(Lodging: new ExpenseLodgingInput(
                DateTime.UtcNow.Date.AddDays(-2), DateTime.UtcNow.Date.AddDays(-1), "  Seattle  ", "Hotel")));
        _db.ChangeTracker.Clear();
        var custom = await _db.ExpenseLodgingDetails.SingleAsync(detail => detail.ExpenseItem!.ExpenseClaimId == customClaim.Id);
        Assert.AreEqual("Seattle", custom.City);
        Assert.IsNull(custom.CityCode);
        Assert.IsNull(custom.CityProvince);
        Assert.IsTrue(custom.CityNeedsNormalization);
    }

    [TestMethod]
    public async Task UnknownLodgingCityCodeAndBlankCustomCityAreRejected()
    {
        var claim = await _service.CreateDraftAsync("Invalid lodging", null, "CNY", _company.Id, _submitter);
        var unknown = new ExpenseItemDetailsInput(Lodging: new ExpenseLodgingInput(
            DateTime.UtcNow.Date.AddDays(-2), DateTime.UtcNow.Date.AddDays(-1), "City", "Hotel", "999999"));
        var exception = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _service.AddItemAsync(
            claim.Id, DateTime.UtcNow.Date, ExpenseCategoryCodes.Lodging, "Hotel", null,
            500m, "CNY", 1m, 500m, ExpensePaymentSourceCodes.EmployeePersonalAdvance, _costObject.Id, _submitter, unknown));
        StringAssert.Contains(exception.Message, "valid lodging city");

        var blank = new ExpenseItemDetailsInput(Lodging: new ExpenseLodgingInput(
            DateTime.UtcNow.Date.AddDays(-2), DateTime.UtcNow.Date.AddDays(-1), "  ", "Hotel"));
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _service.AddItemAsync(
            claim.Id, DateTime.UtcNow.Date, ExpenseCategoryCodes.Lodging, "Hotel", null,
            500m, "CNY", 1m, 500m, ExpensePaymentSourceCodes.EmployeePersonalAdvance, _costObject.Id, _submitter, blank));
    }

    [TestMethod]
    public void LegacyLodgingCityDefaultsRemainReadableAndNotPending()
    {
        var detail = new ExpenseLodgingDetail
        {
            City = "Legacy free text", HotelName = "Legacy hotel",
            CheckInDate = DateTime.UtcNow.Date.AddDays(-2), CheckOutDate = DateTime.UtcNow.Date.AddDays(-1), NightCount = 1
        };
        Assert.IsNull(detail.CityCode);
        Assert.IsNull(detail.CityProvince);
        Assert.IsFalse(detail.CityNeedsNormalization);
    }

    [TestMethod]
    public async Task ItemUsesCentralRateAndIgnoresForgedAmounts()
    {
        _db.ExchangeRateDefinitions.Add(new ExchangeRateDefinition
        {
            FromCurrencyCode = "USD", ToCurrencyCode = "CNY", Rate = 7.2m,
            EffectiveFrom = DateTime.UtcNow.Date.AddDays(-1)
        });
        await _db.SaveChangesAsync();
        var claim = await _service.CreateDraftAsync("FX", null, "CNY", _company.Id, _submitter);
        await _service.AddItemAsync(
            claim.Id, DateTime.UtcNow.Date, ExpenseCategoryCodes.Other, "FX lunch", null,
            10m, "USD", 99m, 999m, ExpensePaymentSourceCodes.EmployeePersonalAdvance, _costObject.Id, _submitter);
        _db.ChangeTracker.Clear();
        var item = await _db.ExpenseItems.SingleAsync(value => value.ExpenseClaimId == claim.Id);
        Assert.AreEqual(7.2m, item.ExchangeRate);
        Assert.AreEqual(72m, item.ReimbursableAmount);
        Assert.AreEqual(_costObject.Id, item.CostObjectId);
        Assert.AreEqual(0, await _db.ExpenseCostAllocations.CountAsync());

        _db.ExchangeRateDefinitions.Add(new ExchangeRateDefinition
        {
            FromCurrencyCode = "USD", ToCurrencyCode = "CNY", Rate = 8m,
            EffectiveFrom = DateTime.UtcNow.Date.AddDays(1)
        });
        await _db.SaveChangesAsync();
        Assert.AreEqual(7.2m, (await _db.ExpenseItems.SingleAsync(value => value.Id == item.Id)).ExchangeRate);
    }

    [TestMethod]
    public async Task PrivateCarComputesAuthoritativeAmountBeforeCentralFxConversion()
    {
        _db.ExchangeRateDefinitions.Add(new ExchangeRateDefinition
        {
            FromCurrencyCode = "USD", ToCurrencyCode = "CNY", Rate = 7.2m,
            EffectiveFrom = DateTime.UtcNow.Date.AddDays(-1)
        });
        await _db.SaveChangesAsync();
        var claim = await _service.CreateDraftAsync("Mileage", null, "CNY", _company.Id, _submitter);
        var details = new ExpenseItemDetailsInput(PrivateCar: new ExpensePrivateCarInput("Office", "Customer", 150m, 2m, "沪A12345"));

        await _service.AddItemAsync(
            claim.Id, DateTime.UtcNow.Date, ExpenseCategoryCodes.PrivateCar, "Mileage allowance", null,
            999999m, "USD", 99m, 999m, ExpensePaymentSourceCodes.EmployeePersonalAdvance, _costObject.Id, _submitter, details);

        _db.ChangeTracker.Clear();
        var item = await _db.ExpenseItems.Include(value => value.PrivateCarDetail).SingleAsync(value => value.ExpenseClaimId == claim.Id);
        Assert.AreEqual(300m, item.OriginalAmount);
        Assert.AreEqual(2160m, item.ReimbursableAmount);
        Assert.AreEqual(_costObject.Id, item.CostObjectId);
        Assert.AreEqual(0, await _db.ExpenseCostAllocations.CountAsync(value => value.ExpenseItemId == item.Id));
        Assert.AreEqual(150m, item.PrivateCarDetail?.DistanceKm);
        var metadata = await _db.AuditEntries.Where(value => value.TargetId == claim.Id.ToString() && value.Action == "ItemAdded").Select(value => value.MetadataJson).SingleAsync();
        StringAssert.Contains(metadata, "\"ComputedOriginalAmount\":true");
    }

    [TestMethod]
    public async Task NewExpenseItemRejectsUnsupportedOrLegacyProcurementCategory()
    {
        var claim = await _service.CreateDraftAsync("Category guard", null, "CNY", _company.Id, _submitter);
        foreach (var category in new[] { "Procurement", "Meals", "Invented" })
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _service.AddItemAsync(
                claim.Id, DateTime.UtcNow.Date, category, "Forged category", null,
                10m, "CNY", 1m, 10m, ExpensePaymentSourceCodes.EmployeePersonalAdvance, _costObject.Id, _submitter));

        await _service.AddItemAsync(claim.Id, DateTime.UtcNow.Date, ExpenseCategoryCodes.ProjectPurchase, "Project purchase", null,
            10m, "CNY", 1m, 10m, ExpensePaymentSourceCodes.CompanyBankTransfer, _costObject.Id, _submitter,
            new ExpenseItemDetailsInput(DynamicFields: []));
        Assert.AreEqual(ExpenseCategoryCodes.ProjectPurchase,
            await _db.ExpenseItems.Where(item => item.ExpenseClaimId == claim.Id).Select(item => item.CategoryCode).SingleAsync());
    }

    [TestMethod]
    public async Task MealPersistsCanonicalNatureAndRequiredAuditDetails()
    {
        var claim = await _service.CreateDraftAsync("Meal", null, "CNY", _company.Id, _submitter);
        await _service.AddItemAsync(claim.Id, DateTime.UtcNow.Date, ExpenseCategoryCodes.Meal, "Client meal", "Restaurant",
            100m, "CNY", 1m, 100m, ExpensePaymentSourceCodes.EmployeePersonalAdvance, _costObject.Id, _submitter,
            new ExpenseItemDetailsInput(Meal: new ExpenseMealInput(
                ExpenseMealNatureCodes.ClientBusinessMeal, 2, "Customer A contract discussion", " Restaurant A ")));

        _db.ChangeTracker.Clear();
        var detail = await _db.ExpenseMealDetails.SingleAsync(item => item.ExpenseItem!.ExpenseClaimId == claim.Id);
        Assert.AreEqual(ExpenseMealNatureCodes.ClientBusinessMeal, detail.MealType);
        Assert.AreEqual("Customer A contract discussion", detail.BusinessPurpose);
        Assert.AreEqual("Restaurant A", detail.DiningLocation);
    }

    [TestMethod]
    public async Task FuelKeepsInvoiceAmountAndDoesNotPersistManualTaxRate()
    {
        var claim = await _service.CreateDraftAsync("Fuel", null, "CNY", _company.Id, _submitter);
        var details = new ExpenseItemDetailsInput(Fuel: new ExpenseFuelInput("Shanghai", "Beijing", 1500m));

        await _service.AddItemAsync(
            claim.Id, DateTime.UtcNow.Date, ExpenseCategoryCodes.Fuel, "Fuel invoice", "Fuel Co.",
            3000m, "CNY", 99m, 999m, ExpensePaymentSourceCodes.EmployeePersonalAdvance, _costObject.Id, _submitter, details);

        _db.ChangeTracker.Clear();
        var item = await _db.ExpenseItems.Include(value => value.FuelDetail).SingleAsync(value => value.ExpenseClaimId == claim.Id);
        Assert.AreEqual(3000m, item.OriginalAmount);
        Assert.AreEqual(3000m, item.ReimbursableAmount);
        Assert.AreEqual(0m, item.FuelDetail?.TaxRate);
        Assert.AreEqual(1500m, item.FuelDetail?.DistanceKm);
        Assert.IsNull(await _db.ExpensePrivateCarDetails.SingleOrDefaultAsync(value => value.ExpenseItemId == item.Id));
    }

    [TestMethod]
    public async Task RideHailingPersistsOnlyPickupAndDropoff()
    {
        var claim = await _service.CreateDraftAsync("Ride hailing", null, "CNY", _company.Id, _submitter);
        await _service.AddItemAsync(claim.Id, DateTime.UtcNow.Date, ExpenseCategoryCodes.RideHailing, "Taxi", null,
            30m, "CNY", 1m, 30m, ExpensePaymentSourceCodes.EmployeePersonalAdvance, _costObject.Id, _submitter,
            new ExpenseItemDetailsInput(RideHailing: new ExpenseRideHailingInput(" Station ", " Customer ")));

        _db.ChangeTracker.Clear();
        var detail = await _db.ExpenseRideHailingDetails.SingleAsync(item => item.ExpenseItem!.ExpenseClaimId == claim.Id);
        Assert.AreEqual("Station", detail.PickupLocation);
        Assert.AreEqual("Customer", detail.DropoffLocation);
        Assert.IsNull(detail.TripStartedAt);
        Assert.IsNull(detail.TripEndedAt);
        Assert.IsNull(detail.DistanceKm);
    }

    [TestMethod]
    public async Task ExpenseOriginalAmountRejectsOverprecisionWhenClientValidationIsBypassed()
    {
        var claim = await _service.CreateDraftAsync("Precision", null, "CNY", _company.Id, _submitter);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _service.AddItemAsync(
            claim.Id, DateTime.UtcNow.Date, ExpenseCategoryCodes.Other, "Crafted POST", null,
            1.234m, "CNY", 1m, 1.234m, ExpensePaymentSourceCodes.EmployeePersonalAdvance, _costObject.Id, _submitter));
        Assert.AreEqual(0, await _db.ExpenseItems.CountAsync(item => item.ExpenseClaimId == claim.Id));
    }

    [TestMethod]
    public async Task InvalidStoredRateCannotPersistZeroExpenseConversion()
    {
        _db.ExchangeRateDefinitions.Add(new ExchangeRateDefinition
        {
            FromCurrencyCode = "CNY", ToCurrencyCode = "USD", Rate = 200000001m,
            EffectiveFrom = DateTime.UtcNow.Date.AddDays(-1)
        });
        await _db.SaveChangesAsync();
        var claim = await _service.CreateDraftAsync("Zero FX", null, "CNY", _company.Id, _submitter);
        var exception = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _service.AddItemAsync(
            claim.Id, DateTime.UtcNow.Date, ExpenseCategoryCodes.Other, "Invalid reciprocal", null,
            10m, "USD", 1m, 10m, ExpensePaymentSourceCodes.EmployeePersonalAdvance, _costObject.Id, _submitter));
        StringAssert.Contains(exception.Message, "rounds to zero");
        Assert.AreEqual(0, await _db.ExpenseItems.CountAsync(item => item.ExpenseClaimId == claim.Id));
    }

    [TestMethod]
    public async Task MissingRateBlocksCrossCurrencyExpense()
    {
        var claim = await _service.CreateDraftAsync("Missing FX", null, "CNY", _company.Id, _submitter);
        var exception = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _service.AddItemAsync(
            claim.Id, DateTime.UtcNow.Date, ExpenseCategoryCodes.Other, "No rate", null,
            10m, "USD", 1m, 10m, ExpensePaymentSourceCodes.EmployeePersonalAdvance, _costObject.Id, _submitter));
        StringAssert.Contains(exception.Message, "/CurrencyManagement");
    }

    [TestMethod]
    public async Task CompleteExpenseClaimFlowCreatesApprovalAndPaymentStates()
    {
        var claim = await _service.CreateDraftAsync("Client travel", "Visit customer", "CNY", _company.Id, _submitter);
        await _service.AddItemAsync(
            claim.Id, DateTime.UtcNow.Date, "Transport", "Taxi", "Taxi Co.",
            100m, "CNY", 1m, 100m, ExpensePaymentSourceCodes.EmployeePersonalAdvance,
            _costObject.Id, _submitter, new ExpenseItemDetailsInput(Transport: new ExpenseTransportInput("Station A", "Station B", ExpenseTransportMode.ConventionalRail)));
        _db.ChangeTracker.Clear();
        claim = await _db.ExpenseClaims.Include(item => item.Items).SingleAsync(item => item.Id == claim.Id);

        await ExpenseInvoiceFixture.AddConfirmedAsync(_db, claim.Id);
        await _service.SubmitAsync(claim.Id, claim.Version, _submitter);
        Assert.AreEqual(ExpenseClaimBusinessStatus.InvoiceRecognition, (await _db.ExpenseClaims.FindAsync(claim.Id))!.BusinessStatus);
        Assert.AreEqual(0, await _db.ExpenseApprovalTasks.CountAsync());
        await _ocrGate.EvaluateAsync(claim.Id);
        _db.ChangeTracker.Clear();
        var projectTask = await _db.ExpenseApprovalTasks.SingleAsync(task =>
            task.ExpenseClaimId == claim.Id && task.StepType == ExpenseApprovalStepType.ProjectManager);
        Assert.AreEqual(_approver.Id, projectTask.AssigneeUserId);
        Assert.AreEqual(ExpenseApprovalTaskStatus.Pending, projectTask.Status);

        await _service.ActOnTaskAsync(projectTask.Id, ExpenseApprovalTaskStatus.Approved, "Project approved", _approver, false);
        _db.ChangeTracker.Clear();
        var financeTask = await _db.ExpenseApprovalTasks.SingleAsync(task =>
            task.ExpenseClaimId == claim.Id && task.StepType == ExpenseApprovalStepType.Finance);
        Assert.AreEqual(ExpenseApprovalTaskStatus.Pending, financeTask.Status);

        await _service.ActOnTaskAsync(financeTask.Id, ExpenseApprovalTaskStatus.Approved, "Finance approved", _finance, true, 90m);
        _db.ChangeTracker.Clear();
        var approved = await _db.ExpenseClaims.FindAsync(claim.Id);
        Assert.AreEqual(ExpenseClaimBusinessStatus.PaymentPending, approved?.BusinessStatus);
        Assert.AreEqual(90m, approved?.ApprovedTotal);

        var bank = new FinanceAccount
        {
            AccountName = "Expense Claim Bank",
            AccountType = FinanceAccountType.Asset,
            CompanyEntityId = _company.Id,
            Currency = "CNY"
        };
        var expenseAccount = new FinanceAccount
        {
            AccountName = "Expense Claim Expense",
            AccountType = FinanceAccountType.Expense,
            CompanyEntityId = _company.Id,
            Currency = "CNY"
        };
        _db.FinanceAccounts.AddRange(bank, expenseAccount);
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();
        var payment = await _db.Payments.SingleAsync(item => item.ExpenseClaimId == claim.Id);
        var audit = new AuditService(_db);
        var outbox = new OutboxService(_db);
        var financeService = new ProjectFinanceService(_db, audit, outbox, new Services.Currencies.CurrencyService(_db));
        var executor = new PaymentService(_db, new DocumentSequenceService(_db), financeService, audit, outbox, new Services.Currencies.CurrencyService(_db));
        await executor.ExecuteAsync(payment.Id, bank.Id, expenseAccount.Id, "BANK-REF-COMPLETE", "ledger-vouchers/complete.pdf", _finance);
        _db.ChangeTracker.Clear();
        var paid = await _db.ExpenseClaims.FindAsync(claim.Id);
        Assert.AreEqual(ExpenseClaimBusinessStatus.Paid, paid?.BusinessStatus);
        Assert.AreEqual(ExpensePaymentStatus.Paid, paid?.PaymentStatus);
        Assert.AreEqual(ProjectCostStatus.Actual, await _db.ProjectCosts.Where(cost => cost.SourceId == claim.Id.ToString()).Select(cost => cost.Status).SingleAsync());
        Assert.IsTrue(await _db.AuditEntries.AnyAsync(entry => entry.TargetType == "Payment" && entry.TargetId == payment.Id.ToString() && entry.Action == "Paid"));
        Assert.IsTrue(await _db.OutboxMessages.AnyAsync(message => message.Type == "PaymentPaid"));
    }

    [TestMethod]
    public async Task PersonalAdvanceAuthoritativelyUsesClaimSubmitterAsPayee()
    {
        var claim = await _service.CreateDraftAsync("Personal advance", null, "CNY", _company.Id, _submitter);
        await _service.AddItemAsync(
            claim.Id, DateTime.UtcNow.Date, "Transport", "Taxi", null,
            100m, "CNY", 1m, 100m, ExpensePaymentSourceCodes.EmployeePersonalAdvance,
            _costObject.Id, _submitter, new ExpenseItemDetailsInput(Transport: new ExpenseTransportInput("Station A", "Station B", ExpenseTransportMode.ConventionalRail)));
        _db.ChangeTracker.Clear();
        var item = await _db.ExpenseItems.SingleAsync(value => value.ExpenseClaimId == claim.Id);
        Assert.AreEqual(_submitter.Id, item.PaidById);
        Assert.AreEqual(_submitter.DisplayName, item.PaidByDisplayName);
        Assert.AreEqual(ExpensePaymentSourceCodes.EmployeePersonalAdvance, item.PaymentMethod);
    }

    [TestMethod]
    public async Task CompanyTransferClearsEmployeePayer()
    {
        var claim = await _service.CreateDraftAsync("Company transfer", null, "CNY", _company.Id, _submitter);
        await _service.AddItemAsync(
            claim.Id, DateTime.UtcNow.Date, "Transport", "Supplier paid", null,
            100m, "CNY", 1m, 100m, ExpensePaymentSourceCodes.CompanyBankTransfer,
            _costObject.Id, _submitter, new ExpenseItemDetailsInput(Transport: new ExpenseTransportInput("Station A", "Station B", ExpenseTransportMode.ConventionalRail)));
        _db.ChangeTracker.Clear();
        var item = await _db.ExpenseItems.SingleAsync(value => value.ExpenseClaimId == claim.Id);
        Assert.IsNull(item.PaidById);
        Assert.IsNull(item.PaidByDisplayName);
        Assert.AreEqual(ExpensePaymentSourceCodes.CompanyBankTransfer, item.PaymentMethod);
    }

    [TestMethod]
    public async Task NewExpenseItemRejectsBlankOrUnknownPaymentSource()
    {
        var claim = await _service.CreateDraftAsync("Invalid source", null, "CNY", _company.Id, _submitter);
        foreach (var source in new[] { "", "Personal card" })
        {
            var exception = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _service.AddItemAsync(
                claim.Id, DateTime.UtcNow.Date, "Transport", "Taxi", null,
                100m, "CNY", 1m, 100m, source, _costObject.Id, _submitter, new ExpenseItemDetailsInput(Transport: new ExpenseTransportInput("Station A", "Station B", ExpenseTransportMode.ConventionalRail))));
            StringAssert.Contains(exception.Message, "valid payment source");
        }
        Assert.AreEqual(0, await _db.ExpenseItems.CountAsync(value => value.ExpenseClaimId == claim.Id));
    }

    [TestMethod]
    public void LegacyPaymentSourceClassificationPreservesEmployeeReimbursementFallback()
    {
        Assert.IsTrue(ExpensePaymentSourceCodes.IsEmployeeReimbursable(null));
        Assert.IsTrue(ExpensePaymentSourceCodes.IsEmployeeReimbursable("Personal card"));
        Assert.IsFalse(ExpensePaymentSourceCodes.IsEmployeeReimbursable(ExpensePaymentSourceCodes.CompanyBankTransfer));
        Assert.AreEqual("Legacy / Personal card", ExpensePaymentSourceCodes.GetDisplayLabel("Personal card"));
        Assert.AreEqual("Legacy / Unspecified", ExpensePaymentSourceCodes.GetDisplayLabel(null));
    }

    [TestMethod]
    public async Task CompanyOnlyClaimCompletesWithoutEmployeePaymentAndActualizesCostOnce()
    {
        var claim = await CreateSubmittedClaimAsync((100m, ExpensePaymentSourceCodes.CompanyBankTransfer));
        var financeTask = await MoveToFinanceAsync(claim.Id);

        await _service.ActOnTaskAsync(financeTask.Id, ExpenseApprovalTaskStatus.Approved, "Company already paid", _finance, true);
        _db.ChangeTracker.Clear();

        var completed = await _db.ExpenseClaims.FindAsync(claim.Id);
        Assert.AreEqual(ExpenseClaimBusinessStatus.Paid, completed?.BusinessStatus);
        Assert.AreEqual(ExpensePaymentStatus.Paid, completed?.PaymentStatus);
        Assert.IsNotNull(completed?.PaidAt);
        Assert.AreEqual(0, await _db.Payments.CountAsync(value => value.ExpenseClaimId == claim.Id));
        var costs = await _db.ProjectCosts.Where(value => value.SourceId == claim.Id.ToString()).ToListAsync();
        Assert.HasCount(1, costs);
        Assert.AreEqual(100m, costs.Sum(value => value.Amount));
        Assert.AreEqual($"{_costObject.Id}:{ExpensePaymentSourceCodes.CompanyBankTransfer}", costs[0].SourceLineId);
        Assert.IsTrue(costs.All(value => value.Status == ProjectCostStatus.Actual), $"Statuses: {string.Join(',', costs.Select(value => $"{value.SourceLineId}={value.Status}"))}");
        await _projectFinanceService.ConvertCompanyPaidExpenseClaimToActualAsync(claim.Id, _finance);
        Assert.AreEqual(1, await _db.ProjectCosts.CountAsync(value => value.SourceId == claim.Id.ToString()));
        Assert.IsTrue(await _db.AuditEntries.AnyAsync(value => value.TargetId == claim.Id.ToString() && value.Action == "CompletedWithoutEmployeePayment"));
    }

    [TestMethod]
    public async Task MixedClaimPaysOnlyPersonalItemsAndActualizesEachSourceAtItsTransition()
    {
        var claim = await CreateSubmittedClaimAsync(
            (60m, ExpensePaymentSourceCodes.EmployeePersonalAdvance),
            (40m, ExpensePaymentSourceCodes.CompanyBankTransfer));
        var financeTask = await MoveToFinanceAsync(claim.Id);

        await _service.ActOnTaskAsync(financeTask.Id, ExpenseApprovalTaskStatus.Approved, "Mixed approved", _finance, true);
        _db.ChangeTracker.Clear();

        var payment = await _db.Payments.Include(value => value.Allocations).SingleAsync(value => value.ExpenseClaimId == claim.Id);
        Assert.AreEqual(60m, payment.Amount);
        Assert.AreEqual(60m, payment.Allocations.Sum(value => value.Amount));
        var approvedCosts = await _db.ProjectCosts.Where(value => value.SourceId == claim.Id.ToString()).ToListAsync();
        Assert.AreEqual(40m, approvedCosts.Where(value => value.Status == ProjectCostStatus.Actual).Sum(value => value.Amount), $"Costs: {string.Join(',', approvedCosts.Select(value => $"{value.SourceLineId}={value.Amount}:{value.Status}"))}");
        Assert.AreEqual(60m, approvedCosts.Where(value => value.Status == ProjectCostStatus.Committed).Sum(value => value.Amount));

        var bank = new FinanceAccount { AccountName = "Mixed Bank", AccountType = FinanceAccountType.Asset, CompanyEntityId = _company.Id, Currency = "CNY" };
        var expense = new FinanceAccount { AccountName = "Mixed Expense", AccountType = FinanceAccountType.Expense, CompanyEntityId = _company.Id, Currency = "CNY" };
        _db.AddRange(bank, expense);
        await _db.SaveChangesAsync();
        await new PaymentService(_db, new DocumentSequenceService(_db), _projectFinanceService,
                new AuditService(_db), new OutboxService(_db), new Services.Currencies.CurrencyService(_db))
            .ExecuteAsync(payment.Id, bank.Id, expense.Id, "BANK-REF-MIXED", "ledger-vouchers/mixed.pdf", _finance);
        _db.ChangeTracker.Clear();

        var paidCosts = await _db.ProjectCosts.Where(value => value.SourceId == claim.Id.ToString()).ToListAsync();
        Assert.HasCount(2, paidCosts);
        Assert.AreEqual(100m, paidCosts.Sum(value => value.Amount));
        Assert.IsTrue(paidCosts.All(value => value.Status == ProjectCostStatus.Actual));
        Assert.AreEqual(60m, (await _db.Transactions.SingleAsync()).Amount);
        await _projectFinanceService.ConvertExpenseClaimToActualAsync(claim.Id, _finance);
        Assert.AreEqual(2, await _db.ProjectCosts.CountAsync(value => value.SourceId == claim.Id.ToString()));
    }

    [TestMethod]
    public async Task MixedClaimAllocatesPersonalPaymentAcrossMultipleCostObjectsExactly()
    {
        var secondCustomerCompany = new CompanyEntity { CompanyName = "Second Customer Company", EntityCode = $"SECOND-CUSTOMER-{Guid.NewGuid():N}", CustomerCode = $"SECOND-CUSTOMER-{Guid.NewGuid():N}", CanBeCustomer = true, IsActive = true };
        var secondProject = new Project
        {
            Code = "PRJ-2026-5002", Name = "Second Expense Project", Type = ProjectType.SoftwareDevelopment,
            Status = ProjectStatus.Active, Customer = new Customer { Code = secondCustomerCompany.CustomerCode!, LegalName = "Second Customer", CompanyEntity = secondCustomerCompany },
            OwningCompanyEntity = _company, ManagerId = _approver.Id, Currency = "CNY"
        };
        var secondCostObject = new CostObject
        {
            Code = secondProject.Code, Name = secondProject.Name, Kind = CostObjectKind.Project,
            CompanyEntity = _company, Project = secondProject, Currency = "CNY"
        };
        secondProject.CostObject = secondCostObject;
        secondProject.Members.Add(new ProjectMember { UserId = _submitter.Id, UserDisplayName = _submitter.DisplayName, Role = ProjectMemberRole.Member });
        secondProject.Members.Add(new ProjectMember { UserId = _approver.Id, UserDisplayName = _approver.DisplayName, Role = ProjectMemberRole.Manager });
        _db.Projects.Add(secondProject);
        await _db.SaveChangesAsync();

        var claim = await _service.CreateDraftAsync("Multiple cost objects", null, "CNY", _company.Id, _submitter);
        await _service.AddItemAsync(claim.Id, DateTime.UtcNow.Date, "Transport", "Project one", null,
            33.33m, "CNY", 1m, 33.33m, ExpensePaymentSourceCodes.EmployeePersonalAdvance, _costObject.Id, _submitter, new ExpenseItemDetailsInput(Transport: new ExpenseTransportInput("Station A", "Station B", ExpenseTransportMode.ConventionalRail)));
        await _service.AddItemAsync(claim.Id, DateTime.UtcNow.Date, ExpenseCategoryCodes.Other, "Project two", null,
            66.67m, "CNY", 1m, 66.67m, ExpensePaymentSourceCodes.EmployeePersonalAdvance, secondCostObject.Id, _submitter);
        await _service.AddItemAsync(claim.Id, DateTime.UtcNow.Date, "Other", "Company paid", null,
            25m, "CNY", 1m, 25m, ExpensePaymentSourceCodes.CompanyBankTransfer, secondCostObject.Id, _submitter);
        _db.ChangeTracker.Clear();
        claim = await _db.ExpenseClaims.SingleAsync(value => value.Id == claim.Id);
        await ExpenseInvoiceFixture.AddConfirmedAsync(_db, claim.Id);
        await _service.SubmitAsync(claim.Id, claim.Version, _submitter);
        await _ocrGate.EvaluateAsync(claim.Id);
        var financeTask = await MoveToFinanceAsync(claim.Id);
        await _service.ActOnTaskAsync(financeTask.Id, ExpenseApprovalTaskStatus.Approved, "Approved", _finance, true);
        _db.ChangeTracker.Clear();

        var payment = await _db.Payments.Include(value => value.Allocations).SingleAsync(value => value.ExpenseClaimId == claim.Id);
        Assert.AreEqual(100m, payment.Amount);
        Assert.HasCount(2, payment.Allocations);
        Assert.AreEqual(33.33m, payment.Allocations.Single(value => value.CostObjectId == _costObject.Id).Amount);
        Assert.AreEqual(66.67m, payment.Allocations.Single(value => value.CostObjectId == secondCostObject.Id).Amount);
        var costs = await _db.ProjectCosts.Where(value => value.SourceId == claim.Id.ToString()).ToListAsync();
        Assert.AreEqual(125m, costs.Sum(value => value.Amount));
        Assert.AreEqual(25m, costs.Where(value => value.Status == ProjectCostStatus.Actual).Sum(value => value.Amount));
    }

    [TestMethod]
    public async Task MixedApprovedReductionUsesExactPersonalAndCompanyAllocations()
    {
        var claim = await CreateSubmittedClaimAsync(
            (60m, ExpensePaymentSourceCodes.EmployeePersonalAdvance),
            (40m, ExpensePaymentSourceCodes.CompanyBankTransfer));
        var financeTask = await MoveToFinanceAsync(claim.Id);

        await _service.ActOnTaskAsync(financeTask.Id, ExpenseApprovalTaskStatus.Approved, "Reduced", _finance, true, 90m);
        _db.ChangeTracker.Clear();

        var payment = await _db.Payments.Include(value => value.Allocations).SingleAsync(value => value.ExpenseClaimId == claim.Id);
        Assert.AreEqual(54m, payment.Amount);
        Assert.AreEqual(54m, payment.Allocations.Sum(value => value.Amount));
        var costs = await _db.ProjectCosts.Where(value => value.SourceId == claim.Id.ToString()).ToListAsync();
        Assert.AreEqual(90m, costs.Sum(value => value.Amount));
        Assert.AreEqual(36m, costs.Where(value => value.Status == ProjectCostStatus.Actual).Sum(value => value.Amount));
        Assert.AreEqual(54m, costs.Where(value => value.Status == ProjectCostStatus.Committed).Sum(value => value.Amount));
    }

    [TestMethod]
    public async Task LegacyFreeTextItemRemainsPayableToRecordedEmployee()
    {
        var claim = await _service.CreateDraftAsync("Legacy source", null, "CNY", _company.Id, _submitter);
        var item = new ExpenseItem
        {
            ExpenseClaimId = claim.Id,
            Sequence = 1,
            ExpenseDate = DateTime.UtcNow.Date,
            CategoryCode = "Transport",
            Description = "Historic card expense",
            OriginalAmount = 75m,
            OriginalCurrency = "CNY",
            ExchangeRate = 1m,
            ReimbursableAmount = 75m,
            PaymentMethod = "Personal card",
            PaidById = _submitter.Id,
            PaidByDisplayName = _submitter.DisplayName
        };
        item.CostAllocations.Add(new ExpenseCostAllocation { CostObjectId = _costObject.Id, Amount = 75m });
        _db.ExpenseItems.Add(item);
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();
        claim = await _db.ExpenseClaims.SingleAsync(value => value.Id == claim.Id);
        await ExpenseInvoiceFixture.AddConfirmedAsync(_db, claim.Id);
        await _service.SubmitAsync(claim.Id, claim.Version, _submitter);
        await _ocrGate.EvaluateAsync(claim.Id);
        var financeTask = await MoveToFinanceAsync(claim.Id);
        await _service.ActOnTaskAsync(financeTask.Id, ExpenseApprovalTaskStatus.Approved, "Legacy approved", _finance, true);
        _db.ChangeTracker.Clear();

        var payment = await _db.Payments.SingleAsync(value => value.ExpenseClaimId == claim.Id);
        Assert.AreEqual(75m, payment.Amount);
        Assert.AreEqual(_submitter.Id, payment.PayeeUserId);
    }

    [TestMethod]
    public async Task FinanceApprovalRequiresUploadedInvoiceToBeConfirmedAndClear()
    {
        var claim = await _service.CreateDraftAsync("Invoice-gated claim", null, "CNY", _company.Id, _submitter);
        await _service.AddItemAsync(
            claim.Id, DateTime.UtcNow.Date, "Transport", "Taxi", null,
            100m, "CNY", 1m, 100m, ExpensePaymentSourceCodes.EmployeePersonalAdvance,
            _costObject.Id, _submitter, new ExpenseItemDetailsInput(Transport: new ExpenseTransportInput("Station A", "Station B", ExpenseTransportMode.ConventionalRail)));
        var logicalPath = $"business-attachments/{_submitter.Id}/gate.pdf";
        var invoiceContent = "%PDF-1.4 gate"u8.ToArray();
        await using (var stream = new MemoryStream(invoiceContent))
        {
            await _storage.SaveFromStream(logicalPath, stream, isVault: true);
        }
        var attachment = new Attachment
        {
            StoragePath = logicalPath,
            OriginalFileName = "gate.pdf",
            Size = invoiceContent.Length,
            Sha256 = Convert.ToHexString(SHA256.HashData(invoiceContent)).ToLowerInvariant(),
            UploadedById = _submitter.Id,
            UploadedByDisplayName = _submitter.DisplayName
        };
        attachment.Links.Add(new AttachmentLink
        {
            OwnerType = AttachmentOwnerType.ExpenseClaim,
            OwnerId = claim.Id.ToString(),
            Category = AttachmentCategory.Invoice,
            CreatedById = _submitter.Id,
            CreatedByDisplayName = _submitter.DisplayName
        });
        _db.Attachments.Add(attachment);
        await _db.SaveChangesAsync();
        var invoices = new InvoiceDocumentService(_db, _storage, new AuditService(_db), new OutboxService(_db), new Services.Currencies.CurrencyService(_db));
        var draftItem = await _db.ExpenseItems.SingleAsync(item => item.ExpenseClaimId == claim.Id);
        var document = await invoices.CreateForExpenseAttachmentAsync(claim.Id, draftItem.Id, attachment.Id, _submitter);
        _db.ChangeTracker.Clear();
        claim = await _db.ExpenseClaims.SingleAsync(item => item.Id == claim.Id);
        await _service.SubmitAsync(claim.Id, claim.Version, _submitter);
        Assert.AreEqual(ExpenseClaimBusinessStatus.InvoiceRecognition, claim.BusinessStatus);
        await _service.WithdrawAsync(claim.Id, _submitter);
        _db.ChangeTracker.Clear();
        claim = await _db.ExpenseClaims.SingleAsync(item => item.Id == claim.Id);
        Assert.AreEqual(ExpenseClaimBusinessStatus.Withdrawn, claim.BusinessStatus);
        document = await _db.InvoiceDocuments.SingleAsync(value => value.Id == document.Id);
        document.VerificationStatus = InvoiceVerificationStatus.MachineConfirmed;
        document.ProcessingStatus = InvoiceDocumentProcessingStatus.Confirmed;
        document.DocumentType = InvoiceDocumentType.Electronic;
        document.InvoiceNumber = "100";
        document.SellerTaxIdentifier = "SELLER-GATE";
        document.IssueDate = new DateTime(2026, 8, 1);
        document.GrossAmount = 100m;
        document.ConfirmedFileSha256 = document.FileSha256;
        document.IdentityFingerprint = InvoiceDocumentService.ComputeIdentityFingerprint("GATE", "100", "SELLER-GATE");
        document.DuplicateStatus = InvoiceDuplicateStatus.Clear;
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();
        claim = await _db.ExpenseClaims.SingleAsync(item => item.Id == claim.Id);
        var recognized = await ExpenseInvoiceCompliance.EvaluateAsync(_db, claim.Id);
        Assert.IsTrue(recognized.IsCompliant, $"covered={string.Join(',', recognized.Items.Select(item => item.Covered))}; invalid={recognized.InvalidAttachmentIds.Count}");
        await _service.UpdateDraftAsync(claim.Id, claim.Version, "Withdrawn claim corrected", claim.Purpose, claim.ClaimCurrency, claim.CompanyEntityId, _submitter);
        _db.ChangeTracker.Clear();
        claim = await _db.ExpenseClaims.SingleAsync(item => item.Id == claim.Id);
        await _service.SubmitAsync(claim.Id, claim.Version, _submitter);
        await _ocrGate.EvaluateAsync(claim.Id);
        _db.ChangeTracker.Clear();
        var managerTask = await _db.ExpenseApprovalTasks.SingleAsync(task =>
            task.ExpenseClaimId == claim.Id && task.Attempt == 1 && task.StepType == ExpenseApprovalStepType.ProjectManager);
        Assert.AreEqual(0, await _db.ExpenseApprovalTasks.CountAsync(task =>
            task.ExpenseClaimId == claim.Id && task.Attempt == 1 && task.Status == ExpenseApprovalTaskStatus.Cancelled));
        await _service.ActOnTaskAsync(managerTask.Id, ExpenseApprovalTaskStatus.Approved, "Approved", _approver, false);
        _db.ChangeTracker.Clear();
        var financeTask = await _db.ExpenseApprovalTasks.SingleAsync(task =>
            task.ExpenseClaimId == claim.Id && task.StepType == ExpenseApprovalStepType.Finance);

        document = await _db.InvoiceDocuments.SingleAsync(value => value.Id == document.Id);
        document.VerificationStatus = InvoiceVerificationStatus.Pending;
        await _db.SaveChangesAsync();
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            _service.ActOnTaskAsync(financeTask.Id, ExpenseApprovalTaskStatus.Approved, "Finance approved", _finance, true));
        _db.ChangeTracker.Clear();
        Assert.AreEqual(ExpenseApprovalTaskStatus.Pending, (await _db.ExpenseApprovalTasks.FindAsync(financeTask.Id))?.Status);
        Assert.AreEqual(0, await _db.Payments.CountAsync(payment => payment.ExpenseClaimId == claim.Id));
        Assert.AreEqual(0, await _db.ProjectCosts.CountAsync(cost => cost.SourceId == claim.Id.ToString()));

        await _service.ActOnTaskAsync(financeTask.Id, ExpenseApprovalTaskStatus.Returned, "Confirm invoice first", _finance, true);
        _db.ChangeTracker.Clear();
        document = await _db.InvoiceDocuments.SingleAsync(item => item.Id == document.Id);
        document.VerificationStatus = InvoiceVerificationStatus.MachineConfirmed;
        document.ProcessingStatus = InvoiceDocumentProcessingStatus.Confirmed;
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();
        claim = await _db.ExpenseClaims.SingleAsync(item => item.Id == claim.Id);
        await _service.SubmitAsync(claim.Id, claim.Version, _submitter);
        await _ocrGate.EvaluateAsync(claim.Id);
        _db.ChangeTracker.Clear();
        var secondManagerTask = await _db.ExpenseApprovalTasks.SingleAsync(task =>
            task.ExpenseClaimId == claim.Id && task.StepType == ExpenseApprovalStepType.ProjectManager && task.Attempt == 2);
        await _service.ActOnTaskAsync(secondManagerTask.Id, ExpenseApprovalTaskStatus.Approved, "Approved", _approver, false);
        _db.ChangeTracker.Clear();
        var secondFinanceTask = await _db.ExpenseApprovalTasks.SingleAsync(task =>
            task.ExpenseClaimId == claim.Id && task.StepType == ExpenseApprovalStepType.Finance && task.Attempt == 2);
        await _service.ActOnTaskAsync(secondFinanceTask.Id, ExpenseApprovalTaskStatus.Approved, "Finance approved", _finance, true);
        _db.ChangeTracker.Clear();
        Assert.AreEqual(ExpenseClaimBusinessStatus.PaymentPending, (await _db.ExpenseClaims.FindAsync(claim.Id))?.BusinessStatus);
        Assert.AreEqual(ExpenseInvoiceComplianceStatus.Compliant, (await _db.ExpenseClaims.FindAsync(claim.Id))?.InvoiceComplianceStatus);
        Assert.AreEqual(1, await _db.Payments.CountAsync(payment => payment.ExpenseClaimId == claim.Id));
    }

    [TestMethod]
    public async Task FinanceApprovalRollsBackWhenProjectBudgetIsInsufficient()
    {
        await _projectFinanceService.CreateAndActivateBudgetAsync(
            _costObject.ProjectId!.Value, 50m, DateTime.UtcNow.Date, "Approval ceiling", _finance);
        var claim = await _service.CreateDraftAsync("Over budget travel", null, "CNY", _company.Id, _submitter);
        await _service.AddItemAsync(
            claim.Id, DateTime.UtcNow.Date, "Transport", "Taxi", null,
            100m, "CNY", 1m, 100m, ExpensePaymentSourceCodes.EmployeePersonalAdvance,
            _costObject.Id, _submitter, new ExpenseItemDetailsInput(Transport: new ExpenseTransportInput("Station A", "Station B", ExpenseTransportMode.ConventionalRail)));
        _db.ChangeTracker.Clear();
        claim = await _db.ExpenseClaims.SingleAsync(item => item.Id == claim.Id);
        await ExpenseInvoiceFixture.AddConfirmedAsync(_db, claim.Id);
        await _service.SubmitAsync(claim.Id, claim.Version, _submitter);
        await _ocrGate.EvaluateAsync(claim.Id);
        _db.ChangeTracker.Clear();
        var managerTask = await _db.ExpenseApprovalTasks.SingleAsync(task =>
            task.ExpenseClaimId == claim.Id && task.StepType == ExpenseApprovalStepType.ProjectManager);
        await _service.ActOnTaskAsync(managerTask.Id, ExpenseApprovalTaskStatus.Approved, "Approved", _approver, false);
        _db.ChangeTracker.Clear();
        var financeTask = await _db.ExpenseApprovalTasks.SingleAsync(task =>
            task.ExpenseClaimId == claim.Id && task.StepType == ExpenseApprovalStepType.Finance);

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            _service.ActOnTaskAsync(financeTask.Id, ExpenseApprovalTaskStatus.Approved, "Approved", _finance, true));

        _db.ChangeTracker.Clear();
        var unchangedClaim = await _db.ExpenseClaims.FindAsync(claim.Id);
        var unchangedTask = await _db.ExpenseApprovalTasks.FindAsync(financeTask.Id);
        Assert.AreEqual(ExpenseClaimBusinessStatus.FinanceReview, unchangedClaim?.BusinessStatus);
        Assert.AreEqual(ExpenseApprovalStatus.Pending, unchangedClaim?.ApprovalStatus);
        Assert.IsNull(unchangedClaim?.ApprovedTotal);
        Assert.AreEqual(ExpenseApprovalTaskStatus.Pending, unchangedTask?.Status);
        Assert.AreEqual(0, await _db.Payments.CountAsync(payment => payment.ExpenseClaimId == claim.Id));
        Assert.AreEqual(0, await _db.ProjectCosts.CountAsync(cost => cost.SourceId == claim.Id.ToString()));
        Assert.AreEqual(0, await _db.ProjectBudgetCommitments.CountAsync(commitment => commitment.SourceId == claim.Id.ToString()));
    }

    [TestMethod]
    public async Task LegacyMultiProjectItemMustChooseOneOwnerBeforeSubmit()
    {
        var claim = await _service.CreateDraftAsync("Historical ownership", null, "CNY", _company.Id, _submitter);
        var otherProject = new Project
        {
            Code = "PRJ-OTHER-OWNER", Name = "Other owner", Type = ProjectType.SoftwareDevelopment,
            Status = ProjectStatus.Active, CustomerId = _costObject.Project!.CustomerId,
            OwningCompanyEntityId = _company.Id, ManagerId = _approver.Id, Currency = "CNY"
        };
        otherProject.Members.Add(new ProjectMember { UserId = _submitter.Id, UserDisplayName = _submitter.DisplayName, Role = ProjectMemberRole.Member });
        var otherCostObject = new CostObject { Code = "PRJ-OTHER-OWNER", Name = "Other owner", Kind = CostObjectKind.Project, CompanyEntityId = _company.Id, Currency = "CNY", Project = otherProject };
        otherProject.CostObject = otherCostObject;
        _db.Add(otherProject);
        var item = new ExpenseItem
        {
            ExpenseClaimId = claim.Id, Sequence = 1, ExpenseDate = DateTime.UtcNow.Date, CategoryCode = "Meals",
            Description = "Historic split", OriginalAmount = 100m, ReimbursableAmount = 100m,
            PaymentMethod = ExpensePaymentSourceCodes.EmployeePersonalAdvance, PaidById = _submitter.Id
        };
        item.CostAllocations.Add(new ExpenseCostAllocation { CostObjectId = _costObject.Id, Amount = 50m });
        item.CostAllocations.Add(new ExpenseCostAllocation { CostObject = otherCostObject, Amount = 50m });
        _db.Add(item);
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();
        claim = await _db.ExpenseClaims.SingleAsync(value => value.Id == claim.Id);

        var error = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _service.SubmitAsync(claim.Id, claim.Version, _submitter));
        StringAssert.Contains(error.Message, "Select one owning project");

        var legacyItem = await _db.ExpenseItems.SingleAsync(value => value.ExpenseClaimId == claim.Id);
        await _service.UpdateItemCostObjectAsync(claim.Id, legacyItem.Id, _costObject.Id, legacyItem.Version, _submitter);
        Assert.AreEqual(2, await _db.ExpenseCostAllocations.CountAsync(value => value.ExpenseItemId == legacyItem.Id));
        Assert.AreEqual(_costObject.Id, await _db.ExpenseItems.Where(value => value.Id == legacyItem.Id).Select(value => value.CostObjectId).SingleAsync());
    }

    [TestMethod]
    public async Task FutureExpenseDateIsRejected()
    {
        var claim = await _service.CreateDraftAsync("Future", null, "CNY", _company.Id, _submitter);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            _service.AddItemAsync(
                claim.Id, DateTime.UtcNow.Date.AddDays(1), "Transport", "Future taxi", null,
                10m, "CNY", 1m, 10m, ExpensePaymentSourceCodes.EmployeePersonalAdvance,
                _costObject.Id, _submitter, new ExpenseItemDetailsInput(Transport: new ExpenseTransportInput("Station A", "Station B", ExpenseTransportMode.ConventionalRail))));
    }

    [TestMethod]
    public async Task ClaimCurrencyCannotChangeAfterAddingItems()
    {
        var claim = await _service.CreateDraftAsync("Currency", null, "CNY", _company.Id, _submitter);
        await _service.AddItemAsync(
            claim.Id, DateTime.UtcNow.Date, ExpenseCategoryCodes.Other, "Lunch", null,
            100m, "CNY", 1m, 100m, ExpensePaymentSourceCodes.EmployeePersonalAdvance,
            _costObject.Id, _submitter);
        _db.ChangeTracker.Clear();
        claim = await _db.ExpenseClaims.SingleAsync(item => item.Id == claim.Id);

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            _service.UpdateDraftAsync(
                claim.Id, claim.Version, claim.Title, claim.Purpose, "USD", claim.CompanyEntityId, _submitter));
    }

    [TestMethod]
    public async Task UserCannotAllocateToUnrelatedProjectEvenWithCallerBypassUnavailable()
    {
        var outsider = CreateUser("expense-outsider", "Expense Outsider");
        _db.Users.Add(outsider);
        await _db.SaveChangesAsync();
        var claim = await _service.CreateDraftAsync("Unauthorized project", null, "CNY", _company.Id, outsider);

        await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() =>
            _service.AddItemAsync(
                claim.Id, DateTime.UtcNow.Date, ExpenseCategoryCodes.Other, "Lunch", null,
                100m, "CNY", 1m, 100m, ExpensePaymentSourceCodes.EmployeePersonalAdvance,
                _costObject.Id, outsider));
    }

    [TestMethod]
    public async Task SelfReferentialManagerCannotBecomeFallbackApprover()
    {
        _submitter.ManagerId = _submitter.Id;
        var project = await _db.Projects.SingleAsync();
        project.ManagerId = _submitter.Id;
        await _db.SaveChangesAsync();
        var claim = await _service.CreateDraftAsync("Self manager", null, "CNY", _company.Id, _submitter);
        await _service.AddItemAsync(
            claim.Id, DateTime.UtcNow.Date, ExpenseCategoryCodes.Other, "Lunch", null,
            100m, "CNY", 1m, 100m, ExpensePaymentSourceCodes.EmployeePersonalAdvance,
            _costObject.Id, _submitter);
        _db.ChangeTracker.Clear();
        claim = await _db.ExpenseClaims.SingleAsync(item => item.Id == claim.Id);

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            _service.SubmitAsync(claim.Id, claim.Version, _submitter));
    }

    [TestMethod]
    public async Task OrphanedPayerCannotBeApprovedButCanBeReturned()
    {
        var (claim, task) = await CreateOrphanedPayerApprovalAsync();

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            _service.ActOnTaskAsync(task.Id, ExpenseApprovalTaskStatus.Approved, "No payer", _approver, false));
        _db.ChangeTracker.Clear();
        Assert.AreEqual(ExpenseApprovalTaskStatus.Pending,
            (await _db.ExpenseApprovalTasks.FindAsync(task.Id))?.Status);

        await _service.ActOnTaskAsync(task.Id, ExpenseApprovalTaskStatus.Returned, "Reassign payer", _approver, false);
        _db.ChangeTracker.Clear();
        Assert.AreEqual(ExpenseApprovalTaskStatus.Returned,
            (await _db.ExpenseApprovalTasks.FindAsync(task.Id))?.Status);
        Assert.AreEqual(ExpenseClaimBusinessStatus.Returned,
            (await _db.ExpenseClaims.FindAsync(claim.Id))?.BusinessStatus);
    }

    [TestMethod]
    public async Task OrphanedPayerCanBeRejected()
    {
        var (claim, task) = await CreateOrphanedPayerApprovalAsync();

        await _service.ActOnTaskAsync(task.Id, ExpenseApprovalTaskStatus.Rejected, "Unknown payer", _approver, false);
        _db.ChangeTracker.Clear();

        Assert.AreEqual(ExpenseApprovalTaskStatus.Rejected,
            (await _db.ExpenseApprovalTasks.FindAsync(task.Id))?.Status);
        Assert.AreEqual(ExpenseClaimBusinessStatus.Rejected,
            (await _db.ExpenseClaims.FindAsync(claim.Id))?.BusinessStatus);
    }

    [TestMethod]
    public async Task CannotApproveOwnClaim()
    {
        var claim = await _service.CreateDraftAsync("Self approval", null, "CNY", _company.Id, _submitter);
        var task = new ExpenseApprovalTask
        {
            ExpenseClaimId = claim.Id,
            StepType = ExpenseApprovalStepType.ProjectManager,
            Sequence = 1,
            AssigneeUserId = _submitter.Id,
            Status = ExpenseApprovalTaskStatus.Pending
        };
        _db.ExpenseApprovalTasks.Add(task);
        await _db.SaveChangesAsync();

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            _service.ActOnTaskAsync(task.Id, ExpenseApprovalTaskStatus.Approved, "No", _submitter, false));
    }

    private async Task<(ExpenseClaim Claim, ExpenseApprovalTask Task)> CreateOrphanedPayerApprovalAsync()
    {
        var claim = await _service.CreateDraftAsync("Orphaned payer", null, "CNY", _company.Id, _submitter);
        var item = new ExpenseItem
        {
            ExpenseClaimId = claim.Id,
            Sequence = 1,
            ExpenseDate = DateTime.UtcNow.Date,
            CategoryCode = "Travel",
            Description = "Legacy personal expense",
            OriginalAmount = 10,
            OriginalCurrency = "CNY",
            ExchangeRate = 1,
            ReimbursableAmount = 10,
            PaymentMethod = ExpensePaymentSourceCodes.EmployeePersonalAdvance,
            PaidById = null,
            PaidByDisplayName = "Deleted employee"
        };
        var task = new ExpenseApprovalTask
        {
            ExpenseClaimId = claim.Id,
            StepType = ExpenseApprovalStepType.ProjectManager,
            Sequence = 1,
            AssigneeUserId = _approver.Id,
            Status = ExpenseApprovalTaskStatus.Pending
        };
        _db.AddRange(item, task);
        await _db.SaveChangesAsync();
        return (claim, task);
    }

    private async Task<ExpenseClaim> CreateSubmittedClaimAsync(params (decimal Amount, string Source)[] items)
    {
        var claim = await _service.CreateDraftAsync("Payment sources", null, "CNY", _company.Id, _submitter);
        foreach (var (amount, source) in items)
        {
            await _service.AddItemAsync(
                claim.Id, DateTime.UtcNow.Date, "Transport", source, null,
                amount, "CNY", 1m, amount, source, _costObject.Id, _submitter, new ExpenseItemDetailsInput(Transport: new ExpenseTransportInput("Station A", "Station B", ExpenseTransportMode.ConventionalRail)));
        }
        _db.ChangeTracker.Clear();
        claim = await _db.ExpenseClaims.SingleAsync(value => value.Id == claim.Id);
        await ExpenseInvoiceFixture.AddConfirmedAsync(_db, claim.Id);
        await _service.SubmitAsync(claim.Id, claim.Version, _submitter);
        await _ocrGate.EvaluateAsync(claim.Id);
        _db.ChangeTracker.Clear();
        return claim;
    }

    private async Task<ExpenseApprovalTask> MoveToFinanceAsync(Guid claimId)
    {
        var projectTasks = await _db.ExpenseApprovalTasks.Where(value =>
                value.ExpenseClaimId == claimId && value.StepType == ExpenseApprovalStepType.ProjectManager &&
                value.Status == ExpenseApprovalTaskStatus.Pending)
            .OrderBy(value => value.ProjectId)
            .ToListAsync();
        foreach (var projectTask in projectTasks)
        {
            await _service.ActOnTaskAsync(projectTask.Id, ExpenseApprovalTaskStatus.Approved, "Project approved", _approver, false);
            _db.ChangeTracker.Clear();
        }
        return await _db.ExpenseApprovalTasks.SingleAsync(value =>
            value.ExpenseClaimId == claimId && value.StepType == ExpenseApprovalStepType.Finance &&
            value.Status == ExpenseApprovalTaskStatus.Pending);
    }

    private static User CreateUser(string id, string displayName) => new()
    {
        Id = id,
        UserName = id,
        DisplayName = displayName,
        AvatarRelativePath = User.DefaultAvatarPath
    };
}
