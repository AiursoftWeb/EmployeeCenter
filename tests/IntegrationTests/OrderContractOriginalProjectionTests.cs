using Aiursoft.EmployeeCenter.Authorization;
using Aiursoft.EmployeeCenter.Services.FileStorage;

namespace Aiursoft.EmployeeCenter.Tests.IntegrationTests;

[TestClass]
public class OrderContractOriginalProjectionTests : TestBase
{
    [TestMethod]
    [DataRow("requester", false)]
    [DataRow("manager", false)]
    [DataRow("procurement", false)]
    [DataRow("admin", false)]
    [DataRow("outsider", false)]
    [DataRow("procurement", true)]
    public async Task IndexProjectsExistingOriginalsWithScopedPreviewAndNoBusinessWrites(string role, bool linked)
    {
        var (email, password) = await RegisterAndLoginAsync();
        Guid orderId, attachmentId, rejectedId;
        string path;
        var storage = GetService<StorageService>();
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var actor = await db.Users.SingleAsync(user => user.Email == email);
            var admin = await db.Users.SingleAsync(user => user.Email == "admin@default.com");
            var company = new CompanyEntity { CompanyName = "Original buyer", EntityCode = "ORIGINAL", CanOwnProjects = true };
            var supplier = new Supplier { Code = "ORIGINAL", LegalName = "Original supplier", BankAccount = "PRIVATE-BANK-DETAIL" };
            var order = new PurchaseOrder { OrderNo = "PO-ORIGINAL", Currency = "CNY", TotalAmount = 500m,
                BusinessStatus = PurchaseOrderBusinessStatus.ProcurementReview, BuyerCompanyEntity = company, Supplier = supplier,
                RequestedById = role == "requester" ? actor.Id : admin.Id, RequestedByDisplayName = "Requester" };
            if (role == "manager")
                order.ApprovalTasks.Add(new PurchaseOrderApprovalTask { StepType = PurchaseOrderApprovalStepType.ProjectManager,
                    Status = PurchaseOrderApprovalTaskStatus.Approved, AssigneeUserId = actor.Id, Sequence = 1 });
            if (role == "procurement")
            {
                db.UserClaims.Add(new IdentityUserClaim<string> { UserId = actor.Id, ClaimType = AppPermissions.Type, ClaimValue = AppPermissionNames.CanExecuteProcurement });
                order.ApprovalTasks.Add(new PurchaseOrderApprovalTask { StepType = PurchaseOrderApprovalStepType.Procurement,
                    Status = PurchaseOrderApprovalTaskStatus.Pending, RequiredPermission = AppPermissionNames.CanExecuteProcurement, Sequence = 2 });
            }
            if (linked)
            {
                db.UserClaims.Add(new IdentityUserClaim<string> { UserId = actor.Id, ClaimType = AppPermissions.Type, ClaimValue = AppPermissionNames.CanManagePurchaseContracts });
                order.PurchaseContract = new PurchaseContract { ContractNo = "PC-LINKED", Name = "Formal contract", Currency = "CNY", ContractAmount = 500m,
                    CreatedById = admin.Id, BuyerCompanyEntity = company, Supplier = supplier, Status = PurchaseContractStatus.Active,
                    Project = new Project { Code = "ORIGINAL", Name = "Original project", Currency = "CNY", ManagerId = admin.Id,
                        OwningCompanyEntity = company, Customer = new Customer { Code = "ORIGINAL", LegalName = "Customer",
                        CompanyEntity = new CompanyEntity { CompanyName = "Customer", EntityCode = "ORIGINAL-C", CanBeCustomer = true } } } };
            }
            db.PurchaseOrders.Add(order);
            path = $"business-attachments/{admin.Id}/{Guid.NewGuid():N}.pdf";
            await using var stream = new MemoryStream("%PDF-1.4 signed original"u8.ToArray());
            await storage.SaveFromStream(path, stream, isVault: true);
            var original = new Attachment { OriginalFileName = "signed-original.pdf", StoragePath = path, StorageArea = AttachmentStorageArea.Vault,
                Size = 23, Sha256 = new string('a', 64), UploadedById = admin.Id };
            attachmentId = original.Id;
            db.AttachmentLinks.Add(new AttachmentLink { Attachment = original, OwnerType = AttachmentOwnerType.PurchaseOrder,
                OwnerId = order.Id.ToString(), Category = AttachmentCategory.Contract });
            // Duplicate links to the same file must not duplicate the read projection.
            db.AttachmentLinks.Add(new AttachmentLink { Attachment = original, OwnerType = AttachmentOwnerType.PurchaseOrder,
                OwnerId = order.Id.ToString().ToUpperInvariant(), Category = AttachmentCategory.Contract });
            rejectedId = Guid.Empty;
            foreach (var kind in new[] { "removed", "deleted", "rejected", "general" })
            {
                var attachment = new Attachment { OriginalFileName = kind + ".pdf", StoragePath = path + kind,
                    StorageArea = AttachmentStorageArea.Vault, Size = 1, Sha256 = new string('b', 64),
                    DeletedAt = kind == "deleted" ? DateTime.UtcNow : null,
                    ScanStatus = kind == "rejected" ? AttachmentScanStatus.Rejected : AttachmentScanStatus.Pending };
                if (kind == "rejected") rejectedId = attachment.Id;
                db.AttachmentLinks.Add(new AttachmentLink { Attachment = attachment, OwnerType = AttachmentOwnerType.PurchaseOrder,
                    OwnerId = order.Id.ToString(), Category = kind == "general" ? AttachmentCategory.General : AttachmentCategory.Contract,
                    RemovedAt = kind == "removed" ? DateTime.UtcNow : null });
            }
            await db.SaveChangesAsync(); orderId = order.Id;
        }
        try
        {
            if (role == "admin") await LoginAsAdmin(); else await LoginAsAsync(email, password);
            int contractsBefore, attachmentsBefore, auditsBefore;
            using (var scope = Server!.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
                contractsBefore = await db.PurchaseContracts.CountAsync(); attachmentsBefore = await db.Attachments.CountAsync(); auditsBefore = await db.AuditEntries.CountAsync();
            }
            var page = new AngleSharp.Html.Parser.HtmlParser().ParseDocument(await Http.GetStringAsync("/PurchaseContracts/Index"));
            var rows = page.QuerySelectorAll($"#order-contract-originals .order-contract-original[data-source-order='{orderId}']");
            Assert.AreEqual(role == "outsider" ? 0 : 1, rows.Length);
            if (rows.Length > 0)
            {
                Assert.Contains("signed-original.pdf", rows[0].TextContent);
                Assert.IsNotNull(rows[0].QuerySelector($"a[href='/PurchaseOrders/Details/{orderId}']"));
                Assert.AreEqual(linked, rows[0].TextContent.Contains("PC-LINKED"));
                Assert.AreEqual(!linked, rows[0].TextContent.Contains("no prepayment arrangement"));
                Assert.DoesNotContain("PRIVATE-BANK-DETAIL", rows[0].TextContent);
            }
            var preview = await Http.GetAsync($"/PurchaseOrders/PreviewAttachment/{orderId}?attachmentId={attachmentId}&ownerType=PurchaseOrder");
            Assert.AreEqual(role == "outsider" ? HttpStatusCode.NotFound : HttpStatusCode.OK, preview.StatusCode);
            Assert.AreEqual(HttpStatusCode.NotFound, (await Http.GetAsync($"/PurchaseOrders/PreviewAttachment/{orderId}?attachmentId={rejectedId}&ownerType=PurchaseOrder")).StatusCode);
            using (var scope = Server!.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
                Assert.AreEqual(contractsBefore, await db.PurchaseContracts.CountAsync());
                Assert.AreEqual(attachmentsBefore, await db.Attachments.CountAsync());
                Assert.AreEqual(auditsBefore, await db.AuditEntries.CountAsync());
                Assert.AreEqual(PurchaseOrderBusinessStatus.ProcurementReview, (await db.PurchaseOrders.SingleAsync(order => order.Id == orderId)).BusinessStatus);
            }
        }
        finally { File.Delete(storage.GetFilePhysicalPath(path, isVault: true)); }
    }
}
