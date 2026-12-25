using Aiursoft.EmployeeCenter.Models.ProjectManagementViewModels;
using Aiursoft.EmployeeCenter.Services.Auditing;
using Aiursoft.EmployeeCenter.Services.Messaging;
using Aiursoft.EmployeeCenter.Services.ProjectManagement;
using Aiursoft.EmployeeCenter.Sqlite;
using Microsoft.Data.Sqlite;

namespace Aiursoft.EmployeeCenter.Tests;

[TestClass]
public class ProjectNodeManagementServiceTests
{
    private SqliteConnection _connection = null!;
    private DbContextOptions<SqliteContext> _options = null!;
    private SqliteContext _db = null!;
    private ProjectApplicationService _service = null!;
    private User _actor = null!;
    private Project _project = null!;

    [TestInitialize]
    public async Task Initialize()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        await _connection.OpenAsync();
        _options = new DbContextOptionsBuilder<SqliteContext>().UseSqlite(_connection).Options;
        _db = new SqliteContext(_options);
        await _db.Database.EnsureCreatedAsync();
        _actor = User("node-admin", "Node Admin");
        var company = new CompanyEntity
        {
            CompanyName = "Node Company",
            EntityCode = "NODE-COMPANY",
            CustomerCode = "NODE-CUSTOMER",
            CanOwnProjects = true,
            CanBeCustomer = true,
            IsActive = true
        };
        var customer = new Customer
        {
            Code = company.CustomerCode,
            LegalName = company.CompanyName,
            CompanyEntity = company
        };
        _project = new Project
        {
            Code = "PRJ-NODE-0001",
            Name = "Node Project",
            Type = ProjectType.Internal,
            Status = ProjectStatus.Active,
            Customer = customer,
            OwningCompanyEntity = company,
            Manager = _actor,
            CreatedById = _actor.Id,
            PlannedStartDate = new DateTime(2026, 1, 1)
        };
        _db.AddRange(_actor, _project);
        await _db.SaveChangesAsync();
        _service = Service(_db);
    }

    [TestCleanup]
    public async Task Cleanup()
    {
        await _db.DisposeAsync();
        await _connection.DisposeAsync();
    }

    [TestMethod]
    public async Task TenPlusThirtyPlusSixtyFiveRejectsOverflow()
    {
        await AddAsync(10m, "Ten");
        await AddAsync(30m, "Thirty");

        var error = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => AddAsync(65m, "Sixty five"));

        StringAssert.Contains(error.Message, "105.00%");
        Assert.AreEqual(40m, await EffectiveTotalAsync());
        Assert.HasCount(2, await _db.ProjectNodes.ToListAsync());
    }

    [TestMethod]
    public async Task ExactlyOneHundredAcceptedAndAdditionalPositiveRejected()
    {
        await AddAsync(40m, "Forty");
        await AddAsync(60m, "Sixty");
        Assert.AreEqual(100m, await EffectiveTotalAsync());

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => AddAsync(0.01m, "Overflow"));
        Assert.AreEqual(100m, await EffectiveTotalAsync());
    }

    [TestMethod]
    public async Task CancelledAndSkippedNodesDoNotCount()
    {
        _db.ProjectNodes.AddRange(
            Node("Cancelled", 80m, 1, ProjectNodeStatus.Cancelled),
            Node("Skipped", 70m, 2, ProjectNodeStatus.Skipped));
        await _db.SaveChangesAsync();

        await AddAsync(100m, "Effective");

        Assert.AreEqual(100m, await EffectiveTotalAsync());
    }

    [TestMethod]
    public async Task LegacyOverAllocationMayOnlyMoveDownUntilValid()
    {
        var ten = Node("Ten", 10m, 1);
        var thirty = Node("Thirty", 30m, 2);
        var sixtyFive = Node("Sixty five", 65m, 3, ProjectNodeStatus.InProgress);
        sixtyFive.CompletionPercentage = 25m;
        sixtyFive.ActualStartDate = new DateTime(2026, 2, 1);
        sixtyFive.CompletionCondition = "Preserve this condition";
        _db.ProjectNodes.AddRange(ten, thirty, sixtyFive);
        await _db.SaveChangesAsync();

        await _service.EditNodeAsync(Edit(sixtyFive, 63m), _actor);
        Assert.AreEqual(103m, await EffectiveTotalAsync());
        sixtyFive = await ReloadNodeAsync(sixtyFive.Id);
        Assert.AreEqual(ProjectNodeStatus.InProgress, sixtyFive.Status);
        Assert.AreEqual(25m, sixtyFive.CompletionPercentage);
        Assert.AreEqual(new DateTime(2026, 2, 1), sixtyFive.ActualStartDate);
        Assert.AreEqual("Preserve this condition", sixtyFive.CompletionCondition);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => _service.EditNodeAsync(Edit(sixtyFive, 64m), _actor));

        sixtyFive = await ReloadNodeAsync(sixtyFive.Id);
        await _service.EditNodeAsync(Edit(sixtyFive, 60m), _actor);
        Assert.AreEqual(100m, await EffectiveTotalAsync());
        Assert.IsTrue(await _db.AuditEntries.AnyAsync(item => item.Action == "NodeUpdated"));
        Assert.IsTrue(await _db.OutboxMessages.AnyAsync(item => item.Type == "ProjectNodeUpdated"));
    }

    [TestMethod]
    public async Task EditFromValidToOverflowIsRejected()
    {
        var first = Node("First", 60m, 1);
        var second = Node("Second", 40m, 2);
        _db.ProjectNodes.AddRange(first, second);
        await _db.SaveChangesAsync();

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => _service.EditNodeAsync(Edit(second, 41m), _actor));

        Assert.AreEqual(100m, await EffectiveTotalAsync());
    }

    [TestMethod]
    public async Task StaleNodeVersionIsRejected()
    {
        var node = Node("Versioned", 20m, 1);
        _db.ProjectNodes.Add(node);
        await _db.SaveChangesAsync();
        var model = Edit(node, 10m);
        model.Version--;

        await Assert.ThrowsExactlyAsync<DbUpdateConcurrencyException>(
            () => _service.EditNodeAsync(model, _actor));
        Assert.AreEqual(20m, await EffectiveTotalAsync());
    }

    [TestMethod]
    public async Task InMemoryFallbackIncrementsProjectVersion()
    {
        var options = new DbContextOptionsBuilder<Aiursoft.EmployeeCenter.InMemory.InMemoryContext>()
            .UseInMemoryDatabase($"node-version-{Guid.NewGuid():N}")
            .Options;
        await using var context = new Aiursoft.EmployeeCenter.InMemory.InMemoryContext(options);
        var actor = User("memory-node-admin", "Memory Node Admin");
        var company = new CompanyEntity
        {
            CompanyName = "Memory Company",
            EntityCode = "MEMORY-COMPANY",
            CustomerCode = "MEMORY-CUSTOMER",
            CanBeCustomer = true,
            IsActive = true
        };
        var project = new Project
        {
            Code = "PRJ-MEM-NODE",
            Name = "Memory Node Project",
            Type = ProjectType.Internal,
            Status = ProjectStatus.Active,
            Customer = new Customer { Code = company.CustomerCode, LegalName = company.CompanyName, CompanyEntity = company }
        };
        context.AddRange(actor, project);
        await context.SaveChangesAsync();
        var originalVersion = project.Version;

        await Service(context).AddNodeAsync(project.Id, Add("Memory node", 10m), actor);

        Assert.AreEqual(originalVersion + 1, project.Version);
    }

    [TestMethod]
    public async Task UnreferencedDeleteSucceedsAndReleasesWeightWithoutRenumbering()
    {
        var first = Node("First", 30m, 1);
        var second = Node("Second", 50m, 2);
        _db.ProjectNodes.AddRange(first, second);
        await _db.SaveChangesAsync();

        await _service.DeleteNodeAsync(_project.Id, first.Id, first.Version, _actor);

        Assert.AreEqual(50m, await EffectiveTotalAsync());
        Assert.AreEqual(2, (await _db.ProjectNodes.SingleAsync()).Sequence);
        Assert.IsTrue(await _db.AuditEntries.AnyAsync(item => item.Action == "NodeDeleted"));
        Assert.IsTrue(await _db.OutboxMessages.AnyAsync(item => item.Type == "ProjectNodeDeleted"));
    }

    [TestMethod]
    public async Task StaleDeleteVersionIsRejected()
    {
        var node = Node("Stale delete", 20m, 1);
        _db.ProjectNodes.Add(node);
        await _db.SaveChangesAsync();

        await Assert.ThrowsExactlyAsync<DbUpdateConcurrencyException>(
            () => _service.DeleteNodeAsync(_project.Id, node.Id, node.Version - 1, _actor));

        Assert.IsTrue(await _db.ProjectNodes.AnyAsync(item => item.Id == node.Id));
    }

    [TestMethod]
    public async Task InvoicePlanReferencedDeleteIsRejectedAndPreservesBothRows()
    {
        var node = Node("Billing milestone", 40m, 1);
        _db.ProjectNodes.Add(node);
        var contract = new SalesContract
        {
            ContractNo = "NODE-SALE-1",
            Name = "Node Sale",
            Project = _project,
            SellerCompanyEntityId = _project.OwningCompanyEntityId!.Value,
            CustomerId = _project.CustomerId,
            Currency = "CNY",
            ContractAmount = 100m,
            SignedAt = DateTime.UtcNow
        };
        var plan = new InvoicePlan
        {
            SalesContract = contract,
            Sequence = 1,
            StageName = "Node stage",
            ProjectNode = node,
            PlannedAmount = 100m,
            PlannedInvoiceDate = DateTime.UtcNow
        };
        _db.Add(plan);
        await _db.SaveChangesAsync();

        var error = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => _service.DeleteNodeAsync(_project.Id, node.Id, node.Version, _actor));

        StringAssert.Contains(error.Message, "invoice plan");
        Assert.IsTrue(await _db.ProjectNodes.AnyAsync(item => item.Id == node.Id));
        Assert.IsTrue(await _db.InvoicePlans.AnyAsync(item => item.Id == plan.Id && item.ProjectNodeId == node.Id));
    }

    [TestMethod]
    public async Task PolicyClassifiesUnreferencedAndDraftReferencedNodes()
    {
        var unreferenced = Node("Unreferenced", 20m, 1);
        var draftReferenced = Node("Draft referenced", 20m, 2);
        _db.ProjectNodes.AddRange(unreferenced, draftReferenced);
        var plan = AddPlan(draftReferenced, SalesContractStatus.Draft);
        await _db.SaveChangesAsync();
        var policyService = new ProjectNodePolicyService(_db);

        var first = await policyService.GetAsync(_project.Id, unreferenced.Id);
        var second = await policyService.GetAsync(_project.Id, draftReferenced.Id);

        Assert.AreEqual(ProjectNodeEditPolicy.FullEdit, first.EditPolicy);
        Assert.IsTrue(first.CanDelete);
        Assert.AreEqual(ProjectNodeEditPolicy.ReferencedDraft, second.EditPolicy);
        Assert.IsTrue(second.CanEditStructure);
        Assert.IsFalse(second.CanDelete);
        plan.SalesContract!.Status = SalesContractStatus.Active;
        await _db.SaveChangesAsync();
        Assert.AreEqual(ProjectNodeEditPolicy.OperationalOnly,
            (await policyService.GetAsync(_project.Id, draftReferenced.Id)).EditPolicy);
    }

    [TestMethod]
    [DataRow(SalesContractStatus.Active)]
    [DataRow(SalesContractStatus.Suspended)]
    [DataRow(SalesContractStatus.Closed)]
    [DataRow(SalesContractStatus.Cancelled)]
    public async Task NonDraftContractLocksStructure(SalesContractStatus status)
    {
        var node = Node("Locked name", 25m, 1);
        _db.ProjectNodes.Add(node);
        AddPlan(node, status);
        await _db.SaveChangesAsync();
        var model = Edit(node, 26m);
        model.Name = "Forged name";
        model.ChangeReason = "Should not permit structure";

        var error = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => _service.EditNodeAsync(model, _actor));

        StringAssert.Contains(error.Message, "Node Name and Progress Weight are locked");
        var unchanged = await ReloadNodeAsync(node.Id);
        Assert.AreEqual("Locked name", unchanged.Name);
        Assert.AreEqual(25m, unchanged.ProgressWeight);
    }

    [TestMethod]
    public async Task DraftReferenceAllowsStructuralEditButNotDelete()
    {
        var node = Node("Draft old", 25m, 1);
        _db.ProjectNodes.Add(node);
        AddPlan(node, SalesContractStatus.Draft);
        await _db.SaveChangesAsync();
        var model = Edit(node, 30m);
        model.Name = "Draft new";

        await _service.EditNodeAsync(model, _actor);
        var changed = await ReloadNodeAsync(node.Id);
        Assert.AreEqual("Draft new", changed.Name);
        Assert.AreEqual(30m, changed.ProgressWeight);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => _service.DeleteNodeAsync(_project.Id, changed.Id, changed.Version, _actor));
    }

    [TestMethod]
    public async Task DraftApplicationLocksStructureAndOperationalChangeRequiresReason()
    {
        var oldOwner = User("old-owner", "Old Owner");
        var newOwner = User("new-owner", "New Owner");
        var node = Node("Applied node", 25m, 1);
        node.OwnerId = oldOwner.Id;
        _db.AddRange(oldOwner, newOwner, node);
        var plan = AddPlan(node, SalesContractStatus.Draft);
        _db.InvoiceApplications.Add(new InvoiceApplication
        {
            ApplicationNo = "IA-NODE-1",
            SalesContract = plan.SalesContract,
            InvoicePlan = plan,
            ApplicantId = _actor.Id,
            Applicant = _actor,
            ApplicantDisplayName = _actor.DisplayName,
            RequestedAmount = 10m,
            Currency = "CNY",
            RequestedInvoiceDate = DateTime.UtcNow.Date
        });
        await _db.SaveChangesAsync();
        var model = Edit(node, node.ProgressWeight);
        model.OwnerId = newOwner.Id;
        model.PlannedEndDate = new DateTime(2026, 6, 1);

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => _service.EditNodeAsync(model, _actor));
        model.ChangeReason = "   ";
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => _service.EditNodeAsync(model, _actor));
        model.ChangeReason = new string('x', 501);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => _service.EditNodeAsync(model, _actor));
        model.ChangeReason = "Owner handover for delivery";
        await _service.EditNodeAsync(model, _actor);

        var changed = await ReloadNodeAsync(node.Id);
        Assert.AreEqual(newOwner.Id, changed.OwnerId);
        Assert.AreEqual(new DateTime(2026, 6, 1), changed.PlannedEndDate);
        var audit = await _db.AuditEntries.SingleAsync(item => item.Action == "NodeOperationalDetailsUpdated");
        StringAssert.Contains(audit.MetadataJson!, "Owner handover for delivery");
        StringAssert.Contains(audit.MetadataJson!, "OperationalOnly");
        var message = await _db.OutboxMessages.SingleAsync(item => item.Type == "ProjectNodeUpdated");
        StringAssert.Contains(message.PayloadJson, "Owner handover for delivery");
    }

    [TestMethod]
    public async Task OperationalNoOpNeedsNoReasonAndWritesNoAudit()
    {
        var node = Node("No operation", 25m, 1);
        _db.ProjectNodes.Add(node);
        AddPlan(node, SalesContractStatus.Active);
        await _db.SaveChangesAsync();

        await _service.EditNodeAsync(Edit(node, node.ProgressWeight), _actor);

        Assert.IsFalse(await _db.AuditEntries.AnyAsync(item => item.TargetType == "ProjectNode"));
        Assert.AreEqual(node.Version, (await ReloadNodeAsync(node.Id)).Version);
    }

    [TestMethod]
    public async Task ReadOnlyNodeAndProjectRejectEditsAndDelete()
    {
        var completed = Node("Completed", 20m, 1, ProjectNodeStatus.Completed);
        _db.ProjectNodes.Add(completed);
        await _db.SaveChangesAsync();
        var completedError = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => _service.EditNodeAsync(Edit(completed, 20m), _actor));
        StringAssert.Contains(completedError.Message, "historical and read-only");
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => _service.DeleteNodeAsync(_project.Id, completed.Id, completed.Version, _actor));

        _project.Status = ProjectStatus.Closed;
        completed.Status = ProjectNodeStatus.NotStarted;
        await _db.SaveChangesAsync();
        completed = await ReloadNodeAsync(completed.Id);
        var projectError = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => _service.EditNodeAsync(Edit(completed, 20m), _actor));
        StringAssert.Contains(projectError.Message, "closed or cancelled projects");
    }

    [TestMethod]
    public async Task PolicyChangedAfterFormLoadRejectsStructuralPost()
    {
        var node = Node("Before activation", 25m, 1);
        _db.ProjectNodes.Add(node);
        var plan = AddPlan(node, SalesContractStatus.Draft);
        await _db.SaveChangesAsync();
        var staleForm = Edit(node, 30m);
        staleForm.Name = "Attempted after activation";
        plan.SalesContract!.Status = SalesContractStatus.Active;
        await _db.SaveChangesAsync();

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => _service.EditNodeAsync(staleForm, _actor));

        var unchanged = await ReloadNodeAsync(node.Id);
        Assert.AreEqual("Before activation", unchanged.Name);
        Assert.AreEqual(25m, unchanged.ProgressWeight);
    }

    [TestMethod]
    public async Task OperationalChangeStillValidatesOwnerAndDates()
    {
        _project.PlannedStartDate = new DateTime(2026, 1, 1);
        _project.PlannedEndDate = new DateTime(2026, 12, 31);
        var node = Node("Validation", 25m, 1);
        _db.ProjectNodes.Add(node);
        AddPlan(node, SalesContractStatus.Active);
        await _db.SaveChangesAsync();
        var invalidOwner = Edit(node, node.ProgressWeight);
        invalidOwner.OwnerId = "unknown-owner";
        invalidOwner.ChangeReason = "Test invalid owner";
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => _service.EditNodeAsync(invalidOwner, _actor));
        var invalidDate = Edit(node, node.ProgressWeight);
        invalidDate.PlannedEndDate = new DateTime(2027, 1, 1);
        invalidDate.ChangeReason = "Test invalid date";
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => _service.EditNodeAsync(invalidDate, _actor));
    }

    [TestMethod]
    public async Task SqliteAggregateLockBlocksConcurrentContractActivationUntilNodeEditCommits()
    {
        var databasePath = Path.Combine(Path.GetTempPath(), $"node-policy-{Guid.NewGuid():N}.db");
        var connectionString = $"Data Source={databasePath};Default Timeout=1";
        try
        {
            await using var setup = new SqliteContext(
                new DbContextOptionsBuilder<SqliteContext>().UseSqlite(connectionString).Options);
            await setup.Database.EnsureCreatedAsync();
            var actor = User("lock-actor", "Lock Actor");
            var company = new CompanyEntity
            {
                CompanyName = "Lock Company", EntityCode = "LOCK-COMPANY", CustomerCode = "LOCK-CUSTOMER",
                CanOwnProjects = true, CanBeCustomer = true, IsActive = true
            };
            var customer = new Customer { Code = "LOCK-CUSTOMER", LegalName = "Lock Customer", CompanyEntity = company };
            var project = new Project
            {
                Code = "PRJ-LOCK-0001", Name = "Lock project", Type = ProjectType.Internal,
                Status = ProjectStatus.Active, Customer = customer, OwningCompanyEntity = company,
                Manager = actor, CreatedById = actor.Id
            };
            var node = new ProjectNode { Sequence = 1, Name = "Before lock", ProgressWeight = 100m };
            project.Nodes.Add(node);
            var contract = new SalesContract
            {
                ContractNo = "SC-LOCK-0001", Name = "Lock contract", Project = project,
                SellerCompanyEntity = company, Customer = customer, Currency = "CNY", ContractAmount = 100m,
                SignedAt = DateTime.UtcNow, Status = SalesContractStatus.Draft
            };
            setup.AddRange(actor, project, contract);
            setup.InvoicePlans.Add(new InvoicePlan
            {
                SalesContract = contract, Sequence = 1, StageName = "Lock plan", ProjectNode = node,
                PlannedAmount = 100m, PlannedInvoiceDate = DateTime.UtcNow
            });
            await setup.SaveChangesAsync();

            await using var editor = new SqliteContext(
                new DbContextOptionsBuilder<SqliteContext>().UseSqlite(connectionString).Options);
            await using var activator = new SqliteContext(
                new DbContextOptionsBuilder<SqliteContext>().UseSqlite(connectionString).Options);
            await using var editTransaction = await editor.Database.BeginTransactionAsync(
                System.Data.IsolationLevel.Serializable);
            var policy = new ProjectNodePolicyService(editor);
            var lockedProject = await policy.LockProjectAsync(project.Id);
            var lockedNode = await editor.ProjectNodes.SingleAsync(item => item.Id == node.Id);
            Assert.AreEqual(ProjectNodeEditPolicy.ReferencedDraft,
                (await policy.GetForMutationAsync(lockedProject, lockedNode)).EditPolicy);

            var activationError = await Assert.ThrowsExactlyAsync<SqliteException>(() =>
                activator.Database.ExecuteSqlInterpolatedAsync(
                    $"UPDATE SalesContracts SET Status = {(int)SalesContractStatus.Active} WHERE Id = {contract.Id}"));
            Assert.AreEqual(5, activationError.SqliteErrorCode);
            lockedNode.Name = "Edited while locked";
            await editor.SaveChangesAsync();
            await editTransaction.CommitAsync();

            await activator.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE SalesContracts SET Status = {(int)SalesContractStatus.Active} WHERE Id = {contract.Id}");
            Assert.AreEqual("Edited while locked", await activator.ProjectNodes
                .Where(item => item.Id == node.Id).Select(item => item.Name).SingleAsync());
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (File.Exists(databasePath)) File.Delete(databasePath);
        }
    }

    [TestMethod]
    public async Task DatabaseForeignKeyRejectsDeleteRaceAfterReferenceExists()
    {
        var node = Node("FK protected", 25m, 1);
        _db.ProjectNodes.Add(node);
        AddPlan(node, SalesContractStatus.Draft);
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();
        var persisted = await _db.ProjectNodes.SingleAsync(item => item.Id == node.Id);

        _db.ProjectNodes.Remove(persisted);
        await Assert.ThrowsExactlyAsync<DbUpdateException>(() => _db.SaveChangesAsync());
        _db.ChangeTracker.Clear();
        Assert.IsTrue(await _db.ProjectNodes.AnyAsync(item => item.Id == node.Id));
    }

    [TestMethod]
    public async Task ConcurrentContextsCannotBothAddPastOneHundred()
    {
        await AddAsync(60m, "Existing");
        await using var firstContext = new SqliteContext(_options);
        await using var secondContext = new SqliteContext(_options);
        var firstService = Service(firstContext);
        var secondService = Service(secondContext);
        var firstActor = await firstContext.Users.SingleAsync(item => item.Id == _actor.Id);
        var secondActor = await secondContext.Users.SingleAsync(item => item.Id == _actor.Id);
        await firstContext.Projects.SingleAsync(item => item.Id == _project.Id);
        await secondContext.Projects.SingleAsync(item => item.Id == _project.Id);

        await firstService.AddNodeAsync(_project.Id, Add("First contender", 40m), firstActor);
        await Assert.ThrowsExactlyAsync<DbUpdateConcurrencyException>(
            () => secondService.AddNodeAsync(_project.Id, Add("Second contender", 40m), secondActor));

        _db.ChangeTracker.Clear();
        Assert.AreEqual(100m, await EffectiveTotalAsync());
        Assert.IsFalse(await _db.ProjectNodes.AnyAsync(item => item.Name == "Second contender"));
    }

    private ProjectApplicationService Service(EmployeeCenterDbContext db) => new(
        db,
        new DocumentSequenceService(db),
        new ProjectQueryService(db),
        new ProjectNodePolicyService(db),
        new AuditService(db),
        new OutboxService(db),
        new Aiursoft.EmployeeCenter.Services.Currencies.CurrencyService(db));

    private Task AddAsync(decimal weight, string name) =>
        _service.AddNodeAsync(_project.Id, Add(name, weight), _actor);

    private static AddProjectNodeViewModel Add(string name, decimal weight) => new()
    {
        Name = name,
        ProgressWeight = weight
    };

    private EditProjectNodeViewModel Edit(ProjectNode node, decimal weight) => new()
    {
        ProjectId = _project.Id,
        NodeId = node.Id,
        Version = node.Version,
        Sequence = node.Sequence,
        Name = node.Name,
        OwnerId = node.OwnerId,
        PlannedEndDate = node.PlannedEndDate,
        ProgressWeight = weight
    };

    private ProjectNode Node(string name, decimal weight, int sequence,
        ProjectNodeStatus status = ProjectNodeStatus.NotStarted) => new()
    {
        ProjectId = _project.Id,
        Name = name,
        ProgressWeight = weight,
        Sequence = sequence,
        Status = status
    };

    private InvoicePlan AddPlan(ProjectNode node, SalesContractStatus contractStatus)
    {
        var contract = new SalesContract
        {
            ContractNo = $"NODE-{Guid.NewGuid():N}"[..25],
            Name = "Node policy contract",
            Project = _project,
            SellerCompanyEntityId = _project.OwningCompanyEntityId!.Value,
            CustomerId = _project.CustomerId,
            Currency = "CNY",
            ContractAmount = 100m,
            SignedAt = DateTime.UtcNow,
            Status = contractStatus
        };
        var plan = new InvoicePlan
        {
            SalesContract = contract,
            Sequence = 1,
            StageName = "Node policy stage",
            ProjectNode = node,
            PlannedAmount = 100m,
            PlannedInvoiceDate = DateTime.UtcNow
        };
        _db.InvoicePlans.Add(plan);
        return plan;
    }

    private Task<decimal> EffectiveTotalAsync() => _db.ProjectNodes
        .Where(item => item.ProjectId == _project.Id &&
                       item.Status != ProjectNodeStatus.Cancelled &&
                       item.Status != ProjectNodeStatus.Skipped)
        .SumAsync(item => item.ProgressWeight);

    private async Task<ProjectNode> ReloadNodeAsync(int id)
    {
        _db.ChangeTracker.Clear();
        return await _db.ProjectNodes.SingleAsync(item => item.Id == id);
    }

    private static User User(string id, string displayName) => new()
    {
        Id = id,
        UserName = id,
        DisplayName = displayName,
        AvatarRelativePath = Aiursoft.EmployeeCenter.Entities.User.DefaultAvatarPath
    };
}
