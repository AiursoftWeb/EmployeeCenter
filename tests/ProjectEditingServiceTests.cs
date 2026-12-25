using Aiursoft.EmployeeCenter.Models.ProjectManagementViewModels;
using Aiursoft.EmployeeCenter.Services.Auditing;
using Aiursoft.EmployeeCenter.Services.Messaging;
using Aiursoft.EmployeeCenter.Services.ProjectManagement;
using Aiursoft.EmployeeCenter.Sqlite;
using Microsoft.Data.Sqlite;

namespace Aiursoft.EmployeeCenter.Tests;

[TestClass]
public class ProjectEditingServiceTests
{
    private SqliteConnection _connection = null!;
    private SqliteContext _db = null!;
    private ProjectApplicationService _service = null!;
    private ProjectQueryService _query = null!;
    private User _creator = null!;
    private User _newManager = null!;
    private Customer _customer = null!;
    private Customer _otherCustomer = null!;
    private CompanyEntity _owner = null!;
    private CompanyEntity _otherOwner = null!;
    private Project _project = null!;

    [TestInitialize]
    public async Task Initialize()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        await _connection.OpenAsync();
        var options = new DbContextOptionsBuilder<SqliteContext>().UseSqlite(_connection).Options;
        _db = new SqliteContext(options);
        await _db.Database.EnsureCreatedAsync();

        _creator = User("project-creator", "Project Creator");
        _newManager = User("new-manager", "New Manager");
        _owner = Company("Owner", "OWNER", canOwn: true);
        _otherOwner = Company("Other Owner", "OTHER-OWNER", canOwn: true);
        _customer = Customer("Customer", "CUSTOMER");
        _otherCustomer = Customer("Other Customer", "OTHER-CUSTOMER");
        _project = new Project
        {
            Code = "PRJ-EDIT-0001",
            Name = "Original Project",
            Type = ProjectType.Internal,
            Status = ProjectStatus.Active,
            Customer = _customer,
            OwningCompanyEntity = _owner,
            Manager = _creator,
            CreatedById = _creator.Id,
            Currency = "CNY",
            BudgetAmount = 100,
            PlannedStartDate = new DateTime(2026, 1, 1),
            CostObject = new CostObject
            {
                Code = "PRJ-EDIT-0001",
                Name = "Original Project",
                CompanyEntity = _owner,
                Currency = "CNY"
            }
        };
        _project.Members.Add(new ProjectMember
        {
            User = _creator,
            UserDisplayName = _creator.DisplayName,
            Role = ProjectMemberRole.Manager
        });
        _db.AddRange(_creator, _newManager, _otherOwner, _otherCustomer, _project,
            new CurrencyDefinition { Code = "CNY", Name = "Chinese Yuan", Symbol = "¥", DecimalPlaces = 2 },
            new CurrencyDefinition { Code = "USD", Name = "US Dollar", Symbol = "$", DecimalPlaces = 2 });
        await _db.SaveChangesAsync();

        _query = new ProjectQueryService(_db);
        _service = new ProjectApplicationService(
            _db,
            new DocumentSequenceService(_db),
            _query,
            new ProjectNodePolicyService(_db),
            new AuditService(_db),
            new OutboxService(_db),
            new Aiursoft.EmployeeCenter.Services.Currencies.CurrencyService(_db));
    }

    [TestCleanup]
    public async Task Cleanup()
    {
        await _db.DisposeAsync();
        await _connection.DisposeAsync();
    }

    [TestMethod]
    public async Task ActiveOperationalFieldsAndManagerCanBeUpdated()
    {
        var model = Model();
        model.Name = "Renamed Project";
        model.Description = "Updated description";
        model.ManagerId = _newManager.Id;
        model.PlannedStartDate = new DateTime(2026, 2, 1);
        model.PlannedEndDate = new DateTime(2026, 3, 1);

        await _service.UpdateAsync(model, _creator);

        _db.ChangeTracker.Clear();
        var project = await _db.Projects.Include(item => item.CostObject).Include(item => item.Members)
            .SingleAsync(item => item.Id == _project.Id);
        Assert.AreEqual("Renamed Project", project.Name);
        Assert.AreEqual("Renamed Project", project.CostObject!.Name);
        Assert.AreEqual(_newManager.Id, project.ManagerId);
        var managers = project.Members.Where(item => item.IsActive && item.Role == ProjectMemberRole.Manager).ToList();
        Assert.HasCount(1, managers);
        Assert.AreEqual(_newManager.Id, managers.Single().UserId);
        var oldManager = project.Members.Single(item => item.UserId == _creator.Id);
        Assert.IsFalse(oldManager.IsActive);
        Assert.AreEqual(ProjectMemberRole.Member, oldManager.Role);
        Assert.IsNotNull(oldManager.LeftAt);
        Assert.IsTrue(await _db.AuditEntries.AnyAsync(item => item.Action == "ProjectUpdated"));
        Assert.IsTrue(await _db.OutboxMessages.AnyAsync(item => item.Type == "ProjectUpdated"));
    }

    [TestMethod]
    public async Task ActiveTypeAndInitialBudgetChangesAreRejected()
    {
        var typeChange = Model();
        typeChange.Type = ProjectType.Custom;
        var typeError = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => _service.UpdateAsync(typeChange, _creator));
        StringAssert.Contains(typeError.Message, "Project Type");

        var budgetChange = Model();
        budgetChange.BudgetAmount++;
        var budgetError = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => _service.UpdateAsync(budgetChange, _creator));
        StringAssert.Contains(budgetError.Message, "Initial Budget");

        _db.ChangeTracker.Clear();
        var unchanged = await _db.Projects.SingleAsync(item => item.Id == _project.Id);
        Assert.AreEqual(ProjectType.Internal, unchanged.Type);
        Assert.AreEqual(100m, unchanged.BudgetAmount);
    }

    [TestMethod]
    public async Task ActiveStructuralFieldsCanChangeBeforeDownstreamBusiness()
    {
        var model = Model();
        model.CustomerId = _otherCustomer.Id;
        model.OwningCompanyEntityId = _otherOwner.Id;
        model.Currency = "usd";

        await _service.UpdateAsync(model, _creator);

        _db.ChangeTracker.Clear();
        var project = await _db.Projects.Include(item => item.CostObject).SingleAsync(item => item.Id == _project.Id);
        Assert.AreEqual(_otherCustomer.Id, project.CustomerId);
        Assert.AreEqual(_otherOwner.Id, project.OwningCompanyEntityId);
        Assert.AreEqual("USD", project.Currency);
        Assert.AreEqual(_otherOwner.Id, project.CostObject!.CompanyEntityId);
        Assert.AreEqual("USD", project.CostObject.Currency);
    }

    [TestMethod]
    [DataRow("budget")]
    [DataRow("sales")]
    [DataRow("expense")]
    [DataRow("procurement")]
    [DataRow("payment")]
    public async Task RepresentativeDownstreamBusinessLocksStructuralFields(string category)
    {
        await AddDownstreamAsync(category);
        Assert.IsTrue(await _query.HasDownstreamBusinessDataAsync(_project.Id));

        var model = Model();
        model.CustomerId = _otherCustomer.Id;
        model.OwningCompanyEntityId = _otherOwner.Id;
        model.Currency = "USD";
        var error = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => _service.UpdateAsync(model, _creator));
        StringAssert.Contains(error.Message, "Customer");
        StringAssert.Contains(error.Message, "Owning Company");
        StringAssert.Contains(error.Message, "Currency");

        _db.ChangeTracker.Clear();
        var unchanged = await _db.Projects.Include(item => item.CostObject).SingleAsync(item => item.Id == _project.Id);
        Assert.AreEqual(_customer.Id, unchanged.CustomerId);
        Assert.AreEqual(_owner.Id, unchanged.OwningCompanyEntityId);
        Assert.AreEqual("CNY", unchanged.Currency);
        Assert.AreEqual(_owner.Id, unchanged.CostObject!.CompanyEntityId);
    }

    [TestMethod]
    public async Task UnchangedInactiveStructuralValuesPermitOperationalEdit()
    {
        _db.ProjectBudgets.Add(new ProjectBudget
        {
            ProjectId = _project.Id,
            Amount = 100,
            Currency = "CNY",
            EffectiveFrom = DateTime.UtcNow
        });
        _customer.IsActive = false;
        _customer.CompanyEntity!.IsActive = false;
        _owner.IsActive = false;
        _owner.CanOwnProjects = false;
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        var model = Model();
        model.Name = "Operational Rename";
        await _service.UpdateAsync(model, _creator);

        _db.ChangeTracker.Clear();
        var project = await _db.Projects.SingleAsync(item => item.Id == _project.Id);
        Assert.AreEqual("Operational Rename", project.Name);
        Assert.AreEqual(_customer.Id, project.CustomerId);
        Assert.AreEqual(_owner.Id, project.OwningCompanyEntityId);
    }

    [TestMethod]
    [DataRow(ProjectStatus.Closed)]
    [DataRow(ProjectStatus.Cancelled)]
    public async Task TerminalProjectsCannotBeUpdated(ProjectStatus status)
    {
        _project.Status = status;
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();
        var model = Model();
        model.Name = "Forbidden Rename";

        var error = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => _service.UpdateAsync(model, _creator));
        StringAssert.Contains(error.Message, "cannot be edited");
        Assert.IsFalse(await _query.CanEditAsync(_project.Id, _creator.Id, true));
    }

    [TestMethod]
    public async Task StaleVersionIsRejected()
    {
        var model = Model();
        model.Version--;
        await Assert.ThrowsExactlyAsync<DbUpdateConcurrencyException>(
            () => _service.UpdateAsync(model, _creator));
    }

    [TestMethod]
    public async Task OrdinaryMemberCannotEditButCreatorManagerAndAdminCan()
    {
        var member = User("ordinary-member", "Ordinary Member");
        _project.Members.Add(new ProjectMember { User = member, UserDisplayName = member.DisplayName });
        _db.Users.Add(member);
        await _db.SaveChangesAsync();

        Assert.IsFalse(await _query.CanEditAsync(_project.Id, member.Id, false));
        Assert.IsTrue(await _query.CanEditAsync(_project.Id, _creator.Id, false));
        Assert.IsTrue(await _query.CanEditAsync(_project.Id, "some-admin", true));
    }

    private ProjectEditorViewModel Model() => new()
    {
        Id = _project.Id,
        Version = _db.Projects.AsNoTracking().Where(item => item.Id == _project.Id).Select(item => item.Version).Single(),
        Status = _project.Status,
        Name = _project.Name,
        Type = _project.Type,
        CustomerId = _project.CustomerId,
        OwningCompanyEntityId = _project.OwningCompanyEntityId,
        ManagerId = _project.ManagerId,
        Currency = _project.Currency,
        BudgetAmount = _project.BudgetAmount,
        PlannedStartDate = _project.PlannedStartDate,
        PlannedEndDate = _project.PlannedEndDate,
        Description = _project.Description
    };

    private async Task AddDownstreamAsync(string category)
    {
        switch (category)
        {
            case "budget":
                _db.ProjectBudgets.Add(new ProjectBudget
                {
                    ProjectId = _project.Id,
                    Amount = 100,
                    Currency = "CNY",
                    EffectiveFrom = DateTime.UtcNow
                });
                break;
            case "sales":
                _db.SalesContracts.Add(new SalesContract
                {
                    ContractNo = "SALE-1",
                    Name = "Sale",
                    ProjectId = _project.Id,
                    SellerCompanyEntityId = _owner.Id,
                    CustomerId = _customer.Id,
                    Currency = "CNY",
                    ContractAmount = 100,
                    SignedAt = DateTime.UtcNow
                });
                break;
            case "expense":
                var claim = new ExpenseClaim
                {
                    ClaimNo = "EXP-1",
                    SubmitterId = _creator.Id,
                    SubmitterDisplayName = _creator.DisplayName,
                    CompanyEntityId = _owner.Id,
                    Title = "Expense",
                    ClaimCurrency = "CNY"
                };
                var item = new ExpenseItem
                {
                    Sequence = 1,
                    ExpenseDate = DateTime.UtcNow,
                    CategoryCode = "TRAVEL",
                    Description = "Travel",
                    OriginalAmount = 10,
                    OriginalCurrency = "CNY",
                    ReimbursableAmount = 10
                };
                item.CostObjectId = _project.CostObject!.Id;
                claim.Items.Add(item);
                _db.ExpenseClaims.Add(claim);
                break;
            case "procurement":
                var supplier = new Supplier { Code = "SUP-1", LegalName = "Supplier" };
                var order = new PurchaseOrder
                {
                    OrderNo = "PO-1",
                    BuyerCompanyEntityId = _owner.Id,
                    Supplier = supplier,
                    Currency = "CNY",
                    RequestedById = _creator.Id,
                    RequestedByDisplayName = _creator.DisplayName
                };
                var line = new PurchaseOrderLine
                {
                    Sequence = 1,
                    Description = "Service",
                    Quantity = 1,
                    UnitPrice = 10,
                    GrossAmount = 10
                };
                line.Allocations.Add(new PurchaseOrderAllocation
                {
                    CostObjectId = _project.CostObject!.Id,
                    Amount = 10
                });
                order.Lines.Add(line);
                _db.PurchaseOrders.Add(order);
                break;
            case "payment":
                var payment = new Payment
                {
                    PaymentNo = "PAY-1",
                    CompanyEntityId = _owner.Id,
                    Amount = 10,
                    Currency = "CNY",
                    RequestedById = _creator.Id
                };
                payment.Allocations.Add(new PaymentAllocation
                {
                    CostObjectId = _project.CostObject!.Id,
                    Amount = 10
                });
                _db.Payments.Add(payment);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(category));
        }
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();
    }

    private static User User(string id, string displayName) => new()
    {
        Id = id,
        UserName = id,
        DisplayName = displayName,
        AvatarRelativePath = Aiursoft.EmployeeCenter.Entities.User.DefaultAvatarPath
    };

    private static CompanyEntity Company(string name, string code, bool canOwn = false, bool canCustomer = false) => new()
    {
        CompanyName = name,
        EntityCode = code,
        CustomerCode = canCustomer ? code : null,
        CanOwnProjects = canOwn,
        CanBeCustomer = canCustomer,
        IsActive = true
    };

    private static Customer Customer(string name, string code) => new()
    {
        Code = code,
        LegalName = name,
        CompanyEntity = Company(name, $"{code}-ENTITY", canCustomer: true)
    };
}
