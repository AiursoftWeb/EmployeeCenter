using Aiursoft.EmployeeCenter.Authorization;

namespace Aiursoft.EmployeeCenter.Tests.IntegrationTests;

[TestClass]
public class ProjectFinanceDashboardFlowTests : TestBase
{
    [TestMethod]
    public async Task DashboardSeparatesManagerMemberFinancialViewerAndOutsiderAccess()
    {
        const string password = "Test-Password-123";
        var managerEmail = $"dashboard-manager-{Guid.NewGuid():N}@aiursoft.com";
        var memberEmail = $"dashboard-member-{Guid.NewGuid():N}@aiursoft.com";
        var financeEmail = $"dashboard-finance-{Guid.NewGuid():N}@aiursoft.com";
        var outsiderEmail = $"dashboard-outsider-{Guid.NewGuid():N}@aiursoft.com";
        int projectId;
        string contractNumber;
        using (var scope = Server!.Services.CreateScope())
        {
            var userManager = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
            var manager = UserFor(managerEmail, "Dashboard Manager");
            var member = UserFor(memberEmail, "Dashboard Member");
            var finance = UserFor(financeEmail, "Dashboard Finance");
            var outsider = UserFor(outsiderEmail, "Dashboard Outsider");
            foreach (var user in new[] { manager, member, finance, outsider })
                Assert.IsTrue((await userManager.CreateAsync(user, password)).Succeeded);

            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            db.UserClaims.Add(new IdentityUserClaim<string>
            {
                UserId = finance.Id,
                ClaimType = AppPermissions.Type,
                ClaimValue = AppPermissionNames.CanViewProjectFinancials
            });
            var company = new CompanyEntity { CompanyName = "Dashboard HTTP Company", EntityCode = $"DHC-{Guid.NewGuid():N}" };
            var customer = new Customer { Code = $"DHC-{Guid.NewGuid():N}", LegalName = "Dashboard HTTP Customer" };
            var project = new Project
            {
                Code = $"DHP-{Guid.NewGuid():N}"[..20],
                Name = "Dashboard HTTP Project",
                Type = ProjectType.SoftwareDevelopment,
                Status = ProjectStatus.Active,
                Customer = customer,
                OwningCompanyEntity = company,
                ManagerId = manager.Id,
                CreatedById = manager.Id,
                Currency = "CNY"
            };
            var costObject = new CostObject
            {
                Code = project.Code,
                Name = project.Name,
                Kind = CostObjectKind.Project,
                CompanyEntity = company,
                Project = project,
                Currency = "CNY"
            };
            project.CostObject = costObject;
            project.Members.Add(new ProjectMember
            {
                UserId = member.Id,
                UserDisplayName = member.DisplayName,
                Role = ProjectMemberRole.Member
            });
            var budget = new ProjectBudget
            {
                Project = project,
                VersionNumber = 1,
                Amount = 1000m,
                Currency = "CNY",
                Status = ProjectBudgetStatus.Active,
                EffectiveFrom = DateTime.UtcNow.Date,
                CreatedById = manager.Id
            };
            contractNumber = $"SC-DASH-{Guid.NewGuid():N}"[..24];
            var contract = new SalesContract
            {
                ContractNo = contractNumber,
                Name = "Sensitive Customer Contract",
                Project = project,
                SellerCompanyEntity = company,
                Customer = customer,
                Currency = "CNY",
                ContractAmount = 600m,
                TaxIncluded = true,
                SignedAt = DateTime.UtcNow.Date,
                Status = SalesContractStatus.Active,
                OwnerId = manager.Id,
                CreatedById = manager.Id
            };
            db.AddRange(project, budget, contract);
            await db.SaveChangesAsync();
            projectId = project.Id;
        }

        await LoginAsAsync(managerEmail, password);
        var managerPage = await Http.GetAsync($"/ProjectFinance/Index/{projectId}");
        Assert.AreEqual(HttpStatusCode.OK, managerPage.StatusCode);
        var managerHtml = await managerPage.Content.ReadAsStringAsync();
        Assert.Contains("Active Contract Gross", managerHtml);
        Assert.Contains("Issued Invoice Gross", managerHtml);
        Assert.Contains("Original receivable", managerHtml);
        Assert.Contains("Settled amount", managerHtml);
        Assert.Contains("Outstanding balance", managerHtml);
        Assert.Contains("Net revenue less actual cost", managerHtml);
        Assert.Contains("Gross cash received less cash paid", managerHtml);
        Assert.Contains("v1", managerHtml);
        Assert.DoesNotContain("v@budget.VersionNumber", managerHtml);
        Assert.Contains(contractNumber, managerHtml);
        Assert.Contains("href=\"/SalesContracts/Details/", managerHtml);
        Assert.DoesNotContain("/Receipts/Details/", managerHtml);
        Assert.DoesNotContain("/Payments/Details/", managerHtml);

        await LoginAsAsync(memberEmail, password);
        var memberPage = await Http.GetAsync($"/ProjectFinance/Index/{projectId}");
        Assert.AreEqual(HttpStatusCode.OK, memberPage.StatusCode);
        var memberHtml = await memberPage.Content.ReadAsStringAsync();
        Assert.Contains("Project Costs", memberHtml);
        Assert.DoesNotContain("Active Contract Gross", memberHtml);
        Assert.DoesNotContain(contractNumber, memberHtml);

        await LoginAsAsync(financeEmail, password);
        var portfolio = await Http.GetAsync("/ProjectFinance/Portfolio");
        Assert.AreEqual(HttpStatusCode.OK, portfolio.StatusCode);
        Assert.Contains("Dashboard HTTP Project", await portfolio.Content.ReadAsStringAsync());
        var financePage = await Http.GetAsync($"/ProjectFinance/Index/{projectId}");
        Assert.AreEqual(HttpStatusCode.OK, financePage.StatusCode);
        var financeHtml = await financePage.Content.ReadAsStringAsync();
        Assert.Contains("Active Contract Gross", financeHtml);
        Assert.Contains(contractNumber, financeHtml);
        Assert.DoesNotContain("href=\"/SalesContracts/Details/", financeHtml);

        await LoginAsAsync(outsiderEmail, password);
        Assert.AreEqual(HttpStatusCode.NotFound, (await Http.GetAsync($"/ProjectFinance/Index/{projectId}")).StatusCode);
    }

    [TestMethod]
    public async Task PaymentLinksFollowPaymentDetailsStatusPermissions()
    {
        const string password = "Test-Password-123";
        var approverEmail = $"dashboard-approver-{Guid.NewGuid():N}@aiursoft.com";
        var executorEmail = $"dashboard-executor-{Guid.NewGuid():N}@aiursoft.com";
        int projectId;
        Guid processingPaymentId;
        using (var scope = Server!.Services.CreateScope())
        {
            var userManager = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
            var approver = UserFor(approverEmail, "Dashboard Payment Approver");
            var executor = UserFor(executorEmail, "Dashboard Payment Executor");
            Assert.IsTrue((await userManager.CreateAsync(approver, password)).Succeeded);
            Assert.IsTrue((await userManager.CreateAsync(executor, password)).Succeeded);
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            db.UserClaims.AddRange(
                new IdentityUserClaim<string> { UserId = approver.Id, ClaimType = AppPermissions.Type, ClaimValue = AppPermissionNames.CanViewProjectFinancials },
                new IdentityUserClaim<string> { UserId = approver.Id, ClaimType = AppPermissions.Type, ClaimValue = AppPermissionNames.CanApprovePayments },
                new IdentityUserClaim<string> { UserId = executor.Id, ClaimType = AppPermissions.Type, ClaimValue = AppPermissionNames.CanViewProjectFinancials },
                new IdentityUserClaim<string> { UserId = executor.Id, ClaimType = AppPermissions.Type, ClaimValue = AppPermissionNames.CanExecutePayments });
            var admin = await db.Users.SingleAsync(user => user.UserName == "admin");
            var company = new CompanyEntity { CompanyName = "Payment Link Company", EntityCode = $"PLC-{Guid.NewGuid():N}" };
            var customer = new Customer { Code = $"PLC-{Guid.NewGuid():N}", LegalName = "Payment Link Customer" };
            var project = new Project
            {
                Code = $"PLP-{Guid.NewGuid():N}"[..20], Name = "Payment Link Project",
                Type = ProjectType.SoftwareDevelopment, Status = ProjectStatus.Active,
                Customer = customer, OwningCompanyEntity = company, ManagerId = admin.Id, Currency = "CNY"
            };
            var costObject = new CostObject
            {
                Code = project.Code, Name = project.Name, Kind = CostObjectKind.Project,
                CompanyEntity = company, Project = project, Currency = "CNY"
            };
            project.CostObject = costObject;
            var processingPayment = new Payment
            {
                PaymentNo = $"PM-PROCESS-{Guid.NewGuid():N}"[..28], CompanyEntity = company,
                PayeeDisplayName = "Processing Supplier", Amount = 100m, Currency = "CNY",
                Description = "Processing payment", RequestedById = admin.Id,
                BusinessStatus = PaymentBusinessStatus.Processing,
                ApprovalStatus = PaymentApprovalStatus.Approved,
                ExecutionStatus = PaymentExecutionStatus.Processing
            };
            processingPayment.Allocations.Add(new PaymentAllocation { CostObject = costObject, Amount = 100m });
            db.AddRange(project, processingPayment);
            await db.SaveChangesAsync();
            projectId = project.Id;
            processingPaymentId = processingPayment.Id;
        }

        await LoginAsAsync(approverEmail, password);
        var approverHtml = await (await Http.GetAsync($"/ProjectFinance/Index/{projectId}")).Content.ReadAsStringAsync();
        Assert.Contains("Processing Supplier", approverHtml);
        Assert.DoesNotContain($"href=\"/Payments/Details/{processingPaymentId}\"", approverHtml);
        Assert.AreEqual(HttpStatusCode.NotFound, (await Http.GetAsync($"/Payments/Details/{processingPaymentId}")).StatusCode);

        await LoginAsAsync(executorEmail, password);
        var executorHtml = await (await Http.GetAsync($"/ProjectFinance/Index/{projectId}")).Content.ReadAsStringAsync();
        Assert.Contains($"href=\"/Payments/Details/{processingPaymentId}\"", executorHtml);
        Assert.AreEqual(HttpStatusCode.OK, (await Http.GetAsync($"/Payments/Details/{processingPaymentId}")).StatusCode);
    }

    [TestMethod]
    public async Task FinancialViewerCannotUsePermissionToOpenUnrelatedPaymentOrReceiptRoutes()
    {
        const string password = "Test-Password-123";
        var financeEmail = $"dashboard-limited-{Guid.NewGuid():N}@aiursoft.com";
        using (var scope = Server!.Services.CreateScope())
        {
            var userManager = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
            var finance = UserFor(financeEmail, "Limited Dashboard Finance");
            Assert.IsTrue((await userManager.CreateAsync(finance, password)).Succeeded);
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            db.UserClaims.Add(new IdentityUserClaim<string>
            {
                UserId = finance.Id,
                ClaimType = AppPermissions.Type,
                ClaimValue = AppPermissionNames.CanViewProjectFinancials
            });
            await db.SaveChangesAsync();
        }

        await LoginAsAsync(financeEmail, password);
        AssertRedirect(await Http.GetAsync("/Receipts/Index"), "/Error/Code403", exact: false);
        var paymentResponse = await Http.GetAsync("/Payments/Index");
        Assert.AreEqual(HttpStatusCode.OK, paymentResponse.StatusCode);
        Assert.DoesNotContain("Create Payment", await paymentResponse.Content.ReadAsStringAsync());
    }

    private static User UserFor(string email, string displayName) => new()
    {
        UserName = email.Split('@')[0],
        Email = email,
        DisplayName = displayName,
        AvatarRelativePath = User.DefaultAvatarPath
    };
}
