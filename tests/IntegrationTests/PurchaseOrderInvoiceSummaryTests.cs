using Aiursoft.EmployeeCenter.Authorization;
using Aiursoft.EmployeeCenter.Services.FileStorage;
using System.Security.Cryptography;

namespace Aiursoft.EmployeeCenter.Tests.IntegrationTests;

[TestClass]
public class PurchaseOrderInvoiceSummaryTests : TestBase
{
    [TestMethod]
    [DataRow(PurchaseOrderBusinessStatus.ProcurementReview, "procurement", "none", false, false)]
    [DataRow(PurchaseOrderBusinessStatus.FinanceReview, "ap", "valid", false, false)]
    [DataRow(PurchaseOrderBusinessStatus.Accepted, "procurement", "none", true, false)]
    [DataRow(PurchaseOrderBusinessStatus.Accepted, "ap", "none", false, false)]
    [DataRow(PurchaseOrderBusinessStatus.Accepted, "ap", "valid", false, true)]
    [DataRow(PurchaseOrderBusinessStatus.Accepted, "ap", "self", false, false)]
    [DataRow(PurchaseOrderBusinessStatus.Accepted, "ap", "missing", false, false)]
    [DataRow(PurchaseOrderBusinessStatus.Accepted, "ap", "rejected", false, false)]
    [DataRow(PurchaseOrderBusinessStatus.Accepted, "ap", "removed", false, false)]
    [DataRow(PurchaseOrderBusinessStatus.Accepted, "ap", "simulation", false, false)]
    [DataRow(PurchaseOrderBusinessStatus.Accepted, "ap", "prepared-simulation", false, false)]
    [DataRow(PurchaseOrderBusinessStatus.Accepted, "ap", "digest", false, false)]
    [DataRow(PurchaseOrderBusinessStatus.Accepted, "ap", "deleted", false, false)]
    [DataRow(PurchaseOrderBusinessStatus.Accepted, "ap", "partial-prepared", false, true)]
    [DataRow(PurchaseOrderBusinessStatus.Accepted, "procurement", "partial", true, false)]
    [DataRow(PurchaseOrderBusinessStatus.Accepted, "ap", "complete", false, false)]
    public async Task InvoiceSectionReflectsPhaseRoleAndRealEvidence(PurchaseOrderBusinessStatus status,
        string role, string evidence, bool prepareLink, bool reviewLink)
    {
        var (email, password) = await RegisterAndLoginAsync();
        Guid orderId;
        var paths = new List<string>();
        var storage = GetService<StorageService>();
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var actor = await db.Users.SingleAsync(user => user.Email == email);
            var admin = await db.Users.SingleAsync(user => user.Email == "admin@default.com");
            db.UserClaims.Add(new IdentityUserClaim<string> { UserId = actor.Id, ClaimType = AppPermissions.Type,
                ClaimValue = role == "procurement" ? AppPermissionNames.CanExecuteProcurement : AppPermissionNames.CanRegisterSupplierInvoices });
            var order = new PurchaseOrder { OrderNo = "INVOICE-SUMMARY", Currency = "CNY", TotalAmount = 100m,
                BusinessStatus = status, RequestedById = admin.Id, RequestedByDisplayName = admin.DisplayName,
                BuyerCompanyEntity = new CompanyEntity { CompanyName = "Summary buyer", EntityCode = "SUMMARY", CanOwnProjects = true },
                Supplier = new Supplier { Code = "SUMMARY", LegalName = "Summary supplier" } };
            order.ApprovalTasks.Add(new PurchaseOrderApprovalTask { StepType = PurchaseOrderApprovalStepType.Procurement,
                Status = PurchaseOrderApprovalTaskStatus.Approved, Sequence = 1, ActedById = actor.Id });
            db.PurchaseOrders.Add(order);
            await db.SaveChangesAsync();
            orderId = order.Id;
            if (evidence != "none")
            {
                var path = $"business-attachments/{actor.Id}/{Guid.NewGuid():N}.pdf";
                paths.Add(path);
                var bytes = "%PDF-1.4 invoice"u8.ToArray();
                await using var stream = new MemoryStream(bytes);
                await storage.SaveFromStream(path, stream, isVault: true);
                var attachment = new Attachment { OriginalFileName = "invoice.pdf", StoragePath = path,
                    StorageArea = AttachmentStorageArea.Vault, Size = bytes.Length, Sha256 = Convert.ToHexString(SHA256.HashData(bytes)),
                    DeletedAt = evidence == "deleted" ? DateTime.UtcNow : null,
                    ScanStatus = evidence == "rejected" ? AttachmentScanStatus.Rejected : AttachmentScanStatus.Pending };
                db.AttachmentLinks.Add(new AttachmentLink { Attachment = attachment, OwnerType = AttachmentOwnerType.PurchaseOrder,
                    OwnerId = order.Id.ToString(), Category = AttachmentCategory.Invoice,
                    RemovedAt = evidence == "removed" ? DateTime.UtcNow : null });
                if (evidence is "partial" or "complete" or "simulation")
                    db.SupplierInvoices.Add(new SupplierInvoice { PurchaseOrderId = order.Id, SupplierId = order.SupplierId,
                        Currency = "CNY", InvoiceNumber = "REGISTERED", IssueDate = DateTime.UtcNow.Date,
                        GrossAmount = evidence == "partial" ? 40m : 100m, Attachment = attachment,
                        RegisteredById = actor.Id, ReviewNote = "Independent review", IsUatSimulation = evidence == "simulation" });
                else
                    db.SupplierInvoicePreparations.Add(new SupplierInvoicePreparation { PurchaseOrderId = order.Id,
                        SupplierId = order.SupplierId, Currency = "CNY", InvoiceNumber = "PREPARED", IssueDate = DateTime.UtcNow.Date,
                        GrossAmount = 60m, Attachment = attachment, PreparedById = evidence == "self" ? actor.Id : admin.Id, IsUatSimulation = evidence == "prepared-simulation" });
                if (evidence == "partial-prepared")
                {
                    var registeredAttachment = new Attachment { OriginalFileName = "registered.pdf", StoragePath = path + ".registered.pdf",
                        StorageArea = AttachmentStorageArea.Vault, Size = bytes.Length, Sha256 = attachment.Sha256 };
                    db.AttachmentLinks.Add(new AttachmentLink { Attachment = registeredAttachment, OwnerType = AttachmentOwnerType.PurchaseOrder,
                        OwnerId = order.Id.ToString(), Category = AttachmentCategory.Invoice });
                    db.SupplierInvoices.Add(new SupplierInvoice { PurchaseOrderId = order.Id, SupplierId = order.SupplierId,
                        Currency = "CNY", InvoiceNumber = "PARTIAL", IssueDate = DateTime.UtcNow.Date,
                        GrossAmount = 40m, Attachment = registeredAttachment, RegisteredById = actor.Id, ReviewNote = "Independent partial registration" });
                }
                await db.SaveChangesAsync();
                if (evidence == "digest") await File.WriteAllTextAsync(storage.GetFilePhysicalPath(path, isVault: true), "changed content");
                if (evidence == "missing") File.Delete(storage.GetFilePhysicalPath(path, isVault: true));
            }
        }
        try
        {
            await LoginAsAsync(email, password);
            var html = await Http.GetStringAsync($"/PurchaseOrders/Details/{orderId}");
            Assert.DoesNotContain("Purchase contracts and delivery receipts do not count", html);
            var page = new AngleSharp.Html.Parser.HtmlParser().ParseDocument(html);
            var section = page.QuerySelector("#purchase-order-supplier-invoices");
            if (status is PurchaseOrderBusinessStatus.ProcurementReview or PurchaseOrderBusinessStatus.FinanceReview)
            {
                Assert.IsNull(section);
                Assert.IsNull(page.QuerySelector($"a[href*=SupplierInvoices][href*=\"{orderId}\"]"));
                return;
            }
            Assert.IsNotNull(section);
            Assert.AreEqual(prepareLink, section.QuerySelector("a[href*=ProcurementInvoicePreparation]") != null);
            Assert.AreEqual(reviewLink, section.QuerySelector("a[href*=SupplierInvoices]") != null);
            var coverage = decimal.Parse(section.QuerySelector("[data-registered-coverage]")!.GetAttribute("data-registered-coverage")!, System.Globalization.CultureInfo.InvariantCulture);
            Assert.AreEqual(evidence == "complete" ? 100m : evidence is "partial" or "partial-prepared" ? 40m : 0m, coverage);
            Assert.IsNotNull(section.QuerySelector(".small.text-muted"));
            Assert.DoesNotContain("Payment unavailable", html);
            if (evidence == "complete")
            {
                Assert.Contains("Registered invoice coverage is complete", section.TextContent);
                Assert.DoesNotContain("awaiting independent AP", section.TextContent);
                Assert.DoesNotContain("Procurement prepares", section.TextContent);
            }
        }
        finally
        {
            foreach (var path in paths) File.Delete(storage.GetFilePhysicalPath(path, isVault: true));
        }
    }
    [TestMethod]
    public async Task PaymentBlockReasonIsLocalAndOnlyVisibleToPaymentRole()
    {
        var (email, password) = await RegisterAndLoginAsync();
        Guid orderId;
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var actor = await db.Users.SingleAsync(user => user.Email == email);
            var admin = await db.Users.SingleAsync(user => user.Email == "admin@default.com");
            var company = new CompanyEntity { CompanyName = "Payment buyer", EntityCode = "PAY-SUMMARY", IsActive = true, CanOwnProjects = true };
            var supplier = new Supplier { Code = "PAY-SUMMARY", LegalName = "Payment supplier", IsActive = true };
            var order = new PurchaseOrder { OrderNo = "PAY-SUMMARY", Currency = "CNY", TotalAmount = 100m,
                BusinessStatus = PurchaseOrderBusinessStatus.Accepted, RequestedById = admin.Id,
                RequestedByDisplayName = admin.DisplayName, BuyerCompanyEntity = company, Supplier = supplier };
            order.ApprovalTasks.Add(new PurchaseOrderApprovalTask { StepType = PurchaseOrderApprovalStepType.Procurement,
                Status = PurchaseOrderApprovalTaskStatus.Approved, Sequence = 1, ActedById = actor.Id });
            var acceptance = new DeliveryAcceptance { AcceptanceNo = "PAY-SUMMARY", PurchaseOrder = order,
                Status = DeliveryAcceptanceStatus.Approved, Currency = "CNY", Amount = 100m };
            db.PurchaseOrders.Add(order);
            await db.SaveChangesAsync();
            db.Payables.Add(new Payable { DeliveryAcceptance = acceptance, BuyerCompanyEntity = company, Supplier = supplier,
                Currency = "CNY", OriginalAmount = 100m });
            db.UserClaims.Add(new IdentityUserClaim<string> { UserId = actor.Id, ClaimType = AppPermissions.Type, ClaimValue = AppPermissionNames.CanExecuteProcurement });
            await db.SaveChangesAsync(); orderId = order.Id;
        }
        await LoginAsAsync(email, password);
        var before = await Http.GetStringAsync($"/PurchaseOrders/Details/{orderId}");
        Assert.DoesNotContain("data-payment-blocked", before);
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var actor = await db.Users.SingleAsync(user => user.Email == email);
            foreach (var permission in new[] { AppPermissionNames.CanCreatePayments, AppPermissionNames.CanViewPayables })
                db.UserClaims.Add(new IdentityUserClaim<string> { UserId = actor.Id, ClaimType = AppPermissions.Type, ClaimValue = permission });
            await db.SaveChangesAsync();
        }
        await LoginAsAsync(email, password);
        var page = new AngleSharp.Html.Parser.HtmlParser().ParseDocument(await Http.GetStringAsync($"/PurchaseOrders/Details/{orderId}"));
        var entry = page.QuerySelector("#purchase-order-payment-continuation");
        Assert.IsNotNull(entry);
        Assert.Contains("供应商收款银行资料不完整", entry.TextContent);
        Assert.Contains("authorised procurement supplier administrators", entry.TextContent);
        Assert.IsNull(entry.QuerySelector("a.btn-primary"));
        Assert.IsNotNull(entry.QuerySelector("a[href*=CreateForPayable]"));
    }

}
