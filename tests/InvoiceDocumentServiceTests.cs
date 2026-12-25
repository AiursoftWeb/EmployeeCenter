using Aiursoft.EmployeeCenter.Services.Auditing;
using System.Security.Cryptography;
using Aiursoft.EmployeeCenter.Services.FileStorage;
using Aiursoft.EmployeeCenter.Services.Invoices;
using Aiursoft.EmployeeCenter.Services.Messaging;
using Aiursoft.EmployeeCenter.Sqlite;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Caching.Memory;

namespace Aiursoft.EmployeeCenter.Tests;

[TestClass]
public class InvoiceDocumentServiceTests
{
    private SqliteConnection _connection = null!;
    private SqliteContext _db = null!;
    private StorageService _storage = null!;
    private string _storageRoot = null!;
    private InvoiceDocumentService _service = null!;
    private User _submitter = null!;
    private ExpenseClaim _claim = null!;
    private ExpenseItem _item = null!;

    [TestInitialize]
    public async Task Initialize()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        await _connection.OpenAsync();
        _db = new SqliteContext(new DbContextOptionsBuilder<SqliteContext>().UseSqlite(_connection).Options);
        await _db.Database.EnsureCreatedAsync();
        _submitter = new User
        {
            Id = "invoice-submitter",
            UserName = "invoice-submitter",
            DisplayName = "Invoice Submitter",
            AvatarRelativePath = User.DefaultAvatarPath
        };
        var company = new CompanyEntity { CompanyName = "Invoice Company", EntityCode = "INVOICE-COMPANY", CanOwnProjects = true };
        _claim = new ExpenseClaim
        {
            ClaimNo = "EXP-INVOICE-1",
            SubmitterId = _submitter.Id,
            SubmitterDisplayName = _submitter.DisplayName,
            CompanyEntity = company,
            Title = "Invoice claim",
            ClaimCurrency = "CNY"
        };
        _item = new ExpenseItem
        {
            ExpenseClaim = _claim,
            Sequence = 1,
            ExpenseDate = DateTime.UtcNow.Date,
            CategoryCode = "Transport",
            Description = "Taxi",
            OriginalAmount = 100m,
            OriginalCurrency = "CNY",
            ReimbursableAmount = 100m
        };
        _db.AddRange(_submitter, _claim, _item,
            new CurrencyDefinition { Code = "CNY", Name = "Chinese Yuan", Symbol = "¥", DecimalPlaces = 2 });
        await _db.SaveChangesAsync();
        _storageRoot = Path.Combine(Path.GetTempPath(), $"EmployeeCenterInvoiceDocuments_{Guid.NewGuid():N}");
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Storage:Path"] = _storageRoot })
            .Build();
        _storage = new StorageService(
            new FeatureFoldersProvider(new StorageRootPathProvider(configuration)),
            new FileLockProvider(new MemoryCache(new MemoryCacheOptions())),
            new EphemeralDataProtectionProvider(),
            configuration);
        _service = new InvoiceDocumentService(_db, _storage, new AuditService(_db), new OutboxService(_db), new Aiursoft.EmployeeCenter.Services.Currencies.CurrencyService(_db));
    }

    [TestCleanup]
    public async Task Cleanup()
    {
        await _db.DisposeAsync();
        await _connection.DisposeAsync();
        if (Directory.Exists(_storageRoot)) Directory.Delete(_storageRoot, recursive: true);
    }

    [TestMethod]
    public async Task InvoiceAttachmentCreatesExactlyOneDocumentAndJob()
    {
        var attachment = await AddInvoiceAttachmentAsync(_claim, "invoice.pdf", "a".PadLeft(64, 'a'));

        var first = await _service.CreateForExpenseAttachmentAsync(_claim.Id, _item.Id, attachment.Id, _submitter);
        var second = await _service.CreateForExpenseAttachmentAsync(_claim.Id, _item.Id, attachment.Id, _submitter);

        Assert.AreEqual(first.Id, second.Id);
        Assert.AreEqual(1, await _db.InvoiceDocuments.CountAsync());
        Assert.AreEqual(1, await _db.DocumentProcessingJobs.CountAsync());
        Assert.AreEqual(DocumentProcessingJobStatus.Pending, (await _db.DocumentProcessingJobs.SingleAsync()).Status);
        Assert.AreEqual(ExpenseInvoiceComplianceStatus.Pending, (await _db.ExpenseClaims.FindAsync(_claim.Id))?.InvoiceComplianceStatus);
    }

    [TestMethod]
    public async Task ExpenseItemOwnedInvoiceCannotBeReusedByAnotherItem()
    {
        var attachment = await AddInvoiceAttachmentAsync(_claim, "exclusive.pdf", new string('a', 64));
        var first = await _service.CreateForExpenseAttachmentAsync(_claim.Id, _item.Id, attachment.Id, _submitter);
        var secondItem = new ExpenseItem
        {
            ExpenseClaim = _claim, Sequence = 2, ExpenseDate = DateTime.UtcNow.Date,
            CategoryCode = "Other", Description = "Second expense", OriginalAmount = 1m,
            OriginalCurrency = "CNY", ReimbursableAmount = 1m
        };
        _db.ExpenseItems.Add(secondItem);
        await _db.SaveChangesAsync();

        var error = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            _service.CreateForExpenseAttachmentAsync(_claim.Id, secondItem.Id, attachment.Id, _submitter));

        Assert.AreEqual(InvoiceDocumentService.SingleItemOwnershipMessage, error.Message);
        Assert.AreEqual(_item.Id, (await _db.InvoiceDocuments.FindAsync(first.Id))!.ExpenseItemId);
    }

    [TestMethod]
    [DataRow(ExpenseClaimBusinessStatus.Returned)]
    [DataRow(ExpenseClaimBusinessStatus.Withdrawn)]
    public async Task ReturnedOrWithdrawnClaimInvoiceCanBeReusedByAnotherClaim(ExpenseClaimBusinessStatus sourceStatus)
    {
        const string marker = "reusable-unpaid-invoice";
        var sourceAttachment = await AddInvoiceAttachmentAsync(_claim, "source.pdf", marker);
        var sourceDocument = await _service.CreateForExpenseAttachmentAsync(_claim.Id, _item.Id, sourceAttachment.Id, _submitter);
        _claim.BusinessStatus = sourceStatus;
        var targetClaim = NewClaim("EXP-INVOICE-2", "Resubmitted invoice claim");
        var targetItem = NewItem(targetClaim, 1, 100m, "Resubmitted taxi");
        _db.AddRange(targetClaim, targetItem);
        await _db.SaveChangesAsync();
        var targetAttachment = await AddInvoiceAttachmentAsync(targetClaim, "resubmitted.pdf", marker);

        var targetDocument = await _service.CreateForExpenseAttachmentAsync(targetClaim.Id, targetItem.Id, targetAttachment.Id, _submitter);

        Assert.AreNotEqual(sourceDocument.Id, targetDocument.Id);
        Assert.AreEqual(InvoiceDuplicateStatus.Unknown, targetDocument.DuplicateStatus);
        Assert.AreEqual(DocumentProcessingJobStatus.Pending, targetDocument.ProcessingJob?.Status);
    }

    [TestMethod]
    [DataRow(ExpenseClaimBusinessStatus.Rejected)]
    [DataRow(ExpenseClaimBusinessStatus.ProjectApproval)]
    [DataRow(ExpenseClaimBusinessStatus.Paid)]
    public async Task RejectedOrActiveClaimInvoiceCannotBeReusedByAnotherClaim(ExpenseClaimBusinessStatus sourceStatus)
    {
        const string marker = "blocked-invoice";
        var sourceAttachment = await AddInvoiceAttachmentAsync(_claim, "source.pdf", marker);
        await _service.CreateForExpenseAttachmentAsync(_claim.Id, _item.Id, sourceAttachment.Id, _submitter);
        _claim.BusinessStatus = sourceStatus;
        var targetClaim = NewClaim("EXP-INVOICE-3", "Blocked invoice claim");
        var targetItem = NewItem(targetClaim, 1, 100m, "Blocked taxi");
        _db.AddRange(targetClaim, targetItem);
        await _db.SaveChangesAsync();
        var targetAttachment = await AddInvoiceAttachmentAsync(targetClaim, "resubmitted.pdf", marker);

        var error = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            _service.CreateForExpenseAttachmentAsync(targetClaim.Id, targetItem.Id, targetAttachment.Id, _submitter));

        Assert.AreEqual(InvoiceDocumentService.ActiveInvoiceDuplicateMessage, error.Message);
        Assert.AreEqual(1, await _db.InvoiceDocuments.CountAsync());
    }

    [TestMethod]
    public async Task WithdrawnInvoiceAuditFingerprintDoesNotBlockAResubmittedInvoice()
    {
        const string marker = "withdrawn-audit-reuse";
        var sourceAttachment = await AddInvoiceAttachmentAsync(_claim, "source.pdf", marker);
        var source = await _service.CreateForExpenseAttachmentAsync(_claim.Id, _item.Id, sourceAttachment.Id, _submitter);
        source.ConfirmedFileSha256 = source.FileSha256;
        source.IdentityFingerprint = InvoiceDocumentService.ComputeIdentityFingerprint(null, "WITHDRAWN-1", "SELLER-WITHDRAWN");
        _claim.BusinessStatus = ExpenseClaimBusinessStatus.Withdrawn;
        var targetClaim = NewClaim("EXP-INVOICE-REUSE", "Resubmitted invoice");
        var targetItem = NewItem(targetClaim, 1, 100m, "Resubmitted invoice");
        _db.AddRange(targetClaim, targetItem);
        await _db.SaveChangesAsync();
        var targetAttachment = await AddInvoiceAttachmentAsync(targetClaim, "replacement.pdf", marker);

        var replacement = await _service.CreateForExpenseAttachmentAsync(targetClaim.Id, targetItem.Id, targetAttachment.Id, _submitter);

        Assert.AreNotEqual(source.Id, replacement.Id);
        Assert.AreEqual(DocumentProcessingJobStatus.Pending, replacement.ProcessingJob?.Status);
    }

    [TestMethod]
    public async Task SameClaimInvoiceCannotBeReusedByAnotherActiveItemEvenAfterReturn()
    {
        const string marker = "same-claim-different-item";
        var sourceAttachment = await AddInvoiceAttachmentAsync(_claim, "first.pdf", marker);
        await _service.CreateForExpenseAttachmentAsync(_claim.Id, _item.Id, sourceAttachment.Id, _submitter);
        _claim.BusinessStatus = ExpenseClaimBusinessStatus.Returned;
        var secondItem = NewItem(_claim, 2, 100m, "Another expense");
        _db.ExpenseItems.Add(secondItem);
        await _db.SaveChangesAsync();
        var duplicateAttachment = await AddInvoiceAttachmentAsync(_claim, "second.pdf", marker);

        var error = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            _service.CreateForExpenseAttachmentAsync(_claim.Id, secondItem.Id, duplicateAttachment.Id, _submitter));

        Assert.AreEqual(InvoiceDocumentService.ActiveInvoiceDuplicateMessage, error.Message);
    }

    [TestMethod]
    public async Task ExplicitlyUnlinkedInvoiceDoesNotBlockAReplacementInAnotherActiveItem()
    {
        const string marker = "unlinked-same-claim";
        var originalAttachment = await AddInvoiceAttachmentAsync(_claim, "original.pdf", marker);
        await _service.CreateForExpenseAttachmentAsync(_claim.Id, _item.Id, originalAttachment.Id, _submitter);
        _claim.BusinessStatus = ExpenseClaimBusinessStatus.Returned;
        originalAttachment.DeletedAt = DateTime.UtcNow;
        originalAttachment.Links.Single().RemovedAt = DateTime.UtcNow;
        var replacementItem = NewItem(_claim, 2, 100m, "Replacement expense");
        _db.ExpenseItems.Add(replacementItem);
        await _db.SaveChangesAsync();
        var replacementAttachment = await AddInvoiceAttachmentAsync(_claim, "replacement.pdf", marker);

        var replacement = await _service.CreateForExpenseAttachmentAsync(_claim.Id, replacementItem.Id, replacementAttachment.Id, _submitter);

        Assert.AreEqual(replacementItem.Id, replacement.ExpenseItemId);
        Assert.AreEqual(2, await _db.InvoiceDocuments.CountAsync());
        Assert.AreEqual(InvoiceDuplicateStatus.Unknown, replacement.DuplicateStatus);
    }

    [TestMethod]
    public async Task UnownedHistoricalInvoiceDoesNotBlockAReplacementInTheSameClaim()
    {
        const string marker = "historical-unowned";
        var historicalAttachment = await AddInvoiceAttachmentAsync(_claim, "historical.pdf", marker);
        var historicalDocument = await _service.CreateForExpenseAttachmentAsync(_claim.Id, _item.Id, historicalAttachment.Id, _submitter);
        historicalDocument.ExpenseItemId = null;
        _claim.BusinessStatus = ExpenseClaimBusinessStatus.Returned;
        await _db.SaveChangesAsync();
        var replacementItem = NewItem(_claim, 2, 100m, "Replacement expense");
        _db.ExpenseItems.Add(replacementItem);
        await _db.SaveChangesAsync();
        var replacementAttachment = await AddInvoiceAttachmentAsync(_claim, "replacement.pdf", marker);

        var replacement = await _service.CreateForExpenseAttachmentAsync(_claim.Id, replacementItem.Id, replacementAttachment.Id, _submitter);

        Assert.AreNotEqual(historicalDocument.Id, replacement.Id);
        Assert.AreEqual(replacementItem.Id, replacement.ExpenseItemId);
        Assert.AreEqual(InvoiceDuplicateStatus.Unknown, replacement.DuplicateStatus);
    }

    [TestMethod]
    public async Task SameItemDuplicateInvoiceReturnsExistingDocument()
    {
        const string marker = "same-item-duplicate";
        var firstAttachment = await AddInvoiceAttachmentAsync(_claim, "first.pdf", marker);
        var first = await _service.CreateForExpenseAttachmentAsync(_claim.Id, _item.Id, firstAttachment.Id, _submitter);
        var duplicateAttachment = await AddInvoiceAttachmentAsync(_claim, "duplicate.pdf", marker);

        var duplicate = await _service.CreateForExpenseAttachmentAsync(_claim.Id, _item.Id, duplicateAttachment.Id, _submitter);

        Assert.AreEqual(first.Id, duplicate.Id);
        Assert.AreEqual(1, await _db.InvoiceDocuments.CountAsync());
    }

    [TestMethod]
    public async Task ManualConfirmationAndAllocationAreExplicitlyDisabled()
    {
        var attachment = await AddInvoiceAttachmentAsync(_claim, "automatic.pdf", new string('b', 64));
        var document = await _service.CreateForExpenseAttachmentAsync(_claim.Id, _item.Id, attachment.Id, _submitter);

        var confirm = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _service.ConfirmAsync(
            document.Id, document.Version, InvoiceDocumentType.Electronic, null, "MANUAL-1", "SELLER-1", null,
            DateTime.UtcNow.Date, null, null, 1m, "CNY", _submitter));
        var allocate = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            _service.AllocateAsync(document.Id, _item.Id, 1m, _submitter));

        Assert.AreEqual(InvoiceDocumentService.ManualWorkflowDisabledMessage, confirm.Message);
        Assert.AreEqual(InvoiceDocumentService.ManualWorkflowDisabledMessage, allocate.Message);
    }

    [TestMethod]
    public async Task NonPdfInvoiceIsPersistedForManualHandlingWithoutOcrQueue()
    {
        var attachment = await AddInvoiceAttachmentAsync(_claim, "invoice.png", "b".PadLeft(64, 'b'));

        var document = await _service.CreateForExpenseAttachmentAsync(_claim.Id, _item.Id, attachment.Id, _submitter);

        Assert.AreEqual(InvoiceDocumentProcessingStatus.Unsupported, document.ProcessingStatus);
        Assert.AreEqual(DocumentProcessingJobStatus.Cancelled, document.ProcessingJob?.Status);
        Assert.AreEqual("UnsupportedFileType", document.ProcessingJob?.LastError);
    }

    [TestMethod]
    public async Task OfdInvoiceIsQueuedForAutomaticRecognition()
    {
        var attachment = await AddOfdInvoiceAttachmentAsync(_claim, "invoice.ofd", "ofd-queued");

        var document = await _service.CreateForExpenseAttachmentAsync(_claim.Id, _item.Id, attachment.Id, _submitter);

        Assert.AreEqual(InvoiceDocumentFormat.Ofd, document.DocumentFormat);
        Assert.AreEqual(InvoiceDocumentProcessingStatus.Queued, document.ProcessingStatus);
        Assert.AreEqual(DocumentProcessingJobStatus.Pending, document.ProcessingJob?.Status);
        Assert.IsNull(document.ProcessingJob?.LastError);
    }

    [TestMethod]
    public void IdentityFingerprintIsDeterministicAcrossFormatting()
    {
        var first = InvoiceDocumentService.ComputeIdentityFingerprint(" ab-12 ", "No.００１", "91-abc");
        var second = InvoiceDocumentService.ComputeIdentityFingerprint("AB12", "NO001", "91ABC");
        Assert.AreEqual(first, second);
        Assert.AreEqual(64, first.Length);
    }

    private async Task<Attachment> AddOfdInvoiceAttachmentAsync(ExpenseClaim claim, string fileName, string marker)
    {
        var logicalPath = $"business-attachments/{_submitter.Id}/{Guid.NewGuid():N}-{fileName}";
        var content = CreateOfdContent(marker);
        await using (var stream = new MemoryStream(content))
        {
            await _storage.SaveFromStream(logicalPath, stream, isVault: true);
        }
        var attachment = new Attachment
        {
            StoragePath = logicalPath,
            OriginalFileName = fileName,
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
        return attachment;
    }

    private static byte[] CreateOfdContent(string marker)
    {
        using var stream = new MemoryStream();
        using (var archive = new System.IO.Compression.ZipArchive(stream, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true))
        {
            var manifest = archive.CreateEntry("OFD.xml");
            using (var manifestWriter = new StreamWriter(manifest.Open())) manifestWriter.Write("<OFD/>");
            var page = archive.CreateEntry("Doc_0/Pages/Page_0/Content.xml");
            using var pageWriter = new StreamWriter(page.Open());
            pageWriter.Write($"<Page><TextObject><TextCode>{marker}</TextCode></TextObject></Page>");
        }
        return stream.ToArray();
    }

    private ExpenseClaim NewClaim(string claimNo, string title) => new()
    {
        ClaimNo = claimNo,
        SubmitterId = _submitter.Id,
        SubmitterDisplayName = _submitter.DisplayName,
        CompanyEntityId = _claim.CompanyEntityId,
        Title = title,
        ClaimCurrency = "CNY"
    };

    private static ExpenseItem NewItem(ExpenseClaim claim, int sequence, decimal amount, string description) => new()
    {
        ExpenseClaim = claim,
        Sequence = sequence,
        ExpenseDate = DateTime.UtcNow.Date,
        CategoryCode = "Transport",
        Description = description,
        OriginalAmount = amount,
        OriginalCurrency = "CNY",
        ReimbursableAmount = amount
    };

    private async Task<Attachment> AddInvoiceAttachmentAsync(ExpenseClaim claim, string fileName, string marker)
    {
        var logicalPath = $"business-attachments/{_submitter.Id}/{Guid.NewGuid():N}-{fileName}";
        var content = fileName.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)
            ? System.Text.Encoding.UTF8.GetBytes($"%PDF-1.4 {marker}")
            : System.Text.Encoding.UTF8.GetBytes($"image {marker}");
        await using (var stream = new MemoryStream(content))
        {
            await _storage.SaveFromStream(logicalPath, stream, isVault: true);
        }
        var attachment = new Attachment
        {
            StoragePath = logicalPath,
            OriginalFileName = fileName,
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
        return attachment;
    }
}
