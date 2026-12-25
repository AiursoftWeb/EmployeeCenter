using System.Security.Cryptography;
using Aiursoft.EmployeeCenter.Services.Auditing;
using Aiursoft.EmployeeCenter.Services.FileStorage;
using Aiursoft.EmployeeCenter.Services.Procurement;
using Aiursoft.EmployeeCenter.Sqlite;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Caching.Memory;

namespace Aiursoft.EmployeeCenter.Tests;

[TestClass]
public class ProcurementInvoicePreparationTests
{
    [TestMethod]
    public async Task PreparesMultipleInvoicesWithoutRegisteringAndRejectsDuplicatesAndOverage()
    {
        await using var connection = new SqliteConnection("DataSource=:memory:");
        await connection.OpenAsync();
        await using var db = new SqliteContext(new DbContextOptionsBuilder<SqliteContext>().UseSqlite(connection).Options);
        await db.Database.EnsureCreatedAsync();
        var user = new User { Id = "preparer", UserName = "preparer", DisplayName = "Preparer", AvatarRelativePath = User.DefaultAvatarPath };
        var supplier = new Supplier { Code = "PREP-SUPPLIER", LegalName = "Supplier", IsActive = true };
        var order = new PurchaseOrder
        {
            OrderNo = "PO-PREP", Supplier = supplier, Currency = "CNY", TotalAmount = 100,
            BusinessStatus = PurchaseOrderBusinessStatus.Approved, RequestedById = user.Id,
            RequestedByDisplayName = user.DisplayName,
            BuyerCompanyEntity = new CompanyEntity { CompanyName = "Buyer", EntityCode = "PREP-BUYER", IsActive = true, CanOwnProjects = true }
        };
        db.AddRange(user, order);
        await db.SaveChangesAsync();
        var root = Path.Combine(Directory.GetCurrentDirectory(), "tests", ".invoice-prep-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Storage:Path"] = root }).Build();
            var storage = new StorageService(new FeatureFoldersProvider(new StorageRootPathProvider(config)),
                new FileLockProvider(new MemoryCache(new MemoryCacheOptions())), new EphemeralDataProtectionProvider(), config);
            var service = new ProcurementInvoicePreparationService(db, storage, new AuditService(db));
            async Task<Attachment> AddEvidence(string name)
            {
                var bytes = System.Text.Encoding.UTF8.GetBytes("%PDF-1.4 " + name);
                var logical = $"business-attachments/{user.Id}/{name}.pdf";
                var physical = storage.GetFilePhysicalPath(logical, isVault: true);
                Directory.CreateDirectory(Path.GetDirectoryName(physical)!);
                await File.WriteAllBytesAsync(physical, bytes);
                var attachment = new Attachment
                {
                    StoragePath = logical, OriginalFileName = name + ".pdf", Size = bytes.Length,
                    Sha256 = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(), UploadedById = user.Id
                };
                db.Attachments.Add(attachment);
                db.AttachmentLinks.Add(new AttachmentLink
                {
                    Attachment = attachment, OwnerType = AttachmentOwnerType.PurchaseOrder, OwnerId = order.Id.ToString(),
                    Category = AttachmentCategory.Invoice, CreatedById = user.Id, CreatedByDisplayName = user.DisplayName
                });
                await db.SaveChangesAsync();
                return attachment;
            }
            var first = await AddEvidence("invoice-a");
            var second = await AddEvidence("invoice-b");
            var third = await AddEvidence("invoice-c");
            var copy = await AddEvidence("invoice-copy");
            copy.Sha256 = first.Sha256;
            copy.Size = first.Size;
            await db.SaveChangesAsync();
            var unlinked = new Attachment { StoragePath = "missing", OriginalFileName = "missing.pdf", Size = 1,
                Sha256 = "missing", UploadedById = user.Id };
            db.Attachments.Add(unlinked);
            await db.SaveChangesAsync();
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => service.PrepareAsync(order.Id, unlinked.Id, "A", DateTime.UtcNow.Date, 10, user));
            var prepared = await service.PrepareAsync(order.Id, first.Id, " A ", DateTime.UtcNow.Date, 60, user);
            Assert.AreEqual(supplier.Id, prepared.SupplierId);
            Assert.AreEqual("A", prepared.InvoiceNumber);
            Assert.AreEqual(0, await db.SupplierInvoices.CountAsync());
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => service.PrepareAsync(order.Id, copy.Id, "COPY", DateTime.UtcNow.Date, 10, user));
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => service.PrepareAsync(order.Id, first.Id, "B", DateTime.UtcNow.Date, 20, user));
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => service.PrepareAsync(order.Id, second.Id, " a ", DateTime.UtcNow.Date, 20, user));
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => service.PrepareAsync(order.Id, second.Id, "B", DateTime.UtcNow.Date, 41, user));
            await service.PrepareAsync(order.Id, second.Id, "B", DateTime.UtcNow.Date, 40, user);
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => service.PrepareAsync(order.Id, third.Id, "C", DateTime.UtcNow.Date, 1, user));
            Assert.AreEqual(2, await db.SupplierInvoicePreparations.CountAsync());
            Assert.IsTrue(await db.AuditEntries.AnyAsync(a => a.TargetType == "SupplierInvoicePreparation" && a.TargetId == prepared.Id.ToString()));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); }
    }
}
