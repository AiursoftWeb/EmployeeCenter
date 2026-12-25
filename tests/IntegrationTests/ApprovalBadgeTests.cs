using Aiursoft.EmployeeCenter.Authorization;
using Aiursoft.EmployeeCenter.Services.Billing;
using System.Net.Http.Headers;
using System.Text.Json;

namespace Aiursoft.EmployeeCenter.Tests.IntegrationTests;

[TestClass]
public class ApprovalBadgeTests : TestBase
{
    private const string Password = "Test-Password-123";

    [TestMethod]
    public async Task PendingCountIsUserSpecificPermissionAwareAndNoStore()
    {
        var manager = await CreateUserAsync("Approval Manager");
        var otherManager = await CreateUserAsync("Other Manager");
        var finance = await CreateUserAsync("Approval Finance", canApproveFinance: true);
        var outsider = await CreateUserAsync("Approval Outsider");
        await SeedTasksAsync(manager.id, otherManager.id);

        var unauthenticated = await SendJsonAsync("/api/approval-counts");
        Assert.AreEqual(HttpStatusCode.Unauthorized, unauthenticated.StatusCode);

        await LoginAsAsync(manager.email, Password);
        await AssertCountAsync(1);
        await LogOffAsync();

        await LoginAsAsync(finance.email, Password);
        await AssertCountAsync(1);
        await LogOffAsync();

        var dualRole = await CreateUserAsync("Approval Dual Role", canApproveFinance: true);
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            AddTask(db, dualRole.id, InvoiceApprovalStepType.ProjectManager, InvoiceApprovalTaskStatus.Pending);
            await db.SaveChangesAsync();
        }
        await LoginAsAsync(dualRole.email, Password);
        await AssertCountAsync(2);
        await LogOffAsync();

        await LoginAsAsync(outsider.email, Password);
        await AssertCountAsync(0);
    }

    [TestMethod]
    public async Task InboxAndCountUseTheSameActionableTaskSet()
    {
        var manager = await CreateUserAsync("Inbox Manager");
        var otherManager = await CreateUserAsync("Inbox Other Manager");
        var (ownApplicationNo, otherApplicationNo) = await SeedTasksAsync(manager.id, otherManager.id);
        await LoginAsAsync(manager.email, Password);

        var countResponse = await SendJsonAsync("/api/approval-counts");
        var count = await ReadBillingCountAsync(countResponse);
        var inboxResponse = await Http.GetAsync("/Billing/Inbox");
        inboxResponse.EnsureSuccessStatusCode();
        var html = await inboxResponse.Content.ReadAsStringAsync();

        Assert.AreEqual(1, count);
        Assert.AreEqual(count, Regex.Matches(html, ">Review</a>").Count);
        StringAssert.Contains(html, ownApplicationNo);
        Assert.DoesNotContain(otherApplicationNo, html);
        StringAssert.Contains(html, "href=\"/Billing/Inbox\"");
        Assert.AreEqual(1, Regex.Matches(html, "scripts/approval-badges(?:\\.[^\"]+)?\\.js|scripts/approval-badges\\.js(?:\\?[^\"]*)?").Count);
    }

    [TestMethod]
    public async Task ProcessingTaskImmediatelyUpdatesCount()
    {
        var manager = await CreateUserAsync("Processing Manager");
        var otherManager = await CreateUserAsync("Processing Other Manager");
        await SeedTasksAsync(manager.id, otherManager.id);
        await LoginAsAsync(manager.email, Password);

        Assert.AreEqual(1, await ReadBillingCountAsync(await SendJsonAsync("/api/approval-counts")));
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var task = await db.InvoiceApprovalTasks.SingleAsync(item =>
                item.AssigneeUserId == manager.id && item.Status == InvoiceApprovalTaskStatus.Pending);
            task.Status = InvoiceApprovalTaskStatus.Approved;
            await db.SaveChangesAsync();
        }
        Assert.AreEqual(0, await ReadBillingCountAsync(await SendJsonAsync("/api/approval-counts")));
    }

    private async Task AssertCountAsync(int expected)
    {
        var response = await SendJsonAsync("/api/approval-counts");
        response.EnsureSuccessStatusCode();
        Assert.AreEqual("application/json", response.Content.Headers.ContentType?.MediaType);
        Assert.IsTrue(response.Headers.CacheControl?.NoStore == true);
        Assert.IsTrue(response.Headers.CacheControl?.NoCache == true);
        Assert.AreEqual(expected, await ReadBillingCountAsync(response));
    }

    private async Task<HttpResponseMessage> SendJsonAsync(string path)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        return await Http.SendAsync(request);
    }

    private static async Task<int> ReadBillingCountAsync(HttpResponseMessage response)
    {
        response.EnsureSuccessStatusCode();
        var json = await response.Content.ReadAsStringAsync();
        using var document = JsonDocument.Parse(json);
        CollectionAssert.AreEquivalent(
            new[] { "billing", "expenses", "purchaseOrders", "payments", "requirements", "leave", "legacyReimbursements", "invoiceConfirmations", "purchaseOrderReturns", "assetCandidates", "supplierInvoices", "supplierPrepayments", "procurementInvoices", "purchaseContracts" },
            document.RootElement.EnumerateObject().Select(property => property.Name).ToArray());
        foreach (var property in document.RootElement.EnumerateObject())
        {
            Assert.AreEqual(JsonValueKind.Number, property.Value.ValueKind);
            Assert.IsTrue(property.Value.TryGetInt32(out var value) && value >= 0);
        }
        return document.RootElement.GetProperty("billing").GetInt32();
    }

    private async Task LogOffAsync()
    {
        var response = await Http.GetAsync("/Account/LogOff");
        Assert.AreEqual(HttpStatusCode.Found, response.StatusCode);
    }

    private async Task<(string id, string email)> CreateUserAsync(
        string displayName,
        bool canApproveFinance = false)
    {
        using var scope = Server!.Services.CreateScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
        var email = $"approval-{Guid.NewGuid():N}@aiursoft.com";
        var user = new User
        {
            UserName = email.Split('@')[0],
            Email = email,
            DisplayName = displayName,
            AvatarRelativePath = User.DefaultAvatarPath
        };
        Assert.IsTrue((await userManager.CreateAsync(user, Password)).Succeeded);
        if (canApproveFinance)
        {
            Assert.IsTrue((await userManager.AddClaimAsync(user,
                new Claim(AppPermissions.Type, AppPermissionNames.CanApproveInvoiceApplications))).Succeeded);
        }
        return (user.Id, email);
    }

    private async Task<(string ownApplicationNo, string otherApplicationNo)> SeedTasksAsync(
        string managerId,
        string otherManagerId)
    {
        using var scope = Server!.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
        var own = AddTask(db, managerId, InvoiceApprovalStepType.ProjectManager, InvoiceApprovalTaskStatus.Pending);
        AddTask(db, managerId, InvoiceApprovalStepType.ProjectManager, InvoiceApprovalTaskStatus.Waiting);
        var other = AddTask(db, otherManagerId, InvoiceApprovalStepType.ProjectManager, InvoiceApprovalTaskStatus.Pending);
        AddTask(db, null, InvoiceApprovalStepType.Finance, InvoiceApprovalTaskStatus.Pending);
        AddTask(db, null, InvoiceApprovalStepType.Finance, InvoiceApprovalTaskStatus.Waiting);
        await db.SaveChangesAsync();
        return (own.InvoiceApplication!.ApplicationNo, other.InvoiceApplication!.ApplicationNo);
    }

    private static InvoiceApprovalTask AddTask(
        EmployeeCenterDbContext db,
        string? assigneeId,
        InvoiceApprovalStepType stepType,
        InvoiceApprovalTaskStatus status)
    {
        var suffix = Guid.NewGuid().ToString("N");
        var adminId = db.Users.Where(user => user.UserName == "admin").Select(user => user.Id).Single();
        var company = new CompanyEntity
        {
            CompanyName = $"Badge company {suffix}",
            EntityCode = $"BADGE-{suffix}",
            CustomerCode = $"BADGE-CUSTOMER-{suffix}",
            CanOwnProjects = true,
            CanBeCustomer = true
        };
        var customer = new Customer
        {
            Code = company.CustomerCode!,
            LegalName = company.CompanyName,
            CompanyEntity = company
        };
        var project = new Project
        {
            Code = $"BD-{suffix}"[..20],
            Name = $"Badge project {suffix}",
            Type = ProjectType.Internal,
            Status = ProjectStatus.Active,
            Customer = customer,
            OwningCompanyEntity = company,
            ManagerId = assigneeId ?? adminId
        };
        var contract = new SalesContract
        {
            ContractNo = $"SC-{suffix}"[..20],
            Name = $"Badge contract {suffix}",
            Project = project,
            SellerCompanyEntity = company,
            Customer = customer,
            ContractAmount = 100m,
            SignedAt = DateTime.UtcNow.Date
        };
        var application = new InvoiceApplication
        {
            ApplicationNo = $"IA-{suffix}"[..20],
            SalesContract = contract,
            ApplicantId = adminId,
            ApplicantDisplayName = "Admin Applicant",
            RequestedAmount = 100m,
            Currency = "CNY",
            RequestedInvoiceDate = DateTime.UtcNow.Date
        };
        var task = new InvoiceApprovalTask
        {
            InvoiceApplication = application,
            StepType = stepType,
            Sequence = stepType == InvoiceApprovalStepType.ProjectManager ? 1 : 2,
            AssigneeUserId = assigneeId,
            RequiredPermission = stepType == InvoiceApprovalStepType.Finance
                ? AppPermissionNames.CanApproveInvoiceApplications
                : null,
            Status = status
        };
        db.InvoiceApprovalTasks.Add(task);
        return task;
    }
}
