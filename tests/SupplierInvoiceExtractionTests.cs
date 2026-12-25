using System.Security.Cryptography;
using Aiursoft.EmployeeCenter.Entities;
using Aiursoft.EmployeeCenter.Services.Auditing;
using Aiursoft.EmployeeCenter.Services.FileStorage;
using Aiursoft.EmployeeCenter.Services.Procurement;
using Aiursoft.EmployeeCenter.Sqlite;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Caching.Memory;

namespace Aiursoft.EmployeeCenter.Tests;

[TestClass]
public class SupplierInvoiceExtractionTests
{
    [TestMethod]
    public void PdfTextMissingSellerIsPersistableNeedsReviewNotComplete()
    {
        const string text = "Invoice Number: INV-123\nIssue Date: 2026-01-05\nGross Amount: 60.00\nCurrency: CNY\n";
        var result = new SupplierInvoiceExtraction { PurchaseOrderId = Guid.NewGuid(), AttachmentId = Guid.NewGuid(),
            SourceSha256 = new string('a', 64), TriggeredById = "tester" };
        Assert.ThrowsExactly<InvalidOperationException>(() => SupplierInvoicePdfExtractor.ParseText(text));
        SupplierInvoiceExtractionService.ReadCandidateText(result, text);
        Assert.AreEqual(SupplierInvoiceExtractionStatus.NeedsReview, result.Status);
        Assert.AreEqual("INV-123", result.InvoiceNumber);
        Assert.AreEqual(60m, result.GrossAmount);
        Assert.IsNull(result.Seller);
        StringAssert.Contains(result.Error!, "seller");
    }

    [TestMethod]
    public async Task LinkingImagePersistsNeedsOcrAndRepairIsIdempotent()
    {
        await using var connection = new SqliteConnection("DataSource=:memory:");
        await connection.OpenAsync();
        await using var db = new SqliteContext(new DbContextOptionsBuilder<SqliteContext>().UseSqlite(connection).Options);
        await db.Database.EnsureCreatedAsync();
        var actor = new User { Id = "extractor", UserName = "extractor", DisplayName = "Extractor", AvatarRelativePath = User.DefaultAvatarPath };
        var supplier = new Supplier { Code = "OCR-SUP", LegalName = "Actual seller", IsActive = true };
        var order = new PurchaseOrder { OrderNo = "OCR-PO", Supplier = supplier, Currency = "CNY", TotalAmount = 100,
            BusinessStatus = PurchaseOrderBusinessStatus.Approved, RequestedById = actor.Id,
            RequestedByDisplayName = actor.DisplayName, BuyerCompanyEntity = new CompanyEntity
            { CompanyName = "Buyer", EntityCode = "OCR-BUY", IsActive = true, CanOwnProjects = true } };
        db.AddRange(actor, order);
        await db.SaveChangesAsync();
        var root = Path.Combine(Directory.GetCurrentDirectory(), "tests", ".invoice-extraction-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Storage:Path"] = root }).Build();
            var storage = new StorageService(new FeatureFoldersProvider(new StorageRootPathProvider(config)),
                new FileLockProvider(new MemoryCache(new MemoryCacheOptions())), new EphemeralDataProtectionProvider(), config);
            var bytes = new byte[] { 0x89, 0x50, 0x4e, 0x47, 1, 2, 3 };
            var logical = "business-attachments/extractor/ocr.png";
            var path = storage.GetFilePhysicalPath(logical, isVault: true);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllBytesAsync(path, bytes);
            var attachment = new Attachment { StoragePath = logical, OriginalFileName = "ocr.png", Size = bytes.Length,
                Sha256 = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(), UploadedById = actor.Id };
            db.Attachments.Add(attachment);
            db.AttachmentLinks.Add(new AttachmentLink { Attachment = attachment, OwnerType = AttachmentOwnerType.PurchaseOrder,
                OwnerId = order.Id.ToString().ToUpperInvariant(), Category = AttachmentCategory.Invoice,
                CreatedById = actor.Id, CreatedByDisplayName = actor.DisplayName });
            await db.SaveChangesAsync();
            var service = new SupplierInvoiceExtractionService(db, storage, new AuditService(db));
            var first = await service.ExtractLinkedAsync(order.Id, attachment.Id, actor);
            Assert.IsNotNull(first);
            Assert.AreEqual(SupplierInvoiceExtractionStatus.NeedsOcr, first.Status);
            Assert.IsNull(first.InvoiceNumber);
            Assert.IsNull(first.Seller);
            Assert.AreEqual(first.Id, (await service.ExtractLinkedAsync(order.Id, attachment.Id, actor))?.Id);
            Assert.AreEqual(0, await service.RepairOrderAsync(order.Id, actor));
            Assert.AreEqual(1, await db.SupplierInvoiceExtractions.CountAsync());
            Assert.AreEqual(1, first.Attempts);
            Assert.IsTrue(await db.AuditEntries.AnyAsync(e => e.TargetType == "SupplierInvoiceExtraction"));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); }
    }
}
