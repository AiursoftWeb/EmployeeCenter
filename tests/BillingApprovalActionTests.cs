using System.ComponentModel.DataAnnotations;
using Aiursoft.EmployeeCenter.Models.BillingViewModels;
using Aiursoft.EmployeeCenter.Services.Auditing;
using Aiursoft.EmployeeCenter.Services.Billing;
using Aiursoft.EmployeeCenter.Services.Messaging;
using Aiursoft.EmployeeCenter.Services.ProjectManagement;
using Aiursoft.EmployeeCenter.Sqlite;
using Microsoft.Data.Sqlite;

namespace Aiursoft.EmployeeCenter.Tests;

[TestClass]
public class BillingApprovalActionTests
{
    private SqliteConnection _connection = null!;
    private SqliteContext _db = null!;
    private BillingService _service = null!;
    private User _applicant = null!;
    private User _manager = null!;
    private User _finance = null!;
    private SalesContract _contract = null!;

    [TestInitialize]
    public async Task Initialize()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        await _connection.OpenAsync();
        _db = new SqliteContext(new DbContextOptionsBuilder<SqliteContext>().UseSqlite(_connection).Options);
        await _db.Database.EnsureCreatedAsync();
        _applicant = User("approval-applicant", "Approval Applicant");
        _manager = User("approval-manager", "Approval Manager");
        _finance = User("approval-finance", "Approval Finance");
        var company = new CompanyEntity { CompanyName = "Approval Seller", EntityCode = "APPROVAL-SELLER", CanOwnProjects = true };
        var customerCompany = new CompanyEntity { CompanyName = "Approval Customer", EntityCode = "APPROVAL-CUSTOMER", CustomerCode = "APPROVAL-CUSTOMER", CanBeCustomer = true };
        var customer = new Customer { Code = "APPROVAL-CUSTOMER", LegalName = "Approval Customer", CompanyEntity = customerCompany };
        var project = new Project { Code = "APPROVAL-PROJECT", Name = "Approval Project", Type = ProjectType.Internal, Status = ProjectStatus.Active, Customer = customer, OwningCompanyEntity = company, ManagerId = _manager.Id };
        project.Members.Add(new ProjectMember { UserId = _applicant.Id, UserDisplayName = _applicant.DisplayName, Role = ProjectMemberRole.Member });
        _db.AddRange(_applicant, _manager, _finance, project, new CurrencyDefinition { Code = "CNY", Name = "Chinese Yuan", Symbol = "¥", DecimalPlaces = 2 });
        await _db.SaveChangesAsync();
        _service = new BillingService(_db, new DocumentSequenceService(_db), new AuditService(_db), new OutboxService(_db), new Aiursoft.EmployeeCenter.Services.Currencies.CurrencyService(_db));
        _contract = await _service.CreateContractAsync("APPROVAL-CONTRACT", "Approval Contract", project.Id, company.Id, customer.Id, null, "CNY", 1000m, 0m, true, null, null, DateTime.UtcNow.Date, null, _manager.Id, _finance, true);
        await _service.AddInvoicePlanAsync(_contract.Id, "Approval stage", null, 1000m, DateTime.UtcNow.Date, null, null, _finance);
        _db.ChangeTracker.Clear();
        _contract = await _db.SalesContracts.SingleAsync();
        await _service.ActivateContractAsync(_contract.Id, _contract.Version, _finance);
    }

    [TestCleanup]
    public async Task Cleanup()
    {
        await _db.DisposeAsync();
        await _connection.DisposeAsync();
    }

    [TestMethod]
    public void ViewModelEnforcesConditionalApprovalContract()
    {
        AssertValid(new InvoiceApprovalActionViewModel { TaskId = 1, Action = InvoiceApprovalTaskStatus.Approved });
        AssertInvalid(new InvoiceApprovalActionViewModel { TaskId = 1, Action = InvoiceApprovalTaskStatus.Returned, Comment = "  " });
        AssertValid(new InvoiceApprovalActionViewModel { TaskId = 1, Action = InvoiceApprovalTaskStatus.Returned, Comment = "Please revise" });
        AssertInvalid(new InvoiceApprovalActionViewModel { TaskId = 1, Action = InvoiceApprovalTaskStatus.Rejected, Comment = "Permanent reason" });
        AssertValid(new InvoiceApprovalActionViewModel { TaskId = 1, Action = InvoiceApprovalTaskStatus.Rejected, Comment = "Permanent reason", PermanentRejectConfirmed = true });
        AssertInvalid(new InvoiceApprovalActionViewModel { TaskId = 1, Action = InvoiceApprovalTaskStatus.Approved, PermanentRejectConfirmed = true });
        AssertInvalid(new InvoiceApprovalActionViewModel { TaskId = 1, Action = InvoiceApprovalTaskStatus.Pending });
        AssertInvalid(new InvoiceApprovalActionViewModel { TaskId = 1, Action = InvoiceApprovalTaskStatus.Approved, Comment = new string('x', 501) });
    }

    [TestMethod]
    public async Task ServiceRejectsUnconfirmedPermanentRejectWithoutChangingState()
    {
        var (applicationId, taskId) = await PendingApplicationAsync();
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _service.ActOnApplicationAsync(
            taskId, InvoiceApprovalTaskStatus.Rejected, "Permanent reason", _manager, false, false));
        _db.ChangeTracker.Clear();
        Assert.AreEqual(InvoiceApplicationBusinessStatus.ProjectApproval, (await _db.InvoiceApplications.FindAsync(applicationId))?.BusinessStatus);
        Assert.AreEqual(InvoiceApprovalTaskStatus.Pending, (await _db.InvoiceApprovalTasks.FindAsync(taskId))?.Status);
    }

    [TestMethod]
    public async Task ServiceEnforcesReasonsAndAllowsBlankApprovalComment()
    {
        var (_, taskId) = await PendingApplicationAsync();
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _service.ActOnApplicationAsync(
            taskId, InvoiceApprovalTaskStatus.Returned, " \n ", _manager, false, false));
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _service.ActOnApplicationAsync(
            taskId, InvoiceApprovalTaskStatus.Rejected, "reason", _manager, false, false));
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _service.ActOnApplicationAsync(
            taskId, InvoiceApprovalTaskStatus.Approved, new string('x', 501), _manager, false, false));

        await _service.ActOnApplicationAsync(taskId, InvoiceApprovalTaskStatus.Approved, " ", _manager, false, false);
        _db.ChangeTracker.Clear();
        var task = await _db.InvoiceApprovalTasks.FindAsync(taskId);
        Assert.AreEqual(InvoiceApprovalTaskStatus.Approved, task?.Status);
        Assert.IsNull(task?.Comment);
    }

    [TestMethod]
    public async Task ConfirmedPermanentRejectPersistsEvidenceAndCancelsRemainingTasks()
    {
        var (applicationId, taskId) = await PendingApplicationAsync();
        await _service.ActOnApplicationAsync(taskId, InvoiceApprovalTaskStatus.Rejected, "Not billable", _manager, false, true);
        _db.ChangeTracker.Clear();
        var application = await _db.InvoiceApplications.Include(item => item.ApprovalTasks).SingleAsync(item => item.Id == applicationId);
        Assert.AreEqual(InvoiceApplicationBusinessStatus.Rejected, application.BusinessStatus);
        Assert.AreEqual(InvoiceApprovalTaskStatus.Cancelled, application.ApprovalTasks.Single(task => task.Id != taskId).Status);
        var audit = await _db.AuditEntries.SingleAsync(item => item.TargetId == applicationId.ToString() && item.Action == "TaskRejected");
        var outbox = await _db.OutboxMessages.SingleAsync(item => item.Type == "InvoiceApprovalTaskActed");
        StringAssert.Contains(audit.MetadataJson!, "\"PermanentRejectConfirmed\":true");
        StringAssert.Contains(outbox.PayloadJson, "\"PermanentRejectConfirmed\":true");
    }

    [TestMethod]
    public async Task ServiceRejectsUnexpectedRejectConfirmationOnOtherActions()
    {
        var (_, taskId) = await PendingApplicationAsync();
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _service.ActOnApplicationAsync(
            taskId, InvoiceApprovalTaskStatus.Approved, null, _manager, false, true));
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _service.ActOnApplicationAsync(
            taskId, InvoiceApprovalTaskStatus.Returned, "Return reason", _manager, false, true));
    }

    private async Task<(Guid ApplicationId, long TaskId)> PendingApplicationAsync()
    {
        _db.ChangeTracker.Clear();
        var application = await _service.CreateApplicationDraftAsync(_contract.Id, null, 100m, DateTime.UtcNow.Date, null, _applicant);
        await _service.SubmitApplicationAsync(application.Id, application.Version, _applicant);
        _db.ChangeTracker.Clear();
        var taskId = await _db.InvoiceApprovalTasks.Where(task => task.InvoiceApplicationId == application.Id && task.StepType == InvoiceApprovalStepType.ProjectManager).Select(task => task.Id).SingleAsync();
        return (application.Id, taskId);
    }

    private static void AssertValid(InvoiceApprovalActionViewModel model) => Assert.HasCount(0, Validate(model));
    private static void AssertInvalid(InvoiceApprovalActionViewModel model) => Assert.IsGreaterThan(0, Validate(model).Count);
    private static List<ValidationResult> Validate(InvoiceApprovalActionViewModel model)
    {
        var results = new List<ValidationResult>();
        Validator.TryValidateObject(model, new ValidationContext(model), results, true);
        return results;
    }

    private static User User(string id, string name) => new() { Id = id, UserName = id, DisplayName = name, AvatarRelativePath = Aiursoft.EmployeeCenter.Entities.User.DefaultAvatarPath };
}
