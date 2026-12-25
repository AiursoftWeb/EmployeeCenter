using System.Net;
using Aiursoft.EmployeeCenter.Authorization;

namespace Aiursoft.EmployeeCenter.Tests.IntegrationTests;

[TestClass]
public class PurchaseContractConfirmationTests : TestBase
{
    [TestMethod]
    public async Task ExplicitDutyDoesNotInheritMaintenanceRoleButAllowsBusinessAssignment()
    {
        await LoginAsAdmin();
        using var scope = Server!.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
        var actor = new User { Id = Guid.NewGuid().ToString(), UserName = "isolated-duty-admin", DisplayName = "Duty admin", AvatarRelativePath = "avatar.jpg" };
        db.Users.Add(actor);
        var adminRole = await db.Roles.SingleAsync(r => r.NormalizedName == "ADMINISTRATORS");
        db.UserRoles.Add(new IdentityUserRole<string> { UserId = actor.Id, RoleId = adminRole.Id });
        await db.SaveChangesAsync();
        var permission = AppPermissionNames.CanManagePurchaseContracts;
        var now = DateTimeOffset.UtcNow;
        Assert.IsTrue(await Aiursoft.EmployeeCenter.Services.Procurement.PurchaseContractAccess
            .WithPermission(db, permission).AnyAsync(user => user.Id == actor.Id));
        Assert.IsFalse(await Aiursoft.EmployeeCenter.Services.Procurement.PurchaseContractAccess
            .WithExplicitDuty(db, permission, now).AnyAsync(user => user.Id == actor.Id));

        var role = new IdentityRole("Explicit procurement duty") { NormalizedName = "EXPLICIT PROCUREMENT DUTY" };
        db.Roles.Add(role);
        var membership = new IdentityUserRole<string> { UserId = actor.Id, RoleId = role.Id };
        db.UserRoles.Add(membership);
        db.RoleClaims.Add(new IdentityRoleClaim<string> { RoleId = role.Id,
            ClaimType = AppPermissions.Type, ClaimValue = permission });
        await db.SaveChangesAsync();
        Assert.IsTrue(await Aiursoft.EmployeeCenter.Services.Procurement.PurchaseContractAccess
            .WithExplicitDuty(db, permission, now).AnyAsync(user => user.Id == actor.Id));

        db.UserRoles.Remove(membership);
        await db.SaveChangesAsync();
        Assert.IsFalse(await Aiursoft.EmployeeCenter.Services.Procurement.PurchaseContractAccess
            .WithExplicitDuty(db, permission, now).AnyAsync(user => user.Id == actor.Id));
        db.UserClaims.Add(new IdentityUserClaim<string> { UserId = actor.Id,
            ClaimType = AppPermissions.Type, ClaimValue = permission });
        await db.SaveChangesAsync();
        Assert.IsTrue(await Aiursoft.EmployeeCenter.Services.Procurement.PurchaseContractAccess
            .WithExplicitDuty(db, permission, now).AnyAsync(user => user.Id == actor.Id));

        actor.LockoutEnabled = true;
        actor.LockoutEnd = now.AddHours(1);
        await db.SaveChangesAsync();
        Assert.IsFalse(await Aiursoft.EmployeeCenter.Services.Procurement.PurchaseContractAccess
            .WithExplicitDuty(db, permission, now).AnyAsync(user => user.Id == actor.Id));
        actor.LockoutEnd = null;
        db.UserClaims.RemoveRange(await db.UserClaims.Where(claim => claim.UserId == actor.Id &&
            claim.ClaimType == AppPermissions.Type && claim.ClaimValue == permission).ToListAsync());
        db.Roles.Remove(role);
        db.Users.Remove(actor);
        await db.SaveChangesAsync();
    }

    [TestMethod]
    public async Task LegacyTermsRemainReadOnlyAndNeverInferInvoiceChoice()
    {
        await LoginAsAdmin();
        Guid id;
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var actor = await db.Users.SingleAsync(item => item.Email == "admin@default.com");
            db.UserClaims.Add(new IdentityUserClaim<string> { UserId = actor.Id, ClaimType = AppPermissions.Type,
                ClaimValue = AppPermissionNames.CanCreatePurchaseContracts });
            var company = new CompanyEntity { CompanyName = "Legacy buyer", EntityCode = "LEGACY-MISSING", CanOwnProjects = true };
            var contract = new PurchaseContract { ContractNo = "LEGACY-MISSING", Name = "Legacy missing information", Currency = "CNY",
                ContractAmount = 100m, BuyerCompanyEntity = company, CreatedById = actor.Id,
                PaymentTiming = ContractPaymentTiming.AfterAcceptance, PaymentTerms = "货到验收后付款",
                Supplier = new Supplier { Code = "LEGACY-MISSING", LegalName = "Legacy supplier" },
                Project = new Project { Code = "LEGACY-MISSING", Name = "Legacy project", Currency = "CNY", ManagerId = actor.Id,
                    Status = ProjectStatus.Active, OwningCompanyEntity = company,
                    Customer = new Customer { Code = "LEGACY-MISSING", LegalName = "Legacy customer", CompanyEntity = new CompanyEntity {
                        CompanyName = "Legacy customer", EntityCode = "LEGACY-MISSING-CUSTOMER", CanBeCustomer = true } } } };
            db.Add(contract); await db.SaveChangesAsync(); id = contract.Id;
        }
        await LoginAsAdmin();
        var html = await Http.GetStringAsync($"/PurchaseContracts/Details/{id}");
        var document = new AngleSharp.Html.Parser.HtmlParser().ParseDocument(html);
        Assert.IsNull(document.QuerySelector("textarea[name=terms]"));
        Assert.AreEqual("货到验收后付款", document.QuerySelector("input[name=terms]")!.GetAttribute("value"));
        Assert.IsNotNull(document.QuerySelector("select[name=timing][hidden]"));
        Assert.AreEqual("", document.QuerySelector("select[data-field=RequiresInvoiceBeforePayment] option[selected]")!.GetAttribute("value"));
        Assert.AreEqual("", document.QuerySelector("input[data-field=Trigger]")!.GetAttribute("value"));
        Assert.IsNull(document.QuerySelector("form[action*=SubmitSavedConfirmation]"));
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public async Task CompleteCreateThenUploadAndSubmitSavedPlanWithoutReentry(bool staged, bool fixedPlan)
    {
        var (ownerEmail, ownerPassword) = await RegisterAndLoginAsync();
        await LoginAsAdmin();
        int projectId, supplierId, companyId;
        string actorId;
        string approverId;
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var actor = await db.Users.SingleAsync(item => item.Email == "admin@default.com");
            actorId = actor.Id;
            approverId = (await db.Users.SingleAsync(item => item.Email == ownerEmail)).Id;
            var owner = await db.Users.SingleAsync(item => item.Email == ownerEmail);
            db.UserClaims.Add(new IdentityUserClaim<string> { UserId = owner.Id, ClaimType = AppPermissions.Type, ClaimValue = AppPermissionNames.CanManagePurchaseContracts });
            db.UserClaims.Add(new IdentityUserClaim<string> { UserId = actor.Id, ClaimType = AppPermissions.Type,
                ClaimValue = AppPermissionNames.CanCreatePurchaseContracts });
            var company = new CompanyEntity { CompanyName = "Complete buyer", EntityCode = "COMPLETE", CanOwnProjects = true };
            var supplier = new Supplier { Code = "COMPLETE", LegalName = "Complete supplier" };
            var project = new Project { Code = "COMPLETE", Name = "Complete project", Currency = "CNY", ManagerId = actor.Id,
                Status = ProjectStatus.Active, OwningCompanyEntity = company,
                Customer = new Customer { Code = "COMPLETE", LegalName = "Complete customer", CompanyEntity = new CompanyEntity {
                    CompanyName = "Complete customer", EntityCode = "COMPLETE-CUSTOMER", CanBeCustomer = true } } };
            db.AddRange(company, supplier, project);
            db.ProjectBudgets.Add(new ProjectBudget { Project = project, Amount = 100m, Currency = "CNY", Status = ProjectBudgetStatus.Active });
            await db.SaveChangesAsync();
            projectId = project.Id; supplierId = supplier.Id; companyId = company.Id;
        }
        await LoginAsAdmin();
        var form = new Dictionary<string, string> {
            ["ProjectId"] = projectId.ToString(), ["SupplierId"] = supplierId.ToString(), ["BuyerCompanyEntityId"] = companyId.ToString(),
            ["Name"] = "Complete plan", ["ContractAmount"] = "100", ["Currency"] = "CNY", ["SignedAt"] = "2026-10-08",
            ["timing"] = staged ? "Staged" : "BeforeDelivery", ["terms"] = "原件完整付款条款（仅此一次填写）",
            ["stages[0].Timing"] = "BeforeDelivery", ["stages[0].Percentage"] = staged ? "30" : "100",
            ["stages[0].Trigger"] = "原件约定的首节点" };
        if (staged)
        {
            form["stages[1].Timing"] = "AfterAcceptance"; form["stages[1].Percentage"] = "70";
            form["stages[1].Trigger"] = "原件约定的尾款"; form["stages[1].RequiresInvoiceBeforePayment"] = "true";
        }
        if (fixedPlan)
        {
            for (var index = 0; index < 2; index++)
            {
                form[$"stages[{index}].FixedAmount"] = form[$"stages[{index}].Percentage"];
                form[$"stages[{index}].Percentage"] = "0";
                form[$"stages[{index}].Currency"] = "CNY";
                form[$"stages[{index}].Allocation"] = "ProportionalPartialOrders";
            }
        }
        Assert.AreEqual(HttpStatusCode.BadRequest, (await PostForm("/PurchaseContracts/Create", form, "/PurchaseContracts/Create", false)).StatusCode);
        var response = await PostForm("/PurchaseContracts/Create", form, "/PurchaseContracts/Create");
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        var html = System.Net.WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
        Assert.Contains("原件完整付款条款", html);
        Assert.Contains("原件约定的首节点", html);
        Assert.Contains("发票要求", html);
        using (var scope = Server!.Services.CreateScope())
            Assert.AreEqual(0, await scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>().PurchaseContracts.CountAsync(item => item.ProjectId == projectId));
        form["stages[0].RequiresInvoiceBeforePayment"] = "false";
        var createDocument = new AngleSharp.Html.Parser.HtmlParser().ParseDocument(await Http.GetStringAsync("/PurchaseContracts/Create"));
        Assert.AreEqual("BeforeDelivery", createDocument.QuerySelector("#plan-timing option[selected]")!.GetAttribute("value"));
        Assert.IsNull(createDocument.QuerySelector("#plan-timing option[value=AfterAcceptance]"));
        Assert.AreEqual("BeforeDelivery", createDocument.QuerySelector("select[data-field=Timing] option[selected]")!.GetAttribute("value"));
        if (!staged)
        {
            form["timing"] = "AfterAcceptance";
            form["stages[0].Timing"] = "AfterAcceptance";
            response = await PostForm("/PurchaseContracts/Create", form, "/PurchaseContracts/Create");
            Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
            var rejected = new AngleSharp.Html.Parser.HtmlParser().ParseDocument(await response.Content.ReadAsStringAsync());
            Assert.AreEqual(form["terms"], rejected.QuerySelector("textarea[name=terms]")!.TextContent);
            Assert.AreEqual(form["stages[0].Trigger"], rejected.QuerySelector("input[data-field=Trigger]")!.GetAttribute("value"));
            Assert.IsNotNull(rejected.QuerySelector("#plan-timing option[value=AfterAcceptance][selected][disabled]"));
            using (var scope = Server!.Services.CreateScope())
                Assert.AreEqual(0, await scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>().PurchaseContracts.CountAsync(item => item.ProjectId == projectId));
            form["timing"] = "BeforeDelivery";
            form["stages[0].Timing"] = "BeforeDelivery";
        }
        else
        {
            form["stages[0].Timing"] = "AfterAcceptance";
            response = await PostForm("/PurchaseContracts/Create", form, "/PurchaseContracts/Create");
            Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
            using (var scope = Server!.Services.CreateScope())
                Assert.AreEqual(0, await scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>().PurchaseContracts.CountAsync(item => item.ProjectId == projectId));
            form["stages[0].Timing"] = "BeforeDelivery";
        }
        await Http.GetAsync("/Culture/Set?culture=zh-CN&returnUrl=/");
        form["ContractAmount"] = "140";
        response = await PostForm("/PurchaseContracts/Create", form, "/PurchaseContracts/Create");
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        var overBudget = new AngleSharp.Html.Parser.HtmlParser().ParseDocument(await response.Content.ReadAsStringAsync());
        Assert.Contains("可用 100", overBudget.Body!.TextContent);
        Assert.Contains("填写 140", overBudget.Body.TextContent);
        Assert.Contains("超出 40", overBudget.Body.TextContent);
        var budgetFeedback = overBudget.QuerySelector("#contract-budget-error")!;
        Assert.AreEqual("alert", budgetFeedback.GetAttribute("role"));
        Assert.Contains("超出 {2}", budgetFeedback.GetAttribute("data-exceeded")!);
        Assert.Contains("contract-budget-error", overBudget.QuerySelector("#ContractAmount")!.GetAttribute("aria-describedby")!);
        Assert.AreEqual("100", overBudget.QuerySelector($"#ProjectId option[value='{projectId}']")!.GetAttribute("data-available"));
        Assert.IsNotNull(overBudget.QuerySelector("#create-prepayment-draft[type=submit]"));
        Assert.AreEqual("140", overBudget.QuerySelector("input[name=ContractAmount]")!.GetAttribute("value"));
        Assert.AreEqual(form["terms"], overBudget.QuerySelector("textarea[name=terms]")!.TextContent);
        Assert.AreEqual(form["stages[0].Trigger"], overBudget.QuerySelector("input[data-field=Trigger]")!.GetAttribute("value"));
        Assert.AreEqual(projectId.ToString(), overBudget.QuerySelector("select[name=ProjectId] option[selected]")!.GetAttribute("value"));
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            Assert.AreEqual(0, await db.PurchaseContracts.CountAsync(item => item.ProjectId == projectId));
            Assert.AreEqual(0, await db.ProjectBudgetCommitments.CountAsync(item => item.ProjectBudget!.ProjectId == projectId));
        }
        form["ContractAmount"] = "100";
        response = await PostForm("/PurchaseContracts/Create", form, "/PurchaseContracts/Create");
        Assert.AreEqual(HttpStatusCode.Redirect, response.StatusCode);
        Guid id;
        long version;
        string json;
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var contract = await db.PurchaseContracts.SingleAsync(item => item.ProjectId == projectId);
            id = contract.Id; version = contract.Version; json = contract.PaymentPlanJson!;
            Assert.IsNotNull(json);
            Assert.AreEqual(staged ? 2 : 1, System.Text.Json.JsonSerializer.Deserialize<List<ContractPaymentPlanStage>>(json)!.Count);
            Assert.AreEqual(form["terms"], contract.PaymentTerms);
            Assert.IsFalse(await db.AttachmentLinks.AnyAsync(item => item.OwnerId == id.ToString()));
        }
        var details = $"/PurchaseContracts/Details/{id}";
        html = System.Net.WebUtility.HtmlDecode(await Http.GetStringAsync(details));
        Assert.Contains("SubmitSavedConfirmation", html);
        Assert.Contains("编辑付款计划", html);
        Assert.DoesNotContain("补充缺失", html);
        var parser = new AngleSharp.Html.Parser.HtmlParser();
        var document = parser.ParseDocument(html);
        Assert.IsFalse(document.QuerySelector("#stage-editor")!.ParentElement!.HasAttribute("open"));
        Assert.IsFalse(document.QuerySelector("#contract-more-actions")!.HasAttribute("open"));
        var saved = new Dictionary<string, string> { ["procurementAssigneeId"] = approverId, ["version"] = version.ToString(), ["terms"] = "不得采信篡改的原文" };
        var submit = $"/PurchaseContracts/SubmitSavedConfirmation/{id}";
        Assert.AreEqual(HttpStatusCode.BadRequest, (await PostForm(submit, saved, details, false)).StatusCode);
        Assert.AreEqual(HttpStatusCode.OK, (await PostForm(submit, saved, details)).StatusCode);
        string originalPath;
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var path = $"business-attachments/{actorId}/{Guid.NewGuid():N}.pdf";
            originalPath = scope.ServiceProvider.GetRequiredService<Aiursoft.EmployeeCenter.Services.FileStorage.StorageService>().GetFilePhysicalPath(path, isVault: true);
            System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(originalPath)!);
            var bytes = System.Text.Encoding.UTF8.GetBytes("%PDF-1.4 complete original");
            await System.IO.File.WriteAllBytesAsync(originalPath, bytes);
            db.AttachmentLinks.Add(new AttachmentLink { Attachment = new Attachment { StoragePath = path, OriginalFileName = "complete.pdf",
                UploadedById = actorId, StorageArea = AttachmentStorageArea.Vault, Size = bytes.Length,
                Sha256 = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)) },
                OwnerType = AttachmentOwnerType.PurchaseContract, OwnerId = id.ToString(), Category = AttachmentCategory.Contract });
            await db.SaveChangesAsync();
        }
        try
        {
            saved["version"] = (version + 99).ToString();
            Assert.AreEqual(HttpStatusCode.OK, (await PostForm(submit, saved, details)).StatusCode);
            saved["version"] = version.ToString();
            Assert.AreEqual(HttpStatusCode.Redirect, (await PostForm(submit, saved, details)).StatusCode);
            using (var scope = Server!.Services.CreateScope())
            {
                var contract = await scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>().PurchaseContracts.SingleAsync(item => item.ProjectId == projectId);
                Assert.AreEqual(form["terms"], contract.PaymentTerms);
                Assert.AreEqual(json, contract.PaymentPlanJson);
                var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
                var eligible = await Aiursoft.EmployeeCenter.Services.Procurement.DutyAssignment.ContractActorsAsync(db, contract);
                if (eligible.Count == 1) Assert.AreEqual(eligible[0], contract.ConfirmationAssigneeId);
                else Assert.IsNull(contract.ConfirmationAssigneeId);
                Assert.IsTrue(contract.UsesDutyWorkflow);
                Assert.AreEqual(ProcurementDutyStage.Procurement, contract.DutyStage);
                Assert.IsNull(contract.OwnerConfirmedAt);
                Assert.AreEqual(PurchaseContractStatus.Draft, contract.Status);
            }
            await LoginAsAsync(ownerEmail, ownerPassword);
            var denied = await PostForm(submit, saved, details);
            Assert.AreEqual(HttpStatusCode.Redirect, denied.StatusCode);
            Assert.Contains("/Error/Code403", denied.Headers.Location!.ToString());
        }
        finally
        {
            System.IO.File.Delete(originalPath);
            using var cleanup = Server!.Services.CreateScope();
            var db = cleanup.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var contract = await db.PurchaseContracts.SingleAsync(c => c.Id == id);
            contract.Status = PurchaseContractStatus.Cancelled;
            await db.SaveChangesAsync();
        }
    }

    [TestMethod]
    public async Task PostedPlanSubmitsAtomicallyAndPreservesInvalidInput()
    {
        var (ownerEmail, _) = await RegisterAndLoginAsync();
        await LoginAsAdmin();
        Guid id;
        long version;
        string approverId;
        string originalPath;
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var actor = await db.Users.SingleAsync(item => item.Email == "admin@default.com");
            var owner = await db.Users.SingleAsync(item => item.Email == ownerEmail);
            approverId = owner.Id;
            db.UserClaims.Add(new IdentityUserClaim<string> { UserId = owner.Id, ClaimType = AppPermissions.Type, ClaimValue = AppPermissionNames.CanManagePurchaseContracts });
            db.UserClaims.Add(new IdentityUserClaim<string> { UserId = actor.Id, ClaimType = AppPermissions.Type,
                ClaimValue = AppPermissionNames.CanCreatePurchaseContracts });
            var company = new CompanyEntity { CompanyName = "Unified buyer", EntityCode = "UNIFIED", CanOwnProjects = true };
            var contract = new PurchaseContract { ContractNo = "UNIFIED", Name = "Unified plan", Currency = "CNY",
                ContractAmount = 100m, BuyerCompanyEntity = company, CreatedById = actor.Id,
                PaymentTiming = ContractPaymentTiming.AfterAcceptance, PaymentTerms = null,
                Supplier = new Supplier { Code = "UNIFIED", LegalName = "Unified supplier" },
                Project = new Project { Code = "UNIFIED", Name = "Unified project", Currency = "CNY", ManagerId = actor.Id,
                    Status = ProjectStatus.Active, OwningCompanyEntity = company,
                    Customer = new Customer { Code = "UNIFIED", LegalName = "Unified customer", CompanyEntity = new CompanyEntity {
                        CompanyName = "Unified customer", EntityCode = "UNIFIED-CUSTOMER", CanBeCustomer = true } } } };
            var path = $"business-attachments/{actor.Id}/{Guid.NewGuid():N}.pdf";
            originalPath = scope.ServiceProvider.GetRequiredService<Aiursoft.EmployeeCenter.Services.FileStorage.StorageService>()
                .GetFilePhysicalPath(path, isVault: true);
            System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(originalPath)!);
            var bytes = System.Text.Encoding.UTF8.GetBytes("%PDF-1.4 unified signed original");
            await System.IO.File.WriteAllBytesAsync(originalPath, bytes);
            db.Add(contract);
            db.ProjectBudgets.Add(new ProjectBudget { Project = contract.Project, Amount = 100m, Currency = "CNY", Status = ProjectBudgetStatus.Active });
            db.AttachmentLinks.Add(new AttachmentLink { Attachment = new Attachment {
                StoragePath = path, OriginalFileName = "signed.pdf", UploadedById = actor.Id,
                StorageArea = AttachmentStorageArea.Vault, Size = bytes.Length,
                Sha256 = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)) },
                OwnerType = AttachmentOwnerType.PurchaseContract, OwnerId = contract.Id.ToString(), Category = AttachmentCategory.Contract });
            await db.SaveChangesAsync();
            id = contract.Id; version = contract.Version;
        }
        try
        {
            await LoginAsAdmin();
            var legacyHtml = new AngleSharp.Html.Parser.HtmlParser().ParseDocument(await Http.GetStringAsync($"/PurchaseContracts/Details/{id}"));
            Assert.IsNotNull(legacyHtml.QuerySelector("select[name=timing][hidden]"));
            Assert.IsNotNull(legacyHtml.QuerySelector("textarea[name=terms]"));
            Assert.IsTrue(legacyHtml.QuerySelector("#stage-editor")!.ParentElement!.HasAttribute("open"));
            Assert.AreEqual("", legacyHtml.QuerySelector("select[data-field=RequiresInvoiceBeforePayment] option[selected]")!.GetAttribute("value"));
            var referer = $"/PurchaseContracts/Details/{id}";
            var url = $"/PurchaseContracts/SubmitConfirmation/{id}";
            var form = new Dictionary<string, string> { ["procurementAssigneeId"] = approverId, ["version"] = version.ToString(), ["timing"] = "AfterAcceptance",
                ["terms"] = "Original entered once", ["stages[0].Timing"] = "AfterAcceptance", ["stages[0].Percentage"] = "100",
                ["stages[0].Trigger"] = "Acceptance entered once" };
            Assert.AreEqual(HttpStatusCode.BadRequest, (await PostForm(url, form, referer, false)).StatusCode);
            var response = await PostForm(url, form, referer);
            Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
            var html = await response.Content.ReadAsStringAsync();
            Assert.Contains("Original entered once", html);
            Assert.Contains("Acceptance entered once", html);
            Assert.Contains("stages[0].RequiresInvoiceBeforePayment", html);
            using (var scope = Server!.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
                var contract = await db.PurchaseContracts.SingleAsync(item => item.Id == id);
                Assert.IsNull(contract.PaymentTerms);
                Assert.IsNull(contract.PaymentPlanJson);
                Assert.AreEqual(version, contract.Version);
            }
            form["stages[0].RequiresInvoiceBeforePayment"] = "true";
            form["version"] = (version + 99).ToString();
            response = await PostForm(url, form, referer);
            Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
            Assert.Contains("Original entered once", await response.Content.ReadAsStringAsync());
            using (var scope = Server!.Services.CreateScope())
                Assert.IsNull((await scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>().PurchaseContracts.SingleAsync(item => item.Id == id)).PaymentTerms);
            form["version"] = version.ToString();
            var originalBytes = await System.IO.File.ReadAllBytesAsync(originalPath);
            System.IO.File.Delete(originalPath);
            response = await PostForm(url, form, referer);
            Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
            using (var scope = Server!.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
                var failed = await db.PurchaseContracts.SingleAsync(item => item.Id == id);
                Assert.IsNull(failed.PaymentTerms);
                Assert.IsNull(failed.PaymentPlanJson);
                Assert.IsNull(failed.ConfirmationAssigneeId);
                Assert.IsFalse(await db.AuditEntries.AnyAsync(item => item.TargetId == id.ToString() && item.Action == "DraftPaymentPlanUpdated"));
                Assert.IsFalse(await db.OutboxMessages.AnyAsync(item => item.Type == "PurchaseContractProcurementApprovalRequested" && item.PayloadJson.Contains(id.ToString())));
            }
            await System.IO.File.WriteAllBytesAsync(originalPath, originalBytes);
            Assert.AreEqual(HttpStatusCode.Redirect, (await PostForm(url, form, referer)).StatusCode);
            using (var scope = Server!.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
                var simple = await db.PurchaseContracts.SingleAsync(item => item.Id == id);
                Assert.AreEqual(ContractPaymentTiming.AfterAcceptance, simple.PaymentTiming);
                Assert.IsNotNull(simple.ConfirmationAssigneeId);
                simple.ConfirmationAssigneeId = null;
                await db.SaveChangesAsync();
                version = simple.Version;
            }
            form["version"] = version.ToString();
            form["timing"] = "Staged";
            form["stages[0].Timing"] = "BeforeDelivery";
            form["stages[0].Percentage"] = "30";
            form["stages[1].Timing"] = "AfterAcceptance";
            form["stages[1].Percentage"] = "60";
            form["stages[1].Trigger"] = "Remaining acceptance";
            form["stages[1].RequiresInvoiceBeforePayment"] = "false";
            response = await PostForm(url, form, referer);
            Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
            html = await response.Content.ReadAsStringAsync();
            Assert.Contains("Remaining acceptance", html);
            Assert.Contains("stages[1].Percentage", html);
            Assert.Contains("100%", html);
            form["stages[1].Percentage"] = "70";
            response = await PostForm(url, form, referer);
            Assert.AreEqual(HttpStatusCode.Redirect, response.StatusCode);
            using (var scope = Server!.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
                var contract = await db.PurchaseContracts.SingleAsync(item => item.Id == id);
                Assert.AreEqual("Original entered once", contract.PaymentTerms);
                Assert.AreEqual(ContractPaymentTiming.Staged, contract.PaymentTiming);
                Assert.IsNotNull(contract.ConfirmationAssigneeId);
                Assert.IsNull(contract.OwnerConfirmedAt);
                Assert.AreEqual(PurchaseContractStatus.Draft, contract.Status);
                Assert.IsTrue(await db.AuditEntries.AnyAsync(item => item.TargetId == id.ToString() && item.Action == "SubmittedForProcurementApproval"));
                // Return to procurement, then submit a simple plan directly (no save endpoint).
                contract.ConfirmationAssigneeId = null;
                await db.SaveChangesAsync();
                version = contract.Version;
            }
            form = new Dictionary<string, string> { ["procurementAssigneeId"] = approverId, ["version"] = version.ToString(), ["timing"] = "BeforeDelivery",
                ["terms"] = "Full amount before delivery", ["stages[0].Timing"] = "BeforeDelivery", ["stages[0].Percentage"] = "100",
                ["stages[0].Trigger"] = "Signing", ["stages[0].RequiresInvoiceBeforePayment"] = "false" };
            Assert.AreEqual(HttpStatusCode.Redirect, (await PostForm(url, form, referer)).StatusCode);
        }
        finally { System.IO.File.Delete(originalPath); }
    }

    [TestMethod]
    public async Task StageEditorHttpPreservesFixedMoneyAndRequiresExplicitInvoiceChoice()
    {
        await LoginAsAdmin();
        Guid id;
        long version;
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var actor = await db.Users.SingleAsync(item => item.Email == "admin@default.com");
            db.UserClaims.Add(new IdentityUserClaim<string> { UserId = actor.Id, ClaimType = AppPermissions.Type,
                ClaimValue = AppPermissionNames.CanCreatePurchaseContracts });
            var company = new CompanyEntity { CompanyName = "Stage buyer", EntityCode = "STAGE-HTTP", CanOwnProjects = true };
            var contract = new PurchaseContract { ContractNo = "STAGE-HTTP", Name = "Stage contract", Currency = "CNY",
                ContractAmount = 100m, BuyerCompanyEntity = company, CreatedById = actor.Id,
                PaymentTiming = ContractPaymentTiming.Staged, PaymentTerms = "Fixed contract amounts",
                Supplier = new Supplier { Code = "STAGE-HTTP", LegalName = "Stage supplier" },
                Project = new Project { Code = "STAGE-HTTP", Name = "Stage project", Currency = "CNY", ManagerId = actor.Id,
                    Status = ProjectStatus.Active, OwningCompanyEntity = company,
                    Customer = new Customer { Code = "STAGE-HTTP", LegalName = "Stage customer", CompanyEntity = new CompanyEntity {
                        CompanyName = "Stage customer", EntityCode = "STAGE-CUSTOMER", CanBeCustomer = true } } } };
            db.Add(contract);
            await db.SaveChangesAsync();
            id = contract.Id; version = contract.Version;
        }
        await LoginAsAdmin();
        var form = new Dictionary<string, string> { ["version"] = version.ToString() };
        for (var index = 0; index < 3; index++)
        {
            form[$"stages[{index}].Timing"] = index == 0 ? "BeforeDelivery" : "AfterAcceptance";
            form[$"stages[{index}].Percentage"] = "0";
            form[$"stages[{index}].FixedAmount"] = index == 0 ? "30" : index == 1 ? "20" : "50";
            form[$"stages[{index}].Currency"] = "CNY";
            form[$"stages[{index}].Allocation"] = "ProportionalPartialOrders";
            form[$"stages[{index}].Trigger"] = $"Contract stage {index}";
            form[$"stages[{index}].RequiresInvoiceBeforePayment"] = index == 0 ? "false" : "true";
        }
        var url = $"/PurchaseContracts/SaveStages/{id}";
        var referer = $"/PurchaseContracts/Details/{id}";
        var response = await PostForm(url, form, referer, false);
        Assert.AreEqual(HttpStatusCode.BadRequest, response.StatusCode);
        form.Remove("stages[0].RequiresInvoiceBeforePayment");
        response = await PostForm(url, form, referer);
        Assert.AreEqual(HttpStatusCode.BadRequest, response.StatusCode);
        form["stages[0].RequiresInvoiceBeforePayment"] = "false";
        form["stages[0].Currency"] = "USD";
        response = await PostForm(url, form, referer);
        Assert.AreEqual(HttpStatusCode.BadRequest, response.StatusCode);
        form["stages[0].Currency"] = "CNY";
        form["stages[0].Allocation"] = "Unspecified";
        response = await PostForm(url, form, referer);
        Assert.AreEqual(HttpStatusCode.BadRequest, response.StatusCode);
        form["stages[0].Allocation"] = "ProportionalPartialOrders";
        // The editor disables percentages for fixed stages, retaining their previous UI values.
        for (var index = 0; index < 3; index++) form.Remove($"stages[{index}].Percentage");
        response = await PostForm(url, form, referer);
        Assert.AreEqual(HttpStatusCode.Redirect, response.StatusCode);
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var contract = await db.PurchaseContracts.SingleAsync(item => item.Id == id);
            var stages = System.Text.Json.JsonSerializer.Deserialize<List<ContractPaymentPlanStage>>(contract.PaymentPlanJson!);
            Assert.AreEqual(3, stages!.Count);
            Assert.AreEqual(30m, stages[0].FixedAmount);
            Assert.AreEqual(0m, stages[0].Percentage);
            Assert.IsFalse(stages[0].RequiresInvoiceBeforePayment);
            Assert.IsNull(contract.OwnerConfirmedAt);
            Assert.AreEqual(PurchaseContractStatus.Draft, contract.Status);
            Assert.AreEqual(0, await db.SupplierPrepayments.CountAsync(item => item.Milestone!.PurchaseContractId == id));
        }
        var details = await Http.GetStringAsync(referer);
        Assert.Contains("stages[2].FixedAmount", details);
        Assert.Contains("Contract stage 2", details);
        Assert.Contains("add-stage", details);
    }

    [TestMethod]
    public async Task ExistingContractLinksOnlyAccessibleArchivesWithAntiforgeryAndAudit()
    {
        await LoginAsAdmin();
        Guid id;
        int archiveId;
        long version;
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var actor = await db.Users.SingleAsync(item => item.Email == "admin@default.com");
            foreach (var permission in new[] { AppPermissionNames.CanManagePurchaseContracts, AppPermissionNames.CanViewContractHistory })
                db.UserClaims.Add(new IdentityUserClaim<string> { UserId = actor.Id, ClaimType = AppPermissions.Type, ClaimValue = permission });
            var company = new CompanyEntity { CompanyName = "Archive buyer", EntityCode = "ARCH-HTTP", CanOwnProjects = true };
            var contract = new PurchaseContract { ContractNo = "ARCH-HTTP", Name = "Existing contract", Currency = "CNY",
                ContractAmount = 100m, BuyerCompanyEntity = company, CreatedById = actor.Id, Status = PurchaseContractStatus.Active,
                Supplier = new Supplier { Code = "ARCH-HTTP", LegalName = "Archive supplier" },
                Project = new Project { Code = "ARCH-HTTP", Name = "Archive project", Currency = "CNY", ManagerId = actor.Id,
                    Status = ProjectStatus.Active, OwningCompanyEntity = company,
                    Customer = new Customer { Code = "ARCH-HTTP", LegalName = "Archive customer", CompanyEntity = new CompanyEntity {
                        CompanyName = "Archive customer", EntityCode = "ARCH-CUSTOMER", CanBeCustomer = true } } } };
            var archive = new Contract { Name = "Existing legal archive", FilePath = "private/legal.pdf", IsPublic = false };
            db.AddRange(contract, archive);
            await db.SaveChangesAsync();
            id = contract.Id; version = contract.Version; archiveId = archive.Id;
        }
        await LoginAsAdmin();
        var details = await Http.GetStringAsync($"/PurchaseContracts/Details/{id}");
        Assert.Contains("Existing legal archive", details);
        var response = await PostForm($"/PurchaseContracts/LinkArchive/{id}", new Dictionary<string, string> {
            ["version"] = version.ToString(), ["archiveId"] = archiveId.ToString() }, $"/PurchaseContracts/Details/{id}", false);
        Assert.AreEqual(HttpStatusCode.BadRequest, response.StatusCode);
        response = await PostForm($"/PurchaseContracts/LinkArchive/{id}", new Dictionary<string, string> {
            ["version"] = version.ToString(), ["archiveId"] = archiveId.ToString() }, $"/PurchaseContracts/Details/{id}");
        Assert.AreEqual(HttpStatusCode.Redirect, response.StatusCode);
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var contract = await db.PurchaseContracts.SingleAsync(item => item.Id == id);
            Assert.AreEqual(archiveId, contract.ArchiveContractId);
            Assert.AreEqual(PurchaseContractStatus.Active, contract.Status);
            Assert.IsNull(contract.OwnerConfirmedAt);
            Assert.IsTrue(await db.AuditEntries.AnyAsync(item => item.TargetId == id.ToString() && item.Action == "ExistingArchiveLinked"));
            Assert.AreEqual(1, await db.Contracts.CountAsync(item => item.Id == archiveId));
            Assert.AreEqual(1, await db.PurchaseContracts.CountAsync(item => item.Id == id));
        }
        var (email, password) = await RegisterAndLoginAsync();
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var actor = await db.Users.SingleAsync(item => item.Email == email);
            db.UserClaims.Add(new IdentityUserClaim<string> { UserId = actor.Id, ClaimType = AppPermissions.Type,
                ClaimValue = AppPermissionNames.CanManagePurchaseContracts });
            await db.SaveChangesAsync();
        }
        await LoginAsAsync(email, password);
        details = await Http.GetStringAsync($"/PurchaseContracts/Details/{id}");
        Assert.DoesNotContain("Existing legal archive", details);
        Assert.DoesNotContain("ArchiveOriginal", details);
    }

    [TestMethod]
    [DataRow(true, true, false, false, true, true)]
    [DataRow(false, true, false, false, true, false)]
    [DataRow(true, false, false, false, true, false)]
    [DataRow(true, true, true, false, true, false)]
    [DataRow(true, true, true, true, true, false)]
    [DataRow(true, true, false, false, false, false)]
    public async Task ListActionsMatchIndependentReviewAndGetDoesNotMutate(bool hasPermission, bool assigned, bool creator, bool returned, bool submitted, bool canReview)
    {
        var (email, password) = await RegisterAndLoginAsync();
        Guid id;
        string actorId;
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var actor = await db.Users.SingleAsync(item => item.Email == email);
            actorId = actor.Id;
            var admin = await db.Users.SingleAsync(item => item.Email == "admin@default.com");
            if (hasPermission)
                db.UserClaims.Add(new IdentityUserClaim<string> { UserId = actor.Id, ClaimType = AppPermissions.Type, ClaimValue = AppPermissionNames.CanManagePurchaseContracts });
            db.UserClaims.Add(new IdentityUserClaim<string> { UserId = admin.Id, ClaimType = AppPermissions.Type, ClaimValue = AppPermissionNames.CanCreatePurchaseContracts });
            var company = new CompanyEntity { CompanyName = "Owner buyer", EntityCode = "OWNER-HTTP", CanOwnProjects = true };
            var contract = new PurchaseContract { ContractNo = "OWNER-HTTP", Name = "Owner HTTP contract", Currency = "CNY",
                ContractAmount = 100m, BuyerCompanyEntity = company, CreatedById = admin.Id,
                RequiresOwnerConfirmation = true, ConfirmationAssigneeId = actor.Id, ConfirmationSubmittedAt = DateTime.UtcNow,
                PaymentTiming = ContractPaymentTiming.Staged, PaymentTerms = "30% signing; 70% acceptance",
                PaymentPlanJson = System.Text.Json.JsonSerializer.Serialize(new[] {
                    new ContractPaymentPlanStage(ContractPaymentTiming.BeforeDelivery, 30m, "Signing", false),
                    new ContractPaymentPlanStage(ContractPaymentTiming.AfterAcceptance, 70m, "Acceptance", true) }),
                Supplier = new Supplier { Code = "OWNER-HTTP", LegalName = "Owner supplier" },
                Project = new Project { Code = "OWNER-HTTP", Name = "Owner project", Currency = "CNY", ManagerId = admin.Id,
                    Status = ProjectStatus.Active, OwningCompanyEntity = company,
                    Customer = new Customer { Code = "OWNER-HTTP", LegalName = "Owner customer", CompanyEntity = new CompanyEntity {
                        CompanyName = "Owner customer", EntityCode = "OWNER-CUSTOMER", CanBeCustomer = true } } } };
            if (creator) { contract.CreatedById = actor.Id; contract.Project.ManagerId = actor.Id; }
            if (returned) { contract.ConfirmationAssigneeId = null; contract.ConfirmationReturnReason = "Please revise"; }
            if (!submitted) contract.ConfirmationSubmittedAt = null;
            if (!assigned) contract.ConfirmationAssigneeId = admin.Id;
            db.ProjectMembers.Add(new ProjectMember { Project = contract.Project, UserId = actor.Id, UserDisplayName = "Reader" });
            if (creator) db.UserClaims.Add(new IdentityUserClaim<string> { UserId = actor.Id, ClaimType = AppPermissions.Type, ClaimValue = AppPermissionNames.CanCreatePurchaseContracts });
            db.PurchaseContracts.Add(contract);
            await db.SaveChangesAsync();
            id = contract.Id;
        }
        await LoginAsAsync(email, password);
        Http.DefaultRequestHeaders.AcceptLanguage.ParseAdd("en-GB");
        var html = await Http.GetStringAsync("/PurchaseContracts/Index");
        var document = new AngleSharp.Html.Parser.HtmlParser().ParseDocument(html);
        var row = document.QuerySelectorAll("tbody tr").Single(item => item.QuerySelector($"a.btn[href='/PurchaseContracts/Details/{id}']") != null);
        var action = row.QuerySelector("a.btn")!;
        Assert.AreEqual(canReview ? "View and review" : "View details", action.TextContent.Trim());
        Assert.AreEqual($"/PurchaseContracts/Details/{id}", action.GetAttribute("href"));
        var pending = submitted && !returned;
        Assert.Contains(pending ? "Pending procurement review" : "Draft", row.TextContent);
        if (pending) Assert.IsNull(row.QuerySelector("button[data-delete-url]"));
        var details = await Http.GetStringAsync(action.GetAttribute("href"));
        Assert.AreEqual(canReview, details.Contains("/PurchaseContracts/Confirm/"));
        Assert.Contains(pending ? "Pending procurement review" : "Draft", details);
        using var checkScope = Server!.Services.CreateScope();
        var checkDb = checkScope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
        var unchanged = await checkDb.PurchaseContracts.SingleAsync(item => item.Id == id);
        Assert.AreEqual(PurchaseContractStatus.Draft, unchanged.Status);
        Assert.AreEqual(0L, unchanged.Version);
        Assert.AreEqual(submitted, unchanged.ConfirmationSubmittedAt != null);
        Assert.AreEqual(returned, unchanged.ConfirmationReturnReason != null);
        Assert.AreEqual(0, await checkDb.SupplierPrepayments.CountAsync());
    }

    [TestMethod]
    public async Task AssignedProcurementApprovalHttpAndBadgeTransferWorkWithoutCreatorGrants()
    {
        var (email, password) = await RegisterAndLoginAsync();
        Guid id;
        string actorId;
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var actor = await db.Users.SingleAsync(item => item.Email == email);
            actorId = actor.Id;
            var admin = await db.Users.SingleAsync(item => item.Email == "admin@default.com");
            db.UserClaims.Add(new IdentityUserClaim<string> { UserId = actor.Id, ClaimType = AppPermissions.Type, ClaimValue = AppPermissionNames.CanManagePurchaseContracts });
            db.UserClaims.Add(new IdentityUserClaim<string> { UserId = admin.Id, ClaimType = AppPermissions.Type, ClaimValue = AppPermissionNames.CanCreatePurchaseContracts });
            var company = new CompanyEntity { CompanyName = "Owner buyer", EntityCode = "OWNER-HTTP", CanOwnProjects = true };
            var contract = new PurchaseContract { ContractNo = "OWNER-HTTP", Name = "Owner HTTP contract", Currency = "CNY",
                ContractAmount = 100m, BuyerCompanyEntity = company, CreatedById = admin.Id,
                RequiresOwnerConfirmation = true, ConfirmationAssigneeId = actor.Id, ConfirmationSubmittedAt = DateTime.UtcNow,
                PaymentTiming = ContractPaymentTiming.Staged, PaymentTerms = "30% signing; 70% acceptance",
                PaymentPlanJson = System.Text.Json.JsonSerializer.Serialize(new[] {
                    new ContractPaymentPlanStage(ContractPaymentTiming.BeforeDelivery, 30m, "Signing", false),
                    new ContractPaymentPlanStage(ContractPaymentTiming.AfterAcceptance, 70m, "Acceptance", true) }),
                Supplier = new Supplier { Code = "OWNER-HTTP", LegalName = "Owner supplier" },
                Project = new Project { Code = "OWNER-HTTP", Name = "Owner project", Currency = "CNY", ManagerId = admin.Id,
                    Status = ProjectStatus.Active, OwningCompanyEntity = company,
                    Customer = new Customer { Code = "OWNER-HTTP", LegalName = "Owner customer", CompanyEntity = new CompanyEntity {
                        CompanyName = "Owner customer", EntityCode = "OWNER-CUSTOMER", CanBeCustomer = true } } } };
            db.PurchaseContracts.Add(contract);
            await db.SaveChangesAsync();
            id = contract.Id;
        }
        await LoginAsAsync(email, password);
        var details = await Http.GetStringAsync($"/PurchaseContracts/Details/{id}");
        Assert.Contains("/PurchaseContracts/Confirm/", details);
        Assert.DoesNotContain("/PurchaseContracts/DeleteDraft/", details);
        Assert.DoesNotContain("/PurchaseContracts/SubmitSavedConfirmation/", details);
        Assert.Contains("OWNER-HTTP", await Http.GetStringAsync("/PurchaseContracts/Index"));
        var count = await Http.GetStringAsync("/api/approval-counts");
        Assert.Contains("\"purchaseContracts\":1", count);
        var noToken = await PostForm($"/PurchaseContracts/Confirm/{id}", new Dictionary<string, string> {
            ["version"] = "0", ["approve"] = "false", ["reason"] = "Clarify" }, $"/PurchaseContracts/Details/{id}", false);
        Assert.AreEqual(HttpStatusCode.BadRequest, noToken.StatusCode);
        long version;
        using (var scope = Server!.Services.CreateScope())
            version = (await scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>().PurchaseContracts.SingleAsync(item => item.Id == id)).Version;
        var response = await PostForm($"/PurchaseContracts/Confirm/{id}", new Dictionary<string, string> {
            ["version"] = version.ToString(), ["approve"] = "false", ["reason"] = "Clarify invoice requirement" }, $"/PurchaseContracts/Details/{id}");
        Assert.AreEqual(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Contains("\"purchaseContracts\":0", await Http.GetStringAsync("/api/approval-counts"));
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var contract = await db.PurchaseContracts.SingleAsync(item => item.Id == id);
            Assert.IsNull(contract.ConfirmationAssigneeId);
            Assert.IsNotNull(contract.ConfirmationReturnReason);
            Assert.IsTrue(await db.OutboxMessages.AnyAsync(item => item.Type == "PurchaseContractReturned" && item.PayloadJson.Contains(id.ToString())));
            Assert.IsFalse(await db.UserClaims.AnyAsync(item => item.UserId == actorId && item.ClaimValue == AppPermissionNames.CanCreatePurchaseContracts));
            Assert.AreEqual(0, await db.SupplierPrepayments.CountAsync());
        }
        await LoginAsAdmin();
        Assert.Contains("\"purchaseContracts\":1", await Http.GetStringAsync("/api/approval-counts"));
        response = await PostForm($"/PurchaseContracts/Confirm/{id}", new Dictionary<string, string> {
            ["version"] = version.ToString(), ["approve"] = "true", ["reason"] = "Self approval denied" }, $"/PurchaseContracts/Details/{id}");
        Assert.IsTrue(response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.Conflict);
    }
}
