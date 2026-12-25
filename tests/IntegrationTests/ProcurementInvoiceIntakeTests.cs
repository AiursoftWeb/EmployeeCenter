using System.Net;
using Aiursoft.EmployeeCenter.Authorization;
using Aiursoft.EmployeeCenter.Services.FileStorage;
using System.Text.Json;

namespace Aiursoft.EmployeeCenter.Tests.IntegrationTests;

[TestClass]
public class ProcurementInvoiceIntakeTests : TestBase
{
    [TestMethod]
    public async Task ProcurementCanLinkGenuineInvoiceAfterAcceptanceWithoutRegisteringItAsAp()
    {
        const string password = "Test-Password-123";
        var procurementEmail = $"invoice-procurement-{Guid.NewGuid():N}@aiursoft.com";
        Guid orderId;
        string procurementId;
        using (var scope = Server!.Services.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
            var procurement = new User { UserName = procurementEmail, Email = procurementEmail, DisplayName = "Procurement",
                AvatarRelativePath = User.DefaultAvatarPath };
            Assert.IsTrue((await users.CreateAsync(procurement, password)).Succeeded);
            procurementId = procurement.Id;
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            db.UserClaims.Add(new IdentityUserClaim<string> { UserId = procurement.Id, ClaimType = AppPermissions.Type,
                ClaimValue = AppPermissionNames.CanExecuteProcurement });
            var order = new PurchaseOrder { OrderNo = $"PO-INVOICE-{Guid.NewGuid():N}"[..28],
                BuyerCompanyEntity = new CompanyEntity { CompanyName = "Invoice buyer", EntityCode = $"INVOICE-{Guid.NewGuid():N}", CanOwnProjects = true },
                Supplier = new Supplier { Code = $"SUP-{Guid.NewGuid():N}"[..20], LegalName = "Invoice supplier", IsActive = true },
                RequestedById = "another-requester", RequestedByDisplayName = "Other", Currency = "CNY", TotalAmount = 141m,
                BusinessStatus = PurchaseOrderBusinessStatus.Accepted, ApprovalStatus = PurchaseOrderApprovalStatus.Approved };
            db.PurchaseOrders.Add(order);
            await db.SaveChangesAsync();
            orderId = order.Id;
        }
        await LoginAsAsync(procurementEmail, password);
        var preparationUrl = $"/ProcurementInvoicePreparation/Index?orderId={orderId}";
        var preparationPage = await Http.GetAsync(preparationUrl);
        Assert.AreEqual(HttpStatusCode.OK, preparationPage.StatusCode);
        Assert.Contains("上传并关联发票原件", await preparationPage.Content.ReadAsStringAsync());
        var storage = GetService<StorageService>();
        var uploadUrl = storage.GetProcurementEvidenceUploadUrl($"business-attachments/{procurementId}",
            maxSizeInMb: 20, subjectUserId: procurementId);
        using var uploadBody = new MultipartFormDataContent();
        uploadBody.Add(new StringContent("%PDF-1.4 test invoice original"), "file", "invoice.pdf");
        var uploadResponse = await Http.PostAsync(uploadUrl, uploadBody);
        Assert.AreEqual(HttpStatusCode.OK, uploadResponse.StatusCode);
        using var json = JsonDocument.Parse(await uploadResponse.Content.ReadAsStringAsync());
        var path = json.RootElement.GetProperty("Path").GetString()!;
        var link = await PostForm("/ProcurementInvoicePreparation/LinkInvoiceFile", new Dictionary<string, string>
        { ["orderId"] = orderId.ToString(), ["storagePath"] = path }, preparationUrl);
        Assert.AreEqual(HttpStatusCode.Found, link.StatusCode);
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            Assert.AreEqual(1, await db.AttachmentLinks.CountAsync(item => item.OwnerType == AttachmentOwnerType.PurchaseOrder &&
                item.OwnerId == orderId.ToString() && item.Category == AttachmentCategory.Invoice));
            Assert.AreEqual(0, await db.SupplierInvoices.CountAsync(item => item.PurchaseOrderId == orderId));
        }
        Guid invoiceAttachmentId;
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            invoiceAttachmentId = await db.AttachmentLinks.Where(item => item.OwnerType == AttachmentOwnerType.PurchaseOrder &&
                item.OwnerId == orderId.ToString() && item.Category == AttachmentCategory.Invoice).Select(item => item.AttachmentId).SingleAsync();
        }
        var missingReason = await PostForm("/ProcurementInvoicePreparation/WithdrawMistakenInvoice", new Dictionary<string, string>
        { ["orderId"] = orderId.ToString(), ["attachmentId"] = invoiceAttachmentId.ToString() }, preparationUrl);
        Assert.AreEqual(HttpStatusCode.BadRequest, missingReason.StatusCode);
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            Assert.AreEqual(1, await db.AttachmentLinks.CountAsync(item => item.OwnerType == AttachmentOwnerType.PurchaseOrder &&
                item.OwnerId == orderId.ToString() && item.Category == AttachmentCategory.Invoice && item.RemovedAt == null));
        }
        var repeat = await PostForm("/ProcurementInvoicePreparation/LinkInvoiceFile", new Dictionary<string, string>
        { ["orderId"] = orderId.ToString(), ["storagePath"] = path }, preparationUrl);
        Assert.AreEqual(HttpStatusCode.Found, repeat.StatusCode);
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            Assert.AreEqual(1, await db.AttachmentLinks.CountAsync(item => item.OwnerType == AttachmentOwnerType.PurchaseOrder &&
                item.OwnerId == orderId.ToString() && item.Category == AttachmentCategory.Invoice));
        }
        var withdraw = await PostForm("/ProcurementInvoicePreparation/WithdrawMistakenInvoice", new Dictionary<string, string>
        {
            ["orderId"] = orderId.ToString(), ["attachmentId"] = invoiceAttachmentId.ToString(),
            ["reason"] = "Wrong purchase order invoice; original retained for audit"
        }, preparationUrl);
        Assert.AreEqual(HttpStatusCode.Found, withdraw.StatusCode);
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var removedLink = await db.AttachmentLinks.SingleAsync(item => item.AttachmentId == invoiceAttachmentId);
            Assert.IsNotNull(removedLink.RemovedAt);
            Assert.IsNotNull(await db.Attachments.SingleOrDefaultAsync(item => item.Id == invoiceAttachmentId));
            Assert.AreEqual(0, await db.SupplierInvoices.CountAsync(item => item.PurchaseOrderId == orderId));
            Assert.IsTrue(await db.AuditEntries.AnyAsync(item => item.Action == "MistakenInvoiceEvidenceWithdrawn"));
        }
        var afterWithdraw = await Http.GetAsync(preparationUrl);
        var html = await afterWithdraw.Content.ReadAsStringAsync();
        Assert.Contains("已从本订单删除关联", html);
        Assert.Contains("invoice.pdf", html);
    }
}
