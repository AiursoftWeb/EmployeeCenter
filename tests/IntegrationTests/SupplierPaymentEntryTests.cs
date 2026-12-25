using Aiursoft.EmployeeCenter.Authorization;
using Aiursoft.EmployeeCenter.Services.Payments;

namespace Aiursoft.EmployeeCenter.Tests.IntegrationTests;

[TestClass]
public class SupplierPaymentEntryTests : TestBase
{
    [TestMethod]
    public async Task SupplierEntryBindsPayeeAndSuppressesUnsafeRequests()
    {
        var (apEmail, apPassword) = await RegisterAndLoginAsync();
        using (var scope = Server!.Services.CreateScope())
        {
            var roles = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
            var users = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
            var role = new IdentityRole("Supplier payment AP");
            Assert.IsTrue((await roles.CreateAsync(role)).Succeeded);
            foreach (var permission in new[] { AppPermissionNames.CanCreatePayments, AppPermissionNames.CanViewPayables })
                Assert.IsTrue((await roles.AddClaimAsync(role, new Claim(AppPermissions.Type, permission))).Succeeded);
            Assert.IsTrue((await users.AddToRoleAsync((await users.FindByEmailAsync(apEmail))!, role.Name!)).Succeeded);
        }
        await LoginAsAsync(apEmail, apPassword);
        Guid payableId;
        Guid orderId;
        int companyId;
        int supplierId;
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var ap = await db.Users.FirstAsync();
            var buyer = new CompanyEntity { CompanyName = "Entry own company", EntityCode = "ENTRY-OWN", IsActive = true, CanOwnProjects = true };
            var supplier = new Supplier { Code = "ENTRY-SUP", LegalName = "Entry external supplier", BankName = "Entry bank", BankAccountName = "Entry supplier account", BankAccount = "TEST-ONLY-NOT-REAL-5678" };
            var project = new Project { Code = "ENTRY-PROJ", Name = "Entry project", Currency = "CNY", Status = ProjectStatus.Active, OwningCompanyEntity = buyer, ManagerId = ap.Id };
            var cost = new CostObject { Code = "ENTRY-COST", Name = "Entry cost", Currency = "CNY", Project = project, CompanyEntity = buyer, Kind = CostObjectKind.Project };
            var order = new PurchaseOrder { OrderNo = "PO-ENTRY", Currency = "CNY", RequestedById = "other-requester", RequestedByDisplayName = "Other requester", BuyerCompanyEntity = buyer, Supplier = supplier, TotalAmount = 100, BusinessStatus = PurchaseOrderBusinessStatus.Accepted, ApprovalStatus = PurchaseOrderApprovalStatus.Approved };
            db.Add(order);
            await db.SaveChangesAsync();
            var acceptance = new DeliveryAcceptance { AcceptanceNo = "DA-ENTRY", PurchaseOrder = order, Currency = "CNY", Amount = 100, Status = DeliveryAcceptanceStatus.Approved };
            var payable = new Payable { BuyerCompanyEntity = buyer, Supplier = supplier, DeliveryAcceptance = acceptance, Currency = "CNY", OriginalAmount = 100 };
            db.AddRange(payable, new ProjectCost { Project = project, CostObject = cost, SourceType = ProjectCostSourceType.DeliveryAcceptance, SourceId = acceptance.Id.ToString(), SourceLineId = "entry", Currency = "CNY", BaseCurrency = "CNY", Amount = 100, BaseAmount = 100, Status = ProjectCostStatus.Actual });
            await db.SaveChangesAsync();
            payableId = payable.Id; orderId = order.Id; companyId = buyer.Id; supplierId = supplier.Id;
        }
        var url = $"/Payments/CreateForPayable?payableId={payableId}";
        var index = await (await Http.GetAsync("/Payments/Index")).Content.ReadAsStringAsync();
        Assert.Contains("/Payments/CreateForPayable", index);
        Assert.Contains("直接付款（非采购应付）", index);
        var unavailable = await (await Http.GetAsync(url)).Content.ReadAsStringAsync();
        Assert.DoesNotContain("创建供应商付款草稿", unavailable);
        var beforeCounts = await Http.GetFromJsonAsync<System.Text.Json.JsonElement>("/api/approval-counts");
        using (var scope = Server.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var ap = await db.Users.FirstAsync();
            var attachment = new Attachment { StoragePath = "fixture/invoice.pdf", OriginalFileName = "invoice.pdf", Sha256 = new string('A', 64), StorageArea = AttachmentStorageArea.Vault };
            db.AddRange(new SupplierInvoice { PurchaseOrderId = orderId, SupplierId = supplierId, InvoiceNumber = "ENTRY-INV", Currency = "CNY", GrossAmount = 100, RegisteredById = ap.Id, ReviewNote = "Fixture independently reviewed", Attachment = attachment },
                new AttachmentLink { Attachment = attachment, OwnerType = AttachmentOwnerType.PurchaseOrder, OwnerId = orderId.ToString(), Category = AttachmentCategory.Invoice });
            await db.SaveChangesAsync();
            Assert.AreEqual(1, (await scope.ServiceProvider.GetRequiredService<PayablePaymentEntryService>().GetAsync(orderId)).Count(e => e.Eligible));
        }
        var afterCounts = await Http.GetFromJsonAsync<System.Text.Json.JsonElement>("/api/approval-counts");
        Assert.AreEqual(beforeCounts.GetProperty("payments").GetInt32() + 1, afterCounts.GetProperty("payments").GetInt32());
        var pendingIndex = await (await Http.GetAsync("/Payments/Index")).Content.ReadAsStringAsync();
        Assert.AreEqual(1, afterCounts.GetProperty("payments").GetInt32());
        Assert.Contains("待申请供应商付款", pendingIndex);
        Assert.Contains($"data-payable-id=\"{payableId}\"", pendingIndex);
        Assert.Contains("PO-ENTRY", pendingIndex);
        Assert.Contains("DA-ENTRY", pendingIndex);
        Assert.Contains("Entry external supplier", pendingIndex);
        Assert.Contains("CNY 100.00", pendingIndex);
        Assert.Contains($"/Payments/CreateForPayable?payableId={payableId}", pendingIndex);
        Assert.Contains("创建付款申请", pendingIndex);
        Assert.DoesNotContain("TEST-ONLY-NOT-REAL", pendingIndex);
        var filteredPendingIndex = await (await Http.GetAsync("/Payments/Index?keyword=NO-MATCH&businessStatus=Paid&dateFrom=2026-10-13&dateTo=2026-10-12&page=999&pageSize=1")).Content.ReadAsStringAsync();
        Assert.Contains($"data-payable-id=\"{payableId}\"", filteredPendingIndex);
        Assert.Contains("PO-ENTRY", filteredPendingIndex);
        Assert.Contains("DA-ENTRY", filteredPendingIndex);
        Assert.Contains("创建付款申请", filteredPendingIndex);
        var filteredCounts = await Http.GetFromJsonAsync<System.Text.Json.JsonElement>("/api/approval-counts");
        Assert.AreEqual(afterCounts.GetProperty("payments").GetInt32(), filteredCounts.GetProperty("payments").GetInt32());
        var (restrictedEmail, restrictedPassword) = await RegisterAndLoginAsync();
        foreach (var permission in new[] { AppPermissionNames.CanCreatePayments, AppPermissionNames.CanViewPayables })
        {
            using (var scope = Server.Services.CreateScope())
            {
                var users = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
                var restricted = (await users.FindByEmailAsync(restrictedEmail))!;
                foreach (var claim in await users.GetClaimsAsync(restricted))
                    Assert.IsTrue((await users.RemoveClaimAsync(restricted, claim)).Succeeded);
                Assert.IsTrue((await users.AddClaimAsync(restricted, new Claim(AppPermissions.Type, permission))).Succeeded);
            }
            await LoginAsAsync(restrictedEmail, restrictedPassword);
            var restrictedIndex = await (await Http.GetAsync("/Payments/Index")).Content.ReadAsStringAsync();
            Assert.DoesNotContain("待申请供应商付款", restrictedIndex);
            Assert.DoesNotContain("PO-ENTRY", restrictedIndex);
            Assert.DoesNotContain("DA-ENTRY", restrictedIndex);
            Assert.DoesNotContain("Entry external supplier", restrictedIndex);
            Assert.DoesNotContain("/Payments/CreateForPayable", restrictedIndex);
            var restrictedCounts = await Http.GetFromJsonAsync<System.Text.Json.JsonElement>("/api/approval-counts");
            Assert.AreEqual(0, restrictedCounts.GetProperty("payments").GetInt32());
            AssertRedirect(await Http.GetAsync(url), "/Error/Code403", exact: false);
        }
        await LoginAsAsync(apEmail, apPassword);
        var html = await (await Http.GetAsync(url)).Content.ReadAsStringAsync();
        Assert.Contains("创建供应商付款草稿", html);
        Assert.Contains("Entry external supplier", html);
        Assert.Contains("Entry own company", html);
        Assert.Contains("Entry project", html);
        Assert.DoesNotContain("PayeeUserId", html);
        Assert.DoesNotContain("TEST-ONLY-NOT-REAL", html);
        Assert.AreEqual(HttpStatusCode.Found, (await PostForm("/Payments/CreateForPayable", new()
        {
            ["PayableId"] = payableId.ToString(), ["Amount"] = "100", ["PayeeDisplayName"] = "Tampered",
            ["CompanyEntityId"] = "99999", ["PayeeUserId"] = "tampered", ["Currency"] = "USD", ["RecipientBankAccount"] = "tampered"
        }, url)).StatusCode);
        var draftIndex = await (await Http.GetAsync("/Payments/Index")).Content.ReadAsStringAsync();
        Assert.Contains("待处理付款申请", draftIndex);
        Assert.Contains("Entry external supplier", draftIndex);
        Assert.DoesNotContain($"data-payable-id=\"{payableId}\"", draftIndex);
        Assert.DoesNotContain("创建付款申请", draftIndex);
        var draftCounts = await Http.GetFromJsonAsync<System.Text.Json.JsonElement>("/api/approval-counts");
        Assert.AreEqual(0, draftCounts.GetProperty("payments").GetInt32());
        using (var scope = Server.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var payment = await db.Payments.SingleAsync(p => p.SupplierId == supplierId);
            Assert.Contains(payment.PaymentNo, draftIndex);
            Assert.Contains($"/Payments/Details/{payment.Id}", draftIndex);
            Assert.AreEqual("Entry external supplier", payment.PayeeDisplayName);
            Assert.AreEqual(companyId, payment.CompanyEntityId);
            Assert.AreEqual("CNY", payment.Currency);
            Assert.IsNull(payment.PayeeUserId);
            Assert.IsTrue(payment.RecipientBankAccountSnapshot == "TEST-ONLY-NOT-REAL-5678");
            Assert.AreEqual(0, (await scope.ServiceProvider.GetRequiredService<PayablePaymentEntryService>().GetAsync(orderId)).Count(e => e.Eligible));
            var settlement = await db.PaymentSettlements.SingleAsync(s => s.PaymentId == payment.Id);
            settlement.Status = PaymentSettlementStatus.Reserved;
            await db.SaveChangesAsync();
            Assert.AreEqual(0, (await scope.ServiceProvider.GetRequiredService<PayablePaymentEntryService>().GetAsync(orderId)).Count(e => e.Eligible));
        }
        var reservedIndex = await (await Http.GetAsync("/Payments/Index")).Content.ReadAsStringAsync();
        Assert.DoesNotContain($"data-payable-id=\"{payableId}\"", reservedIndex);
        Assert.Contains("Entry external supplier", reservedIndex);
        var reservedCounts = await Http.GetFromJsonAsync<System.Text.Json.JsonElement>("/api/approval-counts");
        Assert.AreEqual(0, reservedCounts.GetProperty("payments").GetInt32());
        using (var scope = Server.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var payment = await db.Payments.SingleAsync(p => p.SupplierId == supplierId);
            payment.BusinessStatus = PaymentBusinessStatus.Approval;
            var payable = await db.Payables.SingleAsync(p => p.Id == payableId);
            payable.Status = PayableStatus.Settled; payable.SettledAmount = 100;
            await db.SaveChangesAsync();
        }
        var submittedIndex = WebUtility.HtmlDecode(await (await Http.GetAsync("/Payments/Index")).Content.ReadAsStringAsync());
        Assert.DoesNotContain("data-payment-id", submittedIndex);
        Assert.Contains("当前无需您处理", submittedIndex);
        var submittedHistory = await (await Http.GetAsync("/Payments/Index?tab=history")).Content.ReadAsStringAsync();
        Assert.Contains("Entry external supplier", submittedHistory);
        Assert.DoesNotContain("待申请供应商付款", submittedHistory);
        Assert.AreEqual(HttpStatusCode.NotFound, (await Http.GetAsync(url)).StatusCode);
        await RegisterAndLoginAsync();
        AssertRedirect(await Http.GetAsync("/Payments/CreateForPayable"), "/Error/Code403", exact: false);
    }
}
