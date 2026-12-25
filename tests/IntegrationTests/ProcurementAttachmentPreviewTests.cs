using Aiursoft.EmployeeCenter.Services.FileStorage;
using SkiaSharp;

namespace Aiursoft.EmployeeCenter.Tests.IntegrationTests;

[TestClass]
public class ProcurementAttachmentPreviewTests : TestBase
{
    [TestMethod]
    public async Task ProcurementPreviewRequiresVerifiedVaultContentAndOwnerAccess()
    {
        var (ownerEmail, ownerPassword) = await RegisterAndLoginAsync();
        var (outsiderEmail, outsiderPassword) = await RegisterAndLoginAsync();
        using var bitmap = new SKBitmap(2, 2);
        bitmap.Erase(SKColors.White);
        using var png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        using var jpeg = bitmap.Encode(SKEncodedImageFormat.Jpeg, 100);
        var cases = new (string Name, byte[] Bytes, string? MediaType, AttachmentScanStatus Scan, AttachmentStorageArea Area, bool Removed)[]
        {
            ("scan.PNG", png.ToArray(), "image/png", AttachmentScanStatus.NotScanned, AttachmentStorageArea.Vault, false),
            ("photo.jpeg", jpeg.ToArray(), "image/jpeg", AttachmentScanStatus.Clean, AttachmentStorageArea.Vault, false),
            ("mismatch.jpg", png.ToArray(), null, AttachmentScanStatus.Pending, AttachmentStorageArea.Vault, false),
            ("invalid.png", "not an image"u8.ToArray(), null, AttachmentScanStatus.Pending, AttachmentStorageArea.Vault, false),
            ("truncated.pdf", "%PDF"u8.ToArray(), null, AttachmentScanStatus.Pending, AttachmentStorageArea.Vault, false),
            ("rejected.jpg", jpeg.ToArray(), null, AttachmentScanStatus.Rejected, AttachmentStorageArea.Vault, false),
            ("removed.jpg", jpeg.ToArray(), null, AttachmentScanStatus.Clean, AttachmentStorageArea.Vault, true),
            ("workspace.jpg", jpeg.ToArray(), null, AttachmentScanStatus.Clean, AttachmentStorageArea.Workspace, false)
        };
        var storage = GetService<StorageService>();
        var savedFiles = new List<string>();
        var urls = new List<(string Url, string? MediaType)>();
        string wrongAcceptanceOrderUrl;
        try
        {
            using (var scope = Server!.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
                var owner = await db.Users.SingleAsync(user => user.Email == ownerEmail);
                var company = new CompanyEntity { EntityCode = "PREVIEW-BUYER", CompanyName = "Preview buyer" };
                var supplier = new Supplier { Code = "PREVIEW-SUP", LegalName = "Preview supplier" };
                var project = new Project
                {
                    Code = "PREVIEW-PROJECT", Name = "Preview project", Currency = "CNY", ManagerId = owner.Id,
                    OwningCompanyEntity = company,
                    Customer = new Customer { Code = "PREVIEW-CUSTOMER", LegalName = "Preview customer",
                        CompanyEntity = new CompanyEntity { EntityCode = "PREVIEW-CUST", CompanyName = "Preview customer", CanBeCustomer = true } }
                };
                var contract = new PurchaseContract { ContractNo = "PC-PREVIEW", Name = "Preview contract", CreatedById = owner.Id,
                    Project = project, BuyerCompanyEntity = company, Supplier = supplier, Currency = "CNY" };
                var order = new PurchaseOrder { OrderNo = "PO-PREVIEW", RequestedById = owner.Id, RequestedByDisplayName = owner.DisplayName,
                    BuyerCompanyEntity = company, Supplier = supplier, Currency = "CNY" };
                var acceptance = new DeliveryAcceptance { AcceptanceNo = "DA-PREVIEW", Currency = "CNY", PurchaseOrder = order };
                db.AddRange(contract, order, acceptance);
                foreach (var item in cases)
                {
                    var vault = item.Area == AttachmentStorageArea.Vault;
                    var storagePath = $"business-attachments/{owner.Id}/{Guid.NewGuid():N}";
                    using var content = new MemoryStream(item.Bytes);
                    var saved = await storage.SaveFromStream(storagePath, content, isVault: vault);
                    savedFiles.Add(storage.GetFilePhysicalPath(saved, isVault: vault));
                    var attachment = new Attachment { StoragePath = saved, OriginalFileName = item.Name,
                        StorageArea = item.Area, ScanStatus = item.Scan, Size = item.Bytes.Length, Sha256 = new string('a', 64) };
                    foreach (var (ownerType, ownerId, endpoint, ownerQuery) in new[]
                    {
                        (AttachmentOwnerType.PurchaseContract, contract.Id, $"/PurchaseContracts/PreviewAttachment/{contract.Id}", ""),
                        (AttachmentOwnerType.PurchaseOrder, order.Id, $"/PurchaseOrders/PreviewAttachment/{order.Id}", "&ownerType=PurchaseOrder"),
                        (AttachmentOwnerType.DeliveryAcceptance, acceptance.Id, $"/PurchaseOrders/PreviewAttachment/{order.Id}", $"&ownerType=DeliveryAcceptance&acceptanceId={acceptance.Id}")
                    })
                    {
                        db.AttachmentLinks.Add(new AttachmentLink { Attachment = attachment, OwnerType = ownerType,
                            OwnerId = ownerId.ToString(), Category = AttachmentCategory.General, RemovedAt = item.Removed ? DateTime.UtcNow : null });
                        urls.Add(($"{endpoint}?attachmentId={attachment.Id}{ownerQuery}", item.MediaType));
                    }
                }
                var validImageId = db.ChangeTracker.Entries<Attachment>().First(item => item.Entity.OriginalFileName == "scan.PNG").Entity.Id;
                wrongAcceptanceOrderUrl = $"/PurchaseOrders/PreviewAttachment/{Guid.NewGuid()}?attachmentId={validImageId}&ownerType=DeliveryAcceptance&acceptanceId={acceptance.Id}";
                await db.SaveChangesAsync();
            }

            await LoginAsAsync(ownerEmail, ownerPassword);
            foreach (var (url, mediaType) in urls)
            {
                using var response = await Http.GetAsync(url);
                Assert.AreEqual(mediaType is null ? HttpStatusCode.NotFound : HttpStatusCode.OK, response.StatusCode, url);
                if (mediaType is null) continue;
                Assert.AreEqual(mediaType, response.Content.Headers.ContentType?.MediaType);
                Assert.AreEqual("inline", response.Content.Headers.ContentDisposition?.DispositionType);
                Assert.IsTrue(response.Headers.CacheControl is { Private: true, NoStore: true });
                Assert.AreEqual("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
            }
            using var unrelatedOrder = await Http.GetAsync(wrongAcceptanceOrderUrl);
            Assert.AreEqual(HttpStatusCode.NotFound, unrelatedOrder.StatusCode);

            await LoginAsAsync(outsiderEmail, outsiderPassword);
            foreach (var (url, _) in urls.Where(item => item.MediaType == "image/png"))
            {
                using var response = await Http.GetAsync(url);
                Assert.AreEqual(HttpStatusCode.NotFound, response.StatusCode, url);
            }
        }
        finally
        {
            foreach (var file in savedFiles) File.Delete(file);
        }
    }
}
