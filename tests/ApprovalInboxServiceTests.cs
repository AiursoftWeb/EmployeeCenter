using Aiursoft.EmployeeCenter.Authorization;
using Aiursoft.EmployeeCenter.Services.Billing;
using Aiursoft.EmployeeCenter.Sqlite;
using Microsoft.Data.Sqlite;

namespace Aiursoft.EmployeeCenter.Tests;

[TestClass]
public class ApprovalInboxServiceTests
{
    private SqliteConnection _connection = null!;
    private SqliteContext _db = null!;
    private ApprovalInboxService _service = null!;
    private InvoiceApprovalTask _ownProjectTask = null!;
    private InvoiceApprovalTask _financeTask = null!;

    [TestInitialize]
    public async Task Initialize()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        await _connection.OpenAsync();
        _db = new SqliteContext(new DbContextOptionsBuilder<SqliteContext>().UseSqlite(_connection).Options);
        await _db.Database.EnsureCreatedAsync();
        _db.Users.AddRange(
            CreateUser("own-manager"),
            CreateUser("other-manager"),
            CreateUser("billing-applicant"));
        await _db.SaveChangesAsync();

        AddTask("own-manager", InvoiceApprovalStepType.ProjectManager, InvoiceApprovalTaskStatus.Waiting);
        _ownProjectTask = AddTask("own-manager", InvoiceApprovalStepType.ProjectManager, InvoiceApprovalTaskStatus.Pending);
        AddTask("other-manager", InvoiceApprovalStepType.ProjectManager, InvoiceApprovalTaskStatus.Pending);
        _financeTask = AddTask(null, InvoiceApprovalStepType.Finance, InvoiceApprovalTaskStatus.Pending);
        AddTask(null, InvoiceApprovalStepType.Finance, InvoiceApprovalTaskStatus.Pending, "SomeOtherPermission");
        AddTask(null, InvoiceApprovalStepType.Finance, InvoiceApprovalTaskStatus.Waiting);
        AddTask("own-manager", InvoiceApprovalStepType.ProjectManager, InvoiceApprovalTaskStatus.Approved);
        AddTask("own-manager", InvoiceApprovalStepType.ProjectManager, InvoiceApprovalTaskStatus.Cancelled);
        AddTask("billing-applicant", InvoiceApprovalStepType.ProjectManager, InvoiceApprovalTaskStatus.Pending);
        await _db.SaveChangesAsync();

        _service = new ApprovalInboxService(_db);
    }

    [TestCleanup]
    public async Task Cleanup()
    {
        await _db.DisposeAsync();
        await _connection.DisposeAsync();
    }

    [TestMethod]
    public async Task ProjectManagerOnlySeesOwnPendingTask()
    {
        var tasks = await _service.GetActionableBillingTasksAsync("own-manager", false);

        Assert.HasCount(1, tasks);
        Assert.AreEqual(_ownProjectTask.Id, tasks[0].Id);
        Assert.IsNotNull(tasks[0].InvoiceApplication?.SalesContract);
        Assert.AreEqual(1, await _service.GetActionableBillingCountAsync("own-manager", false));
        Assert.AreEqual(0, await _service.GetActionableBillingCountAsync("outsider", false));
        Assert.AreEqual(0, await _service.GetActionableBillingCountAsync("billing-applicant", false));
    }

    [TestMethod]
    public async Task FinancePermissionIncludesAllPendingFinanceTasksOnly()
    {
        Assert.AreEqual(0, await _service.GetActionableBillingCountAsync("finance", false));
        Assert.AreEqual(1, await _service.GetActionableBillingCountAsync("finance", true));
    }

    [TestMethod]
    public async Task UserWithManagerAssignmentAndFinancePermissionCountsEachTaskOnce()
    {
        var tasks = await _service.GetActionableBillingTasksAsync("own-manager", true);

        Assert.HasCount(2, tasks);
        Assert.AreEqual(2, tasks.Select(task => task.Id).Distinct().Count());
        CollectionAssert.AreEquivalent(
            new[] { _ownProjectTask.Id, _financeTask.Id },
            tasks.Select(task => task.Id).ToArray());
        Assert.AreEqual(tasks.Count, await _service.GetActionableBillingCountAsync("own-manager", true));
    }

    [TestMethod]
    public async Task ProcessedTaskDropsOutOfCount()
    {
        Assert.AreEqual(1, await _service.GetActionableBillingCountAsync("own-manager", false));
        _ownProjectTask.Status = InvoiceApprovalTaskStatus.Approved;
        await _db.SaveChangesAsync();

        Assert.AreEqual(0, await _service.GetActionableBillingCountAsync("own-manager", false));
    }

    private static User CreateUser(string id) => new()
    {
        Id = id,
        UserName = id,
        Email = $"{id}@example.com",
        DisplayName = id,
        AvatarRelativePath = User.DefaultAvatarPath
    };

    private InvoiceApprovalTask AddTask(
        string? assigneeId,
        InvoiceApprovalStepType stepType,
        InvoiceApprovalTaskStatus status,
        string? requiredPermission = null)
    {
        var suffix = Guid.NewGuid().ToString("N");
        var company = new CompanyEntity
        {
            CompanyName = $"Approval company {suffix}",
            EntityCode = $"APPROVAL-{suffix}",
            CustomerCode = $"CUSTOMER-{suffix}",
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
            Code = $"AP-{suffix}"[..20],
            Name = $"Approval project {suffix}",
            Type = ProjectType.Internal,
            Status = ProjectStatus.Active,
            Customer = customer,
            OwningCompanyEntity = company
        };
        var contract = new SalesContract
        {
            ContractNo = $"SC-{suffix}"[..20],
            Name = $"Approval contract {suffix}",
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
            ApplicantId = "billing-applicant",
            ApplicantDisplayName = "Applicant",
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
                ? requiredPermission ?? AppPermissionNames.CanApproveInvoiceApplications
                : null,
            Status = status
        };
        _db.InvoiceApprovalTasks.Add(task);
        return task;
    }
}
