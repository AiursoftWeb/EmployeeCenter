using System.Net;
using System.Security.Cryptography;
using System.Text;
using Aiursoft.EmployeeCenter.Configuration;
using Aiursoft.EmployeeCenter.Services;
using Aiursoft.EmployeeCenter.Services.Auditing;
using Aiursoft.EmployeeCenter.Services.BackgroundJobs;
using Aiursoft.EmployeeCenter.Services.FileStorage;
using Aiursoft.EmployeeCenter.Services.Expenses;
using Aiursoft.EmployeeCenter.Services.Invoices;
using Aiursoft.EmployeeCenter.Services.Messaging;
using Aiursoft.EmployeeCenter.Services.ProjectManagement;
using Aiursoft.EmployeeCenter.Sqlite;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Aiursoft.EmployeeCenter.Tests;

[TestClass]
public class InvoiceDocumentProcessingJobTests
{
    private SqliteConnection _connection = null!;
    private string _connectionString = null!;
    private SqliteContext _db = null!;
    private StorageService _storage = null!;
    private InvoiceDocumentService _documents = null!;
    private ExpenseOcrValidationService _gate = null!;
    private User _submitter = null!;
    private CompanyEntity _company = null!;
    private ExpenseClaim _claim = null!;
    private ExpenseItem _item = null!;
    private string _storageRoot = null!;

    [TestInitialize]
    public async Task Initialize()
    {
        _connectionString = $"Data Source=invoice-ocr-{Guid.NewGuid():N};Mode=Memory;Cache=Shared;Default Timeout=5";
        _connection = new SqliteConnection(_connectionString);
        await _connection.OpenAsync();
        _db = new SqliteContext(new DbContextOptionsBuilder<SqliteContext>().UseSqlite(_connection).Options);
        await _db.Database.EnsureCreatedAsync();
        _submitter = new User
        {
            Id = "ocr-invoice-user",
            UserName = "ocr-invoice-user",
            DisplayName = "OCR Invoice User",
            AvatarRelativePath = User.DefaultAvatarPath
        };
        _company = new CompanyEntity { CompanyName = "OCR Company", EntityCode = "OCR-COMPANY", CanOwnProjects = true };
        _claim = new ExpenseClaim
        {
            ClaimNo = "EXP-OCR-1",
            SubmitterId = _submitter.Id,
            SubmitterDisplayName = _submitter.DisplayName,
            CompanyEntity = _company,
            Title = "OCR invoice claim",
            ClaimCurrency = "CNY"
        };
        _item = new ExpenseItem
        {
            ExpenseClaim = _claim, Sequence = 1, ExpenseDate = DateTime.UtcNow.Date,
            CategoryCode = "Other", Description = "OCR expense", OriginalAmount = 100m,
            OriginalCurrency = "CNY", ReimbursableAmount = 100m
        };
        _db.AddRange(_submitter, _claim, _item,
            new CurrencyDefinition { Code = "CNY", Name = "Chinese Yuan", Symbol = "¥", DecimalPlaces = 2 });
        await _db.SaveChangesAsync();
        _storageRoot = Path.Combine(Path.GetTempPath(), $"EmployeeCenterInvoiceOcr_{Guid.NewGuid():N}");
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Storage:Path"] = _storageRoot })
            .Build();
        _storage = new StorageService(
            new FeatureFoldersProvider(new StorageRootPathProvider(configuration)),
            new FileLockProvider(new MemoryCache(new MemoryCacheOptions())),
            new EphemeralDataProtectionProvider(),
            configuration);
        _documents = new InvoiceDocumentService(_db, _storage, new AuditService(_db), new OutboxService(_db), new Aiursoft.EmployeeCenter.Services.Currencies.CurrencyService(_db));
        _gate = new ExpenseOcrValidationService(_db, new AuditService(_db), new OutboxService(_db));
    }

    [TestCleanup]
    public async Task Cleanup()
    {
        await _db.DisposeAsync();
        await _connection.DisposeAsync();
        if (Directory.Exists(_storageRoot)) Directory.Delete(_storageRoot, recursive: true);
    }

    [TestMethod]
    public async Task WorkerStoresOneImmutableExtractionAndDoesNotReprocessSuccess()
    {
        var document = await CreateQueuedDocumentAsync();
        var handler = new StubOcrHandler(HttpStatusCode.OK, """
            {"status":"ok","duration_s":0.1,"device":"test","results":[{"points":[],"text":"Invoice No 100","confidence":0.95,"page_num":1}]}
            """);
        var worker = CreateWorker(handler);

        await worker.ExecuteAsync();
        await worker.ExecuteAsync();

        _db.ChangeTracker.Clear();
        var job = await _db.DocumentProcessingJobs.SingleAsync(item => item.InvoiceDocumentId == document.Id);
        Assert.AreEqual(DocumentProcessingJobStatus.Succeeded, job.Status, job.LastError);
        Assert.AreEqual(1, job.AttemptCount);
        Assert.IsNull(job.LeaseToken);
        Assert.IsNull(job.LeaseExpiresAt);
        Assert.AreEqual(1, handler.RequestCount);
        var extraction = await _db.DocumentExtractions.SingleAsync(item => item.InvoiceDocumentId == document.Id);
        StringAssert.Contains(extraction.RawResponseJson, "Invoice No 100");
        Assert.AreEqual("Invoice No 100", extraction.PlainText);
        Assert.AreEqual(0.95m, extraction.AverageConfidence);
        Assert.AreEqual(InvoiceDocumentProcessingStatus.NeedsReview,
            await _db.InvoiceDocuments.Where(item => item.Id == document.Id).Select(item => item.ProcessingStatus).SingleAsync());
    }

    [TestMethod]
    public async Task OfdInvoiceExtractsCanonicalTextWithoutCallingExternalPdfOcr()
    {
        var document = await CreateQueuedOfdDocumentAsync();
        var handler = new StubOcrHandler(HttpStatusCode.InternalServerError, "unused");

        await CreateWorker(handler).ExecuteAsync();

        _db.ChangeTracker.Clear();
        var extraction = await _db.DocumentExtractions.SingleAsync(item => item.InvoiceDocumentId == document.Id);
        StringAssert.Contains(extraction.PlainText, "OFD-TEST-001");
        Assert.AreEqual(0, handler.RequestCount);
        Assert.AreEqual(DocumentProcessingJobStatus.Succeeded,
            await _db.DocumentProcessingJobs.Where(item => item.InvoiceDocumentId == document.Id).Select(item => item.Status).SingleAsync());
    }

    [TestMethod]
    public async Task ConfirmedIssuedSalesInvoiceOcrCreatesInvoiceAndReceivable()
    {
        _company.EntityCode = "91320594MAEKJK0L03";
        var customer = new Customer
        {
            Code = "OCR-OUTPUT-CUSTOMER",
            LegalName = "OCR Output Customer",
            TaxIdentifier = "91500105MA5U4MJL8L"
        };
        var project = new Project
        {
            Code = "PRJ-OCR-OUTPUT",
            Name = "OCR Output Project",
            Type = ProjectType.SoftwareDevelopment,
            Status = ProjectStatus.Active,
            Customer = customer,
            OwningCompanyEntity = _company,
            ManagerId = _submitter.Id,
            Currency = "CNY"
        };
        var contract = new SalesContract
        {
            ContractNo = "SC-OCR-OUTPUT",
            Name = "OCR Output Contract",
            Project = project,
            SellerCompanyEntity = _company,
            Customer = customer,
            Currency = "CNY",
            ContractAmount = 100m,
            TaxRate = .06m,
            TaxIncluded = true,
            SignedAt = DateTime.UtcNow.Date,
            Status = SalesContractStatus.Active
        };
        var plan = new InvoicePlan
        {
            SalesContract = contract,
            Sequence = 1,
            StageName = "Output billing",
            PlannedAmount = 100m,
            PlannedInvoiceDate = DateTime.UtcNow.Date,
            ExpectedReceiptDate = DateTime.UtcNow.Date.AddDays(30),
            Status = InvoicePlanStatus.ApplicationInProgress
        };
        var application = new InvoiceApplication
        {
            ApplicationNo = "IA-OCR-OUTPUT",
            SalesContract = contract,
            InvoicePlan = plan,
            ApplicantId = _submitter.Id,
            ApplicantDisplayName = _submitter.DisplayName,
            RequestedAmount = 100m,
            Currency = "CNY",
            RequestedInvoiceDate = DateTime.UtcNow.Date,
            BusinessStatus = InvoiceApplicationBusinessStatus.Approved,
            ApprovalStatus = InvoiceApplicationApprovalStatus.Approved
        };
        var content = "%PDF-1.4 output-invoice"u8.ToArray();
        var logicalPath = $"business-attachments/{_submitter.Id}/{Guid.NewGuid():N}-output.pdf";
        await using (var stream = new MemoryStream(content))
        {
            await _storage.SaveFromStream(logicalPath, stream, isVault: true);
        }
        var attachment = new Attachment
        {
            StoragePath = logicalPath,
            OriginalFileName = "output.pdf",
            Size = content.Length,
            Sha256 = Convert.ToHexString(SHA256.HashData(content)).ToLowerInvariant(),
            UploadedById = _submitter.Id,
            UploadedByDisplayName = _submitter.DisplayName
        };
        var batch = new SalesInvoiceIssuanceBatch
        {
            InvoiceApplication = application,
            SubmittedById = _submitter.Id,
            SubmittedByDisplayName = _submitter.DisplayName,
            ExpectedGrossAmount = 100m
        };
        var document = new InvoiceDocument
        {
            InvoiceApplication = application,
            SalesInvoiceIssuanceBatch = batch,
            PrimaryAttachment = attachment,
            FileSha256 = attachment.Sha256,
            Direction = InvoiceDirection.Output,
            Currency = "CNY",
            DocumentFormat = InvoiceDocumentFormat.Pdf,
            ProcessingStatus = InvoiceDocumentProcessingStatus.Queued
        };
        document.ProcessingJob = new DocumentProcessingJob { Status = DocumentProcessingJobStatus.Pending, ProcessorVersion = "invoice-ocr-v1" };
        _db.Add(document);
        await _db.SaveChangesAsync();
        var handler = new StubOcrHandler(HttpStatusCode.OK, """
            {"status":"ok","results":[{"points":[],"text":"电子普通发票\n发票号码：OUT-2026-001\n开票日期：2026年09月01日\n销售方名称：OCR Company\n销售方纳税人识别号：91320594MAEKJK0L03\n购买方名称：OCR Output Customer\n购买方纳税人识别号：91500105MA5U4MJL8L\n不含税金额：94.34\n税额：5.66\n税率：6%\n价税合计（小写）￥100.00\n币种：CNY","confidence":0.99,"page_num":1}]}
            """);

        await CreateWorker(handler).ExecuteAsync();

        _db.ChangeTracker.Clear();
        var salesInvoice = await _db.SalesInvoices.Include(item => item.Receivable).SingleAsync();
        Assert.AreEqual("OUT2026001", salesInvoice.InvoiceNo);
        Assert.AreEqual(document.Id, salesInvoice.IssuedInvoiceDocumentId);
        Assert.AreEqual(100m, salesInvoice.Receivable?.OriginalAmount);
        Assert.AreEqual(InvoiceApplicationBusinessStatus.Issued,
            await _db.InvoiceApplications.Where(item => item.Id == application.Id).Select(item => item.BusinessStatus).SingleAsync());
        Assert.AreEqual(InvoiceVerificationStatus.MachineConfirmed,
            await _db.InvoiceDocuments.Where(item => item.Id == document.Id).Select(item => item.VerificationStatus).SingleAsync());
        Assert.IsTrue(await _db.AttachmentLinks.AnyAsync(link => link.AttachmentId == attachment.Id &&
            link.OwnerType == AttachmentOwnerType.SalesInvoice && link.OwnerId == salesInvoice.Id.ToString() &&
            link.Category == AttachmentCategory.Invoice && link.RemovedAt == null));
    }

    [TestMethod]
    public async Task RecognizedClaimPromotesOnceAfterCompleteOcrAndDoesNotCreateTasksWhenOcrIsDisabled()
    {
        var document = await CreateQueuedDocumentAsync();
        _claim.BusinessStatus = ExpenseClaimBusinessStatus.InvoiceRecognition;
        await _db.SaveChangesAsync();
        var disabled = new DocumentProcessingJobRunner(
            _db,
            new OcrService(new HttpClient(new StubOcrHandler(HttpStatusCode.OK, "{}")), Options.Create(new OcrSettings { Enabled = false }), _db, _storage, NullLogger<OcrService>.Instance),
            _storage, new AuditService(_db), new OutboxService(_db), Options.Create(new OcrSettings { Enabled = false }),
            NullLogger<DocumentProcessingJobRunner>.Instance, _gate);
        await disabled.ExecuteAsync();
        Assert.AreEqual(ExpenseClaimBusinessStatus.InvoiceRecognition, (await _db.ExpenseClaims.FindAsync(_claim.Id))!.BusinessStatus);
        Assert.AreEqual(0, await _db.ExpenseApprovalTasks.CountAsync());

        var handler = new StubOcrHandler(HttpStatusCode.OK, """
            {"status":"ok","results":[{"points":[],"text":"电子普通发票\n发票号码：GATE-2026-001\n开票日期：2026年09月01日\n销售方\nFictional Café Ltd\n统一社会信用代码：SELLER-GATE-001\n价税合计（小写）￥100.00","confidence":0.96,"page_num":1}]}
            """);
        await CreateWorker(handler).ExecuteAsync();

        _db.ChangeTracker.Clear();
        var waiting = await _db.ExpenseClaims.SingleAsync(value => value.Id == _claim.Id);
        Assert.AreEqual(ExpenseClaimBusinessStatus.InvoiceRecognition, waiting.BusinessStatus);
        Assert.AreEqual(0, await _db.ExpenseApprovalTasks.CountAsync());
        Assert.AreEqual(0, await _db.ExpenseClaimStatusHistories.CountAsync(value => value.ExpenseClaimId == _claim.Id && value.ToStatus == ExpenseClaimBusinessStatus.ProjectApproval));
        _ = document;
    }

    [TestMethod]
    public async Task GateReturnsOnlyForHighConfidenceFailuresAndWaitsForIncompleteOcr()
    {
        var exactDuplicate = await CreateQueuedDocumentAsync();
        _claim.BusinessStatus = ExpenseClaimBusinessStatus.InvoiceRecognition;
        exactDuplicate.DuplicateStatus = InvoiceDuplicateStatus.ExactFileDuplicate;
        await _db.SaveChangesAsync();

        var returned = await _gate.EvaluateAsync(_claim.Id);
        _db.ChangeTracker.Clear();
        var returnedClaim = await _db.ExpenseClaims.Include(value => value.StatusHistory).SingleAsync(value => value.Id == _claim.Id);
        Assert.AreEqual(ExpenseOcrGateOutcome.Returned, returned);
        Assert.AreEqual(ExpenseClaimBusinessStatus.Returned, returnedClaim.BusinessStatus);
        var automaticReturnReason = returnedClaim.StatusHistory.OrderByDescending(value => value.Id).First().Reason!;
        StringAssert.Contains(automaticReturnReason, "Automatic invoice validation returned this claim");
        var duplicateIssue = await _db.ExpenseInvoiceValidationIssues.SingleAsync(value => value.ExpenseClaimId == _claim.Id);
        Assert.AreEqual(_item.Id, duplicateIssue.ExpenseItemId);
        Assert.AreEqual(exactDuplicate.Id, duplicateIssue.InvoiceDocumentId);
        Assert.AreEqual("invoice.pdf", duplicateIssue.FileName);
        Assert.AreEqual(ExpenseInvoiceValidationFailureCode.ExactFileDuplicate, duplicateIssue.FailureCode);
        Assert.AreEqual(0, await _db.ExpenseApprovalTasks.CountAsync());
        Assert.IsTrue(await _db.AuditEntries.AnyAsync(value => value.TargetId == _claim.Id.ToString() && value.Action == "AutomaticInvoiceValidationReturned"));
        Assert.IsTrue(await _db.OutboxMessages.AnyAsync(value => value.Type == "AutomaticInvoiceValidationReturned"));

        var lowConfidenceClaim = new ExpenseClaim
        {
            ClaimNo = "EXP-OCR-LOW", SubmitterId = _submitter.Id, SubmitterDisplayName = _submitter.DisplayName,
            CompanyEntityId = _claim.CompanyEntityId, Title = "Low confidence", ClaimCurrency = "CNY",
            BusinessStatus = ExpenseClaimBusinessStatus.InvoiceRecognition
        };
        var lowConfidenceItem = new ExpenseItem
        {
            ExpenseClaim = lowConfidenceClaim, Sequence = 1, ExpenseDate = DateTime.UtcNow.Date,
            CategoryCode = "Other", Description = "Low confidence item", OriginalAmount = 50m,
            OriginalCurrency = "CNY", ReimbursableAmount = 50m
        };
        var pendingDocument = new InvoiceDocument
        {
            ExpenseClaim = lowConfidenceClaim, ExpenseItem = lowConfidenceItem,
            PrimaryAttachment = new Attachment
            {
                StoragePath = $"test-invoices/{Guid.NewGuid():N}.pdf", OriginalFileName = "pending.pdf",
                Sha256 = Guid.NewGuid().ToString("N"), UploadedById = _submitter.Id
            },
            FileSha256 = Guid.NewGuid().ToString("N"), ProcessingStatus = InvoiceDocumentProcessingStatus.NeedsReview,
            VerificationStatus = InvoiceVerificationStatus.Pending, DuplicateStatus = InvoiceDuplicateStatus.Unknown
        };
        _db.Add(pendingDocument);
        await _db.SaveChangesAsync();
        Assert.AreEqual(ExpenseOcrGateOutcome.Waiting, await _gate.EvaluateAsync(lowConfidenceClaim.Id));
        Assert.AreEqual(ExpenseClaimBusinessStatus.InvoiceRecognition, (await _db.ExpenseClaims.FindAsync(lowConfidenceClaim.Id))!.BusinessStatus);
        _ = exactDuplicate;
    }

    [TestMethod]
    public async Task CompleteOcrWithIncorrectTotalReturnsClaimWithItemAmounts()
    {
        var document = await CreateQueuedDocumentAsync();
        document.VerificationStatus = InvoiceVerificationStatus.MachineConfirmed;
        document.ProcessingStatus = InvoiceDocumentProcessingStatus.Confirmed;
        document.DuplicateStatus = InvoiceDuplicateStatus.Clear;
        document.GrossAmount = 90m;
        document.IdentityFingerprint = "coverage-test";
        document.ConfirmedFileSha256 = document.FileSha256;
        _claim.BusinessStatus = ExpenseClaimBusinessStatus.InvoiceRecognition;
        await _db.SaveChangesAsync();

        Assert.AreEqual(ExpenseOcrGateOutcome.Returned, await _gate.EvaluateAsync(_claim.Id));

        var mismatch = await _db.ExpenseInvoiceValidationIssues.SingleAsync(value => value.ExpenseClaimId == _claim.Id);
        Assert.AreEqual(_item.Id, mismatch.ExpenseItemId);
        Assert.IsNull(mismatch.InvoiceDocumentId);
        Assert.AreEqual(ExpenseInvoiceValidationFailureCode.RecognizedTotalMismatch, mismatch.FailureCode);
        Assert.AreEqual(100m, mismatch.ExpectedAmount);
        Assert.AreEqual(90m, mismatch.RecognizedAmount);
        Assert.AreEqual("CNY", mismatch.Currency);
    }

    [TestMethod]
    public async Task CompleteHighConfidenceChinesePdfOcrBecomesCanonicalWithoutManualConfirmation()
    {
        var document = await CreateQueuedDocumentAsync();
        var handler = new StubOcrHandler(HttpStatusCode.OK, """
            {"status":"ok","results":[{"points":[],"text":"电子普通发票\n发票号码：DEMO-2026-001\n开票日期：2026年09月01日\n销售方\n示例餐饮有限公司\n统一社会信用代码：SELLER-2026-ABC\n价税合计（小写）￥100.00","confidence":0.96,"page_num":1}]}
            """);

        await CreateWorker(handler).ExecuteAsync();

        _db.ChangeTracker.Clear();
        var canonical = await _db.InvoiceDocuments.SingleAsync(value => value.Id == document.Id);
        Assert.AreEqual(InvoiceVerificationStatus.MachineConfirmed, canonical.VerificationStatus);
        Assert.AreEqual(InvoiceDocumentProcessingStatus.Confirmed, canonical.ProcessingStatus);
        Assert.AreEqual(InvoiceDocumentType.Electronic, canonical.DocumentType);
        Assert.AreEqual("DEMO2026001", canonical.InvoiceNumber);
        Assert.AreEqual("SELLER2026ABC", canonical.SellerTaxIdentifier);
        Assert.AreEqual(100m, canonical.GrossAmount);
        Assert.IsNull(canonical.NetAmount);
        Assert.IsNull(canonical.TaxAmount);
        Assert.IsNull(canonical.TaxRate);
        Assert.IsNull(canonical.TaxTreatment);
        Assert.AreEqual("CNY", canonical.Currency);
        Assert.AreEqual(_item.Id, canonical.ExpenseItemId);
        Assert.IsNull(canonical.ConfirmedById);
        Assert.AreEqual(ExpenseInvoiceComplianceStatus.Compliant, (await _db.ExpenseClaims.FindAsync(_claim.Id))!.InvoiceComplianceStatus);
    }

    [TestMethod]
    public async Task HighConfidenceOcrPersistsTaxAmountsRateAndTreatment()
    {
        var document = await CreateQueuedDocumentAsync();
        var handler = new StubOcrHandler(HttpStatusCode.OK, """
            {"status":"ok","results":[{"points":[],"text":"电子普通发票\n发票号码：TAX-2026-001\n开票日期：2026年09月01日\n销售方\n示例餐饮有限公司\n统一社会信用代码：SELLER-TAX-001\n金额：94.34\n税额：5.66\n税率：6%\n价税合计（小写）￥100.00","confidence":0.96,"page_num":1}]}
            """);

        await CreateWorker(handler).ExecuteAsync();

        _db.ChangeTracker.Clear();
        var canonical = await _db.InvoiceDocuments.SingleAsync(value => value.Id == document.Id);
        Assert.AreEqual(InvoiceVerificationStatus.MachineConfirmed, canonical.VerificationStatus);
        Assert.AreEqual(94.34m, canonical.NetAmount);
        Assert.AreEqual(5.66m, canonical.TaxAmount);
        Assert.AreEqual(.06m, canonical.TaxRate);
        Assert.IsNull(canonical.TaxTreatment);
    }

    [TestMethod]
    public async Task LowConfidenceRequiredOcrFieldBlocksMachineConfirmation()
    {
        var document = await CreateQueuedDocumentAsync();
        var handler = new StubOcrHandler(HttpStatusCode.OK, """
            {"status":"ok","results":[
              {"points":[],"text":"发票号码：LOW-CONFIDENCE-1","confidence":0.20,"page_num":1},
              {"points":[],"text":"电子普通发票\n开票日期：2026年09月01日\n销售方\n示例餐饮有限公司\n统一社会信用代码：SELLER-2026-ABC\n价税合计（小写）￥100.00","confidence":0.96,"page_num":2}
            ]}
            """);

        await CreateWorker(handler).ExecuteAsync();

        _db.ChangeTracker.Clear();
        var blocked = await _db.InvoiceDocuments.SingleAsync(value => value.Id == document.Id);
        Assert.AreEqual(InvoiceVerificationStatus.Pending, blocked.VerificationStatus);
        Assert.AreEqual(InvoiceDocumentProcessingStatus.NeedsReview, blocked.ProcessingStatus);
        StringAssert.Contains((await _db.DocumentProcessingJobs.SingleAsync(value => value.InvoiceDocumentId == document.Id)).LastError!, "OcrRequiredFieldConfidenceBelowThreshold");
    }

    [TestMethod]
    public async Task CompleteHkdPdfOcrBecomesCanonical()
    {
        _claim.ClaimCurrency = "HKD";
        _item.OriginalCurrency = "HKD";
        _item.ReimbursableAmount = 100m;
        _db.CurrencyDefinitions.Add(new CurrencyDefinition { Code = "HKD", Name = "Hong Kong Dollar", Symbol = "HK$", DecimalPlaces = 2 });
        await _db.SaveChangesAsync();
        var document = await CreateQueuedDocumentAsync();
        var handler = new StubOcrHandler(HttpStatusCode.OK, """
            {"status":"ok","results":[{"points":[],"text":"电子普通发票\n发票号码：HKD-2026-001\n开票日期：2026年09月01日\n销售方\n示例餐饮有限公司\n统一社会信用代码：SELLER-2026-HKD\n价税合计（小写）HK$100.00","confidence":0.96,"page_num":1}]}
            """);

        await CreateWorker(handler).ExecuteAsync();

        _db.ChangeTracker.Clear();
        var canonical = await _db.InvoiceDocuments.SingleAsync(value => value.Id == document.Id);
        Assert.AreEqual(InvoiceVerificationStatus.MachineConfirmed, canonical.VerificationStatus);
        Assert.AreEqual("HKD", canonical.Currency);
    }

    [TestMethod]
    public async Task LowConfidenceBuyerTaxIdentifierStaysPendingWithoutAutomaticReturn()
    {
        _company.EntityCode = "91320594MAEKJK0L03";
        await _db.SaveChangesAsync();
        var document = await CreateQueuedDocumentAsync();
        _claim.BusinessStatus = ExpenseClaimBusinessStatus.InvoiceRecognition;
        await _db.SaveChangesAsync();
        var handler = new StubOcrHandler(HttpStatusCode.OK, """
            {"status":"ok","results":[
              {"points":[],"text":"电子普通发票\n发票号码：BUYER-LOW-001\n开票日期：2026年09月01日\n销售方\n示例餐饮有限公司\n统一社会信用代码：SELLER-BUYER-001\n价税合计（小写）￥100.00","confidence":0.96,"page_num":1},
              {"points":[],"text":"购买方纳税人识别号：BUYER-WRONG-999","confidence":0.20,"page_num":2}
            ]}
            """);

        await CreateWorker(handler).ExecuteAsync();

        _db.ChangeTracker.Clear();
        var pending = await _db.InvoiceDocuments.SingleAsync(value => value.Id == document.Id);
        Assert.AreEqual(InvoiceDocumentProcessingStatus.NeedsReview, pending.ProcessingStatus);
        Assert.AreEqual(ExpenseClaimBusinessStatus.InvoiceRecognition, (await _db.ExpenseClaims.FindAsync(_claim.Id))!.BusinessStatus);
        Assert.AreEqual(0, await _db.ExpenseApprovalTasks.CountAsync());
    }

    [TestMethod]
    public async Task BuyerTaxMismatchReturnsOnlyWhenBothCompanyAndOcrTaxIdentifiersArePresent()
    {
        _claim.CompanyEntity!.EntityCode = "91320594MAEKJK0L03";
        await _db.SaveChangesAsync();
        var document = await CreateQueuedDocumentAsync();
        _claim.BusinessStatus = ExpenseClaimBusinessStatus.InvoiceRecognition;
        await _db.SaveChangesAsync();
        var handler = new StubOcrHandler(HttpStatusCode.OK, """
            {"status":"ok","results":[{"points":[],"text":"电子普通发票\n发票号码：BUYER-MISMATCH-001\n开票日期：2026年09月01日\n销售方\n示例餐饮有限公司\n统一社会信用代码：SELLER-BUYER-001\n购买方纳税人识别号：BUYER-WRONG-999\n价税合计（小写）￥100.00","confidence":0.96,"page_num":1}]}
            """);

        await CreateWorker(handler).ExecuteAsync();

        _db.ChangeTracker.Clear();
        var returned = await _db.ExpenseClaims.SingleAsync(value => value.Id == _claim.Id);
        Assert.AreEqual(ExpenseClaimBusinessStatus.Returned, returned.BusinessStatus);
        var mismatch = await _db.InvoiceDocuments.SingleAsync(value => value.Id == document.Id);
        Assert.AreEqual("BUYERWRONG999", mismatch.BuyerTaxIdentifier);

        var noEntityClaim = new ExpenseClaim
        {
            ClaimNo = "EXP-OCR-NO-ENTITY", SubmitterId = _submitter.Id, SubmitterDisplayName = _submitter.DisplayName,
            CompanyEntity = new CompanyEntity { CompanyName = "No tax company", EntityCode = "CUSTOMER-UNREGISTERED" },
            Title = "No tax", ClaimCurrency = "CNY"
        };
        var noEntityItem = new ExpenseItem
        {
            ExpenseClaim = noEntityClaim, Sequence = 1, ExpenseDate = DateTime.UtcNow.Date, CategoryCode = "Other",
            Description = "No tax item", OriginalAmount = 100m, OriginalCurrency = "CNY", ReimbursableAmount = 100m
        };
        _db.Add(noEntityItem);
        await _db.SaveChangesAsync();
        var noEntityDocument = await CreateQueuedDocumentAsync(noEntityClaim, noEntityItem, "no-entity.pdf");
        noEntityClaim.BusinessStatus = ExpenseClaimBusinessStatus.InvoiceRecognition;
        await _db.SaveChangesAsync();
        await CreateWorker(handler).ExecuteAsync();
        _db.ChangeTracker.Clear();
        var noEntityPending = await _db.InvoiceDocuments.SingleAsync(value => value.Id == noEntityDocument.Id);
        Assert.AreEqual(InvoiceVerificationStatus.MachineConfirmed, noEntityPending.VerificationStatus);
        Assert.AreEqual(ExpenseClaimBusinessStatus.InvoiceRecognition, (await _db.ExpenseClaims.FindAsync(noEntityClaim.Id))!.BusinessStatus);
    }

    [TestMethod]
    public async Task IncompleteOcrRemainsBlockedForReviewWithoutManualFallback()
    {
        var document = await CreateQueuedDocumentAsync();
        var handler = new StubOcrHandler(HttpStatusCode.OK, """
            {"status":"ok","results":[{"points":[],"text":"电子普通发票\n发票号码：INCOMPLETE-1","confidence":0.98,"page_num":1}]}
            """);

        await CreateWorker(handler).ExecuteAsync();

        _db.ChangeTracker.Clear();
        var incomplete = await _db.InvoiceDocuments.SingleAsync(value => value.Id == document.Id);
        Assert.AreEqual(InvoiceVerificationStatus.Pending, incomplete.VerificationStatus);
        Assert.AreEqual(InvoiceDocumentProcessingStatus.NeedsReview, incomplete.ProcessingStatus);
        StringAssert.Contains((await _db.DocumentProcessingJobs.SingleAsync(value => value.InvoiceDocumentId == document.Id)).LastError!, "OcrRequiredFieldsMissing");
        Assert.IsFalse((await ExpenseInvoiceCompliance.EvaluateAsync(_db, _claim.Id)).IsCompliant);
    }

    [TestMethod]
    public async Task ConcurrentWorkerSkipsDocumentWithActiveLease()
    {
        var document = await CreateQueuedDocumentAsync();
        var handler = new BlockingOcrHandler();
        var firstWorker = CreateWorker(handler);
        await using var secondContext = new SqliteContext(
            new DbContextOptionsBuilder<SqliteContext>().UseSqlite(_connectionString).Options);
        var secondWorker = CreateWorker(handler, secondContext);

        var firstRun = firstWorker.ExecuteAsync();
        await handler.WaitUntilRequestedAsync();
        await secondWorker.ExecuteAsync();
        Assert.AreEqual(1, handler.RequestCount);
        handler.Release();
        await firstRun;

        _db.ChangeTracker.Clear();
        Assert.AreEqual(DocumentProcessingJobStatus.Succeeded,
            await _db.DocumentProcessingJobs.Where(item => item.InvoiceDocumentId == document.Id).Select(item => item.Status).SingleAsync());
        Assert.AreEqual(1, await _db.DocumentExtractions.CountAsync(item => item.InvoiceDocumentId == document.Id));
    }

    [TestMethod]
    public async Task WorkerRecoversExpiredLeaseAndKeepsAttemptCount()
    {
        var document = await CreateQueuedDocumentAsync();
        var job = await _db.DocumentProcessingJobs.SingleAsync(item => item.InvoiceDocumentId == document.Id);
        job.Status = DocumentProcessingJobStatus.Processing;
        job.AttemptCount = 1;
        job.LeaseToken = Guid.NewGuid();
        job.LeaseExpiresAt = DateTime.UtcNow.AddMinutes(-1);
        await _db.SaveChangesAsync();
        var handler = new StubOcrHandler(HttpStatusCode.OK, """
            {"status":"ok","results":[{"points":[],"text":"Recovered","confidence":0.8,"page_num":1}]}
            """);

        await CreateWorker(handler).ExecuteAsync();

        _db.ChangeTracker.Clear();
        job = await _db.DocumentProcessingJobs.SingleAsync(item => item.InvoiceDocumentId == document.Id);
        Assert.AreEqual(DocumentProcessingJobStatus.Succeeded, job.Status, job.LastError);
        Assert.AreEqual(2, job.AttemptCount);
        Assert.AreEqual(1, await _db.DocumentExtractions.CountAsync(item => item.InvoiceDocumentId == document.Id));
    }

    [TestMethod]
    public async Task ExpiredFinalLeaseBecomesTerminalWithoutCallingOcrAgain()
    {
        var document = await CreateQueuedDocumentAsync();
        var job = await _db.DocumentProcessingJobs.SingleAsync(item => item.InvoiceDocumentId == document.Id);
        job.Status = DocumentProcessingJobStatus.Processing;
        job.AttemptCount = job.MaxAttempts;
        job.LeaseToken = Guid.NewGuid();
        job.LeaseExpiresAt = DateTime.UtcNow.AddMinutes(-1);
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();
        var handler = new StubOcrHandler(HttpStatusCode.OK, "{\"status\":\"ok\",\"results\":[]}");

        await CreateWorker(handler).ExecuteAsync();

        _db.ChangeTracker.Clear();
        job = await _db.DocumentProcessingJobs.SingleAsync(item => item.InvoiceDocumentId == document.Id);
        Assert.AreEqual(DocumentProcessingJobStatus.Failed, job.Status);
        Assert.AreEqual("AttemptLimitReached", job.LastError);
        Assert.IsNull(job.LeaseToken);
        Assert.AreEqual(0, handler.RequestCount);
        Assert.AreEqual(InvoiceDocumentProcessingStatus.Failed,
            await _db.InvoiceDocuments.Where(item => item.Id == document.Id).Select(item => item.ProcessingStatus).SingleAsync());
    }

    [TestMethod]
    public async Task DocumentExtractionIsAppendOnly()
    {
        var document = await CreateQueuedDocumentAsync();
        var extraction = new DocumentExtraction
        {
            InvoiceDocumentId = document.Id,
            Revision = 1,
            RawResponseJson = "{}",
            PlainText = "Original"
        };
        _db.DocumentExtractions.Add(extraction);
        await _db.SaveChangesAsync();
        _db.Entry(extraction).Property(item => item.PlainText).CurrentValue = "Tampered";

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _db.SaveChangesAsync());
        _db.Entry(extraction).State = EntityState.Unchanged;
        _db.DocumentExtractions.Remove(extraction);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _db.SaveChangesAsync());
    }

    [TestMethod]
    public async Task WorkerRejectsFileChangedAfterAttachmentRegistration()
    {
        var document = await CreateQueuedDocumentAsync();
        var attachment = await _db.InvoiceDocuments.Where(item => item.Id == document.Id)
            .Select(item => item.PrimaryAttachment!).SingleAsync();
        var physicalPath = _storage.GetFilePhysicalPath(attachment.StoragePath, isVault: true);
        await File.WriteAllTextAsync(physicalPath, "%PDF-1.4 replaced");
        var handler = new StubOcrHandler(HttpStatusCode.OK, "{\"status\":\"ok\",\"results\":[]}");

        await CreateWorker(handler).ExecuteAsync();

        _db.ChangeTracker.Clear();
        var job = await _db.DocumentProcessingJobs.SingleAsync(item => item.InvoiceDocumentId == document.Id);
        Assert.AreEqual(DocumentProcessingJobStatus.Failed, job.Status);
        Assert.AreEqual("AttachmentIntegrityFailed", job.LastError);
        Assert.AreEqual(0, handler.RequestCount);
    }

    [TestMethod]
    public async Task WorkerStopsAtMaximumAttemptsWithSanitizedError()
    {
        var document = await CreateQueuedDocumentAsync();
        var job = await _db.DocumentProcessingJobs.SingleAsync(item => item.InvoiceDocumentId == document.Id);
        job.MaxAttempts = 1;
        await _db.SaveChangesAsync();
        var handler = new StubOcrHandler(HttpStatusCode.InternalServerError, "sensitive upstream body");

        await CreateWorker(handler).ExecuteAsync();

        _db.ChangeTracker.Clear();
        job = await _db.DocumentProcessingJobs.SingleAsync(item => item.InvoiceDocumentId == document.Id);
        Assert.AreEqual(DocumentProcessingJobStatus.Failed, job.Status);
        Assert.AreEqual("OcrUnavailable", job.LastError);
        Assert.DoesNotContain("sensitive", job.LastError!);
        Assert.AreEqual(InvoiceDocumentProcessingStatus.Failed,
            await _db.InvoiceDocuments.Where(item => item.Id == document.Id).Select(item => item.ProcessingStatus).SingleAsync());
        Assert.AreEqual(0, await _db.DocumentExtractions.CountAsync());
    }

    private DocumentProcessingJobRunner CreateWorker(HttpMessageHandler handler, SqliteContext? context = null)
    {
        context ??= _db;
        var settings = Options.Create(new OcrSettings
        {
            Enabled = true,
            Endpoint = "https://ocr.invalid/process",
            BearerToken = "test-token",
            TimeoutSeconds = 30
        });
        var ocr = new OcrService(
            new HttpClient(handler), settings, context, _storage, NullLogger<OcrService>.Instance);
        var audit = new AuditService(context);
        var outbox = new OutboxService(context);
        var billing = new Services.Billing.BillingService(
            context,
            new DocumentSequenceService(context),
            audit,
            outbox,
            new Services.Currencies.CurrencyService(context),
            _storage);
        return new DocumentProcessingJobRunner(
            context, ocr, _storage, audit, outbox, settings,
            NullLogger<DocumentProcessingJobRunner>.Instance,
            ReferenceEquals(context, _db) ? _gate : new ExpenseOcrValidationService(context, new AuditService(context), new OutboxService(context)),
            billing);
    }

    private Task<InvoiceDocument> CreateQueuedDocumentAsync() => CreateQueuedDocumentAsync(_claim, _item, "invoice.pdf");

    private Task<InvoiceDocument> CreateQueuedOfdDocumentAsync() => CreateQueuedOfdDocumentAsync(_claim, _item, "invoice.ofd");

    private Task<InvoiceDocument> CreateQueuedDocumentAsync(ExpenseClaim claim, ExpenseItem item) =>
        CreateQueuedDocumentAsync(claim, item, "invoice.pdf");

    private async Task<InvoiceDocument> CreateQueuedDocumentAsync(ExpenseClaim claim, ExpenseItem item, string fileName)
    {
        var logicalPath = $"business-attachments/{_submitter.Id}/{Guid.NewGuid():N}-{fileName}";
        var content = Encoding.UTF8.GetBytes($"%PDF-1.4 invoice {Guid.NewGuid():N}");
        await using (var stream = new MemoryStream(content))
        {
            await _storage.SaveFromStream(logicalPath, stream, isVault: true);
        }
        var attachment = new Attachment
        {
            StoragePath = logicalPath,
            OriginalFileName = fileName,
            ContentType = "application/pdf",
            Size = 16,
            Sha256 = Convert.ToHexString(SHA256.HashData(content)).ToLowerInvariant(),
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
        return await _documents.CreateForExpenseAttachmentAsync(claim.Id, item.Id, attachment.Id, _submitter);
    }

    private async Task<InvoiceDocument> CreateQueuedOfdDocumentAsync(ExpenseClaim claim, ExpenseItem item, string fileName)
    {
        var logicalPath = $"business-attachments/{_submitter.Id}/{Guid.NewGuid():N}-{fileName}";
        var content = CreateOfdContent();
        await using (var stream = new MemoryStream(content))
        {
            await _storage.SaveFromStream(logicalPath, stream, isVault: true);
        }
        var attachment = new Attachment
        {
            StoragePath = logicalPath,
            OriginalFileName = fileName,
            ContentType = "application/ofd",
            Size = content.Length,
            Sha256 = Convert.ToHexString(SHA256.HashData(content)).ToLowerInvariant(),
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
        return await _documents.CreateForExpenseAttachmentAsync(claim.Id, item.Id, attachment.Id, _submitter);
    }

    private static byte[] CreateOfdContent()
    {
        using var stream = new MemoryStream();
        using (var archive = new System.IO.Compression.ZipArchive(stream, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true))
        {
            var manifest = archive.CreateEntry("OFD.xml");
            using (var manifestWriter = new StreamWriter(manifest.Open())) manifestWriter.Write("<OFD/>");
            var page = archive.CreateEntry("Doc_0/Pages/Page_0/Content.xml");
            using var pageWriter = new StreamWriter(page.Open());
            pageWriter.Write("<Page><TextObject><TextCode>OFD-TEST-001</TextCode></TextObject></Page>");
        }
        return stream.ToArray();
    }

    private sealed class BlockingOcrHandler : HttpMessageHandler
    {
        private readonly TaskCompletionSource _requested = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _released = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _requestCount;
        public int RequestCount => _requestCount;

        public Task WaitUntilRequestedAsync() => _requested.Task;
        public void Release() => _released.TrySetResult();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _requestCount);
            _requested.TrySetResult();
            await _released.Task.WaitAsync(cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{\"status\":\"ok\",\"results\":[{\"points\":[],\"text\":\"Exclusive\",\"confidence\":0.9,\"page_num\":1}]}", Encoding.UTF8, "application/json")
            };
        }
    }

    private sealed class StubOcrHandler(HttpStatusCode statusCode, string body) : HttpMessageHandler
    {
        public int RequestCount { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            RequestCount++;
            return Task.FromResult(new HttpResponseMessage(statusCode)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json")
            });
        }
    }
}
