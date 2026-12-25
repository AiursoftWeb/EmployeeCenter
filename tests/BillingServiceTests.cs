using Aiursoft.EmployeeCenter.Services.Auditing;
using Aiursoft.EmployeeCenter.Services.Billing;
using Aiursoft.EmployeeCenter.Services.Messaging;
using Aiursoft.EmployeeCenter.Services.ProjectManagement;
using Aiursoft.EmployeeCenter.Sqlite;
using Microsoft.Data.Sqlite;

namespace Aiursoft.EmployeeCenter.Tests;

[TestClass]
public class BillingServiceTests
{
    private SqliteConnection _connection = null!;
    private SqliteContext _db = null!;
    private BillingService _service = null!;
    private User _applicant = null!;
    private User _projectManager = null!;
    private User _finance = null!;
    private CompanyEntity _seller = null!;
    private Customer _customer = null!;
    private Project _project = null!;

    [TestInitialize]
    public async Task Initialize()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        await _connection.OpenAsync();
        var options = new DbContextOptionsBuilder<SqliteContext>().UseSqlite(_connection).Options;
        _db = new SqliteContext(options);
        await _db.Database.EnsureCreatedAsync();

        _applicant = CreateUser("billing-applicant", "Billing Applicant");
        _projectManager = CreateUser("billing-manager", "Billing Manager");
        _finance = CreateUser("billing-finance", "Billing Finance");
        _seller = new CompanyEntity { CompanyName = "Billing Seller", EntityCode = "BILLING-SELLER", CanOwnProjects = true };
        _customer = new Customer { Code = "BILLING-CUSTOMER", LegalName = "Billing Customer", CompanyEntity = new CompanyEntity { CompanyName = "Test Customer Company", EntityCode = $"TEST-CUSTOMER-{Guid.NewGuid():N}", CustomerCode = $"TEST-CUSTOMER-{Guid.NewGuid():N}", CanBeCustomer = true, IsActive = true } };
        _project = new Project
        {
            Code = "PRJ-2026-4001",
            Name = "Billing Project",
            Type = ProjectType.SoftwareDevelopment,
            Status = ProjectStatus.Active,
            Customer = _customer,
            OwningCompanyEntity = _seller,
            ManagerId = _projectManager.Id
        };
        _project.Members.Add(new ProjectMember
        {
            UserId = _applicant.Id,
            UserDisplayName = _applicant.DisplayName,
            Role = ProjectMemberRole.Member
        });
        _db.AddRange(_applicant, _projectManager, _finance, _project,
            new CurrencyDefinition { Code = "CNY", Name = "Chinese Yuan", Symbol = "¥", DecimalPlaces = 4 });
        await _db.SaveChangesAsync();
        _service = new BillingService(
            _db,
            new DocumentSequenceService(_db),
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
    public async Task RecognizedInvoiceBatchRequiresExactTotalBeforeCreatingFinancialFacts()
    {
        var (_, application) = await CreateApprovedApplicationAsync(100m, .06m);
        var batch = new SalesInvoiceIssuanceBatch
        {
            InvoiceApplicationId = application.Id,
            SubmittedById = _finance.Id,
            SubmittedByDisplayName = _finance.DisplayName,
            ExpectedGrossAmount = 100m
        };
        var attachment = new Attachment
        {
            StoragePath = "batch-invoice.pdf",
            OriginalFileName = "batch-invoice.pdf",
            Size = 100,
            Sha256 = "batch-sha",
            UploadedById = _finance.Id,
            UploadedByDisplayName = _finance.DisplayName
        };
        var document = new InvoiceDocument
        {
            InvoiceApplicationId = application.Id,
            SalesInvoiceIssuanceBatch = batch,
            PrimaryAttachment = attachment,
            FileSha256 = attachment.Sha256,
            ConfirmedFileSha256 = attachment.Sha256,
            IdentityFingerprint = "batch-fingerprint",
            Direction = InvoiceDirection.Output,
            DocumentFormat = InvoiceDocumentFormat.Pdf,
            ProcessingStatus = InvoiceDocumentProcessingStatus.Confirmed,
            VerificationStatus = InvoiceVerificationStatus.MachineConfirmed,
            DuplicateStatus = InvoiceDuplicateStatus.Clear,
            DocumentType = InvoiceDocumentType.Electronic,
            InvoiceNumber = "BATCH-UNDER-TOTAL",
            SellerTaxIdentifier = _seller.EntityCode,
            BuyerTaxIdentifier = _customer.TaxIdentifier,
            IssueDate = DateTime.UtcNow.Date,
            NetAmount = 75.47m,
            TaxAmount = 4.53m,
            TaxRate = .06m,
            GrossAmount = 80m,
            Currency = "CNY"
        };
        _db.Add(document);
        await _db.SaveChangesAsync();

        var invoices = await _service.FinalizeRecognizedSalesInvoiceBatchAsync(batch.Id);

        Assert.AreEqual(0, invoices.Count);
        Assert.AreEqual(0, await _db.SalesInvoices.CountAsync());
        Assert.AreEqual(0, await _db.Receivables.CountAsync());
        Assert.AreEqual(SalesInvoiceIssuanceBatchStatus.NeedsReview,
            await _db.SalesInvoiceIssuanceBatches.Where(item => item.Id == batch.Id).Select(item => item.Status).SingleAsync());
        Assert.AreEqual(InvoiceApplicationBusinessStatus.Approved,
            await _db.InvoiceApplications.Where(item => item.Id == application.Id).Select(item => item.BusinessStatus).SingleAsync());
    }

    [TestMethod]
    public async Task ContractRejectsOverPrecisionWhenClientValidationIsBypassed()
    {
        var currency = await _db.CurrencyDefinitions.FindAsync("CNY") ?? throw new AssertFailedException();
        currency.DecimalPlaces = 2;
        await _db.SaveChangesAsync();
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _service.CreateContractAsync(
            "SC-PRECISION", "Precision", _project.Id, _seller.Id, _customer.Id, null, "CNY", 1.234m, 0m,
            true, null, null, DateTime.UtcNow.Date, null, _projectManager.Id, _finance, true));
        Assert.AreEqual(0, await _db.SalesContracts.CountAsync());
    }

    [TestMethod]
    public async Task CompleteBillingFlowSupportsPartialInvoicesAndReceivables()
    {
        var contract = await CreateActiveContractAsync(1000m);
        var plan = await _db.InvoicePlans.SingleAsync();
        var application = await _service.CreateApplicationDraftAsync(
            contract.Id, plan.Id, 600m, DateTime.UtcNow.Date, "Milestone billing", _applicant);
        await _service.SubmitApplicationAsync(application.Id, application.Version, _applicant);
        Assert.AreEqual(400m, await _service.ContractAvailableAmountAsync(contract.Id));

        _db.ChangeTracker.Clear();
        var projectTask = await _db.InvoiceApprovalTasks.SingleAsync(task =>
            task.InvoiceApplicationId == application.Id && task.StepType == InvoiceApprovalStepType.ProjectManager);
        await _service.ActOnApplicationAsync(projectTask.Id, InvoiceApprovalTaskStatus.Approved, "Milestone confirmed", _projectManager, false, false);
        _db.ChangeTracker.Clear();
        var financeTask = await _db.InvoiceApprovalTasks.SingleAsync(task =>
            task.InvoiceApplicationId == application.Id && task.StepType == InvoiceApprovalStepType.Finance);
        await _service.ActOnApplicationAsync(financeTask.Id, InvoiceApprovalTaskStatus.Approved, "Finance approved", _finance, true, false);

        var firstInvoice = await _service.RecordSalesInvoiceAsync(
            application.Id, await AddIssuedInvoiceAttachmentAsync(), "INV-BILLING-001", DateTime.UtcNow.Date, DateTime.UtcNow.Date.AddDays(30),
            300m, _finance);
        Assert.AreEqual(272.7273m, firstInvoice.NetAmount);
        Assert.AreEqual(27.2727m, firstInvoice.TaxAmount);
        _db.ChangeTracker.Clear();
        var partiallyIssued = await _db.InvoiceApplications.FindAsync(application.Id);
        Assert.AreEqual(InvoiceApplicationBusinessStatus.PartiallyIssued, partiallyIssued?.BusinessStatus);
        Assert.AreEqual(400m, await _service.ContractAvailableAmountAsync(contract.Id));

        await _service.RecordSalesInvoiceAsync(
            application.Id, await AddIssuedInvoiceAttachmentAsync(), "INV-BILLING-002", DateTime.UtcNow.Date, DateTime.UtcNow.Date.AddDays(30),
            300m, _finance);
        _db.ChangeTracker.Clear();
        var issued = await _db.InvoiceApplications.FindAsync(application.Id);
        Assert.AreEqual(InvoiceApplicationBusinessStatus.Issued, issued?.BusinessStatus);
        Assert.AreEqual(2, await _db.SalesInvoices.CountAsync());
        Assert.AreEqual(2, await _db.Receivables.CountAsync());
        Assert.AreEqual(600m, await _db.Receivables.SumAsync(item => item.OriginalAmount));
        Assert.IsTrue(await _db.OutboxMessages.AnyAsync(message => message.Type == "SalesInvoiceIssued"));
    }

    [TestMethod]
    public async Task GrossOnlyInvoiceSplitUsesCurrencyPrecisionAndSnapshotsAuditData()
    {
        var currency = await _db.CurrencyDefinitions.FindAsync("CNY") ?? throw new AssertFailedException();
        currency.DecimalPlaces = 2;
        await _db.SaveChangesAsync();
        var (_, application) = await CreateApprovedApplicationAsync(4000m, 0.13m);

        var invoice = await _service.RecordSalesInvoiceAsync(
            application.Id, await AddIssuedInvoiceAttachmentAsync(), "  inv-gross-13  ", DateTime.UtcNow.Date, DateTime.UtcNow.Date.AddDays(30),
            4000m, _finance);

        Assert.AreEqual("INV-GROSS-13", invoice.InvoiceNo);
        Assert.AreEqual(3539.82m, invoice.NetAmount);
        Assert.AreEqual(460.18m, invoice.TaxAmount);
        Assert.AreEqual(4000m, invoice.GrossAmount);
        var audit = await _db.AuditEntries.SingleAsync(entry => entry.Action == "SalesInvoiceRecorded");
        StringAssert.Contains(audit.MetadataJson, "\"NetAmount\":3539.82");
        StringAssert.Contains(audit.MetadataJson, "\"TaxAmount\":460.18");
        StringAssert.Contains(audit.MetadataJson, "\"TaxRate\":0.13");
        StringAssert.Contains(audit.MetadataJson, "\"CurrencyDecimalPlaces\":2");
        var outbox = await _db.OutboxMessages.SingleAsync(message => message.Type == "SalesInvoiceIssued");
        StringAssert.Contains(outbox.PayloadJson, "\"NetAmount\":3539.82");
        StringAssert.Contains(outbox.PayloadJson, "\"TaxAmount\":460.18");
    }

    [TestMethod]
    public async Task GrossOnlyInvoiceSplitSupportsZeroTaxAndJpyRemainder()
    {
        var currency = await _db.CurrencyDefinitions.FindAsync("CNY") ?? throw new AssertFailedException();
        currency.DecimalPlaces = 0;
        await _db.SaveChangesAsync();
        var (_, zeroApplication) = await CreateApprovedApplicationAsync(100m, 0m, "SC-ZERO-TAX");
        var zero = await _service.RecordSalesInvoiceAsync(
            zeroApplication.Id, await AddIssuedInvoiceAttachmentAsync(), "INV-ZERO", DateTime.UtcNow.Date, DateTime.UtcNow.Date, 100m, _finance);
        Assert.AreEqual(100m, zero.NetAmount);
        Assert.AreEqual(0m, zero.TaxAmount);

        var (_, taxedApplication) = await CreateApprovedApplicationAsync(100m, 0.13m, "SC-JPY-ROUND");
        var rounded = await _service.RecordSalesInvoiceAsync(
            taxedApplication.Id, await AddIssuedInvoiceAttachmentAsync(), "INV-JPY", DateTime.UtcNow.Date, DateTime.UtcNow.Date, 100m, _finance);
        Assert.AreEqual(88m, rounded.NetAmount);
        Assert.AreEqual(12m, rounded.TaxAmount);
        Assert.AreEqual(100m, rounded.NetAmount + rounded.TaxAmount);
    }

    [TestMethod]
    public async Task InvoiceBoundaryRejectsInvalidGrossNumberAndDatesWithoutPersisting()
    {
        var (_, application) = await CreateApprovedApplicationAsync(100m, 0.13m);
        var today = DateTime.UtcNow.Date;
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            _service.RecordSalesInvoiceAsync(application.Id, Guid.NewGuid(), "INV-MISSING-EVIDENCE", today, today, 50m, _finance));
        var issuedAttachmentId = await AddIssuedInvoiceAttachmentAsync();
        var invalidCalls = new Func<Task>[]
        {
            () => _service.RecordSalesInvoiceAsync(application.Id, issuedAttachmentId, " ", today, today, 50m, _finance),
            () => _service.RecordSalesInvoiceAsync(application.Id, issuedAttachmentId, new string('X', 101), today, today, 50m, _finance),
            () => _service.RecordSalesInvoiceAsync(application.Id, issuedAttachmentId, "INV-DATE", today, today.AddDays(-1), 50m, _finance),
            () => _service.RecordSalesInvoiceAsync(application.Id, issuedAttachmentId, "INV-ZERO", today, today, 0m, _finance),
            () => _service.RecordSalesInvoiceAsync(application.Id, issuedAttachmentId, "INV-SCALE", today, today, 1.00001m, _finance),
            () => _service.RecordSalesInvoiceAsync(application.Id, issuedAttachmentId, "INV-OVER", today, today, 100.0001m, _finance)
        };
        foreach (var call in invalidCalls)
        {
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(call);
            _db.ChangeTracker.Clear();
        }
        Assert.AreEqual(0, await _db.SalesInvoices.CountAsync());
    }

    [TestMethod]
    public async Task WithdrawalReleasesContractCapacity()
    {
        var contract = await CreateActiveContractAsync(1000m);
        var application = await _service.CreateApplicationDraftAsync(
            contract.Id, null, 700m, DateTime.UtcNow.Date, null, _applicant);
        await _service.SubmitApplicationAsync(application.Id, application.Version, _applicant);
        Assert.AreEqual(300m, await _service.ContractAvailableAmountAsync(contract.Id));

        _db.ChangeTracker.Clear();
        await _service.WithdrawApplicationAsync(application.Id, _applicant);
        Assert.AreEqual(1000m, await _service.ContractAvailableAmountAsync(contract.Id));
    }

    [TestMethod]
    public async Task ContractCapacityBlocksExcessApplication()
    {
        var contract = await CreateActiveContractAsync(1000m);
        var first = await _service.CreateApplicationDraftAsync(contract.Id, null, 800m, DateTime.UtcNow.Date, null, _applicant);
        await _service.SubmitApplicationAsync(first.Id, first.Version, _applicant);
        _db.ChangeTracker.Clear();
        var second = await _service.CreateApplicationDraftAsync(contract.Id, null, 300m, DateTime.UtcNow.Date, null, _applicant);

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            _service.SubmitApplicationAsync(second.Id, second.Version, _applicant));
    }

    [TestMethod]
    public async Task TaxExclusiveContractUsesTaxInclusiveBillingLimit()
    {
        var contract = await _service.CreateContractAsync(
            "SC-2026-TAX", "Tax Exclusive", _project.Id, _seller.Id, _customer.Id,
            null, "CNY", 1000m, 0.1m, false, "Service", null,
            DateTime.UtcNow.Date, null, _projectManager.Id, _finance, true);

        Assert.AreEqual(1100m, await _service.ContractAvailableAmountAsync(contract.Id));
        await _service.AddInvoicePlanAsync(
            contract.Id, "Tax plan", null, 1100m, DateTime.UtcNow.Date, null, null, _finance);
        _db.ChangeTracker.Clear();
        contract = await _db.SalesContracts.SingleAsync(item => item.Id == contract.Id);
        await _service.ActivateContractAsync(contract.Id, contract.Version, _finance);
        _db.ChangeTracker.Clear();
        var application = await _service.CreateApplicationDraftAsync(
            contract.Id, null, 1100m, DateTime.UtcNow.Date, null, _applicant);
        var line = await _db.InvoiceApplicationLines.SingleAsync(item => item.InvoiceApplicationId == application.Id);
        Assert.AreEqual(1000m, line.NetAmount);
        Assert.AreEqual(100m, line.TaxAmount);
        Assert.AreEqual(1100m, line.GrossAmount);
    }

    [TestMethod]
    public async Task ReturningOnlyApplicationRestoresPlanReadiness()
    {
        var contract = await CreateActiveContractAsync(1000m);
        var plan = await _db.InvoicePlans.SingleAsync();
        var application = await _service.CreateApplicationDraftAsync(contract.Id, plan.Id, 300m, DateTime.UtcNow.Date, null, _applicant);
        await _service.SubmitApplicationAsync(application.Id, application.Version, _applicant);
        _db.ChangeTracker.Clear();
        var task = await _db.InvoiceApprovalTasks.SingleAsync(item =>
            item.InvoiceApplicationId == application.Id && item.StepType == InvoiceApprovalStepType.ProjectManager);

        await _service.ActOnApplicationAsync(task.Id, InvoiceApprovalTaskStatus.Returned, "Needs changes", _projectManager, false, false);
        _db.ChangeTracker.Clear();

        Assert.AreEqual(InvoicePlanStatus.Ready, (await _db.InvoicePlans.FindAsync(plan.Id))?.Status);
    }

    [TestMethod]
    public async Task WithdrawingOneApplicationDoesNotResetSharedPlanState()
    {
        var contract = await CreateActiveContractAsync(1000m);
        var plan = await _db.InvoicePlans.SingleAsync();
        var first = await _service.CreateApplicationDraftAsync(contract.Id, plan.Id, 300m, DateTime.UtcNow.Date, null, _applicant);
        await _service.SubmitApplicationAsync(first.Id, first.Version, _applicant);
        _db.ChangeTracker.Clear();
        var second = await _service.CreateApplicationDraftAsync(contract.Id, plan.Id, 200m, DateTime.UtcNow.Date, null, _applicant);
        await _service.SubmitApplicationAsync(second.Id, second.Version, _applicant);
        _db.ChangeTracker.Clear();

        await _service.WithdrawApplicationAsync(second.Id, _applicant);
        _db.ChangeTracker.Clear();
        var updatedPlan = await _db.InvoicePlans.FindAsync(plan.Id);
        Assert.AreEqual(InvoicePlanStatus.ApplicationInProgress, updatedPlan?.Status);
    }

    [TestMethod]
    public async Task ApplicantRemovedFromProjectCannotSubmit()
    {
        var contract = await CreateActiveContractAsync(1000m);
        var application = await _service.CreateApplicationDraftAsync(contract.Id, null, 100m, DateTime.UtcNow.Date, null, _applicant);
        var member = await _db.ProjectMembers.SingleAsync(item => item.ProjectId == _project.Id && item.UserId == _applicant.Id);
        member.IsActive = false;
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();
        application = await _db.InvoiceApplications.SingleAsync(item => item.Id == application.Id);

        await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() =>
            _service.SubmitApplicationAsync(application.Id, application.Version, _applicant));
    }

    [TestMethod]
    public async Task SelfReferentialFallbackApproverIsRejected()
    {
        _project.ManagerId = _applicant.Id;
        _applicant.ManagerId = _applicant.Id;
        await _db.SaveChangesAsync();
        var contract = await CreateActiveContractAsync(1000m);
        var application = await _service.CreateApplicationDraftAsync(contract.Id, null, 100m, DateTime.UtcNow.Date, null, _applicant);

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            _service.SubmitApplicationAsync(application.Id, application.Version, _applicant));
    }

    [TestMethod]
    public async Task ApplicantCannotApproveOwnInvoiceApplication()
    {
        var contract = await CreateActiveContractAsync(1000m);
        var application = await _service.CreateApplicationDraftAsync(contract.Id, null, 100m, DateTime.UtcNow.Date, null, _applicant);
        var task = new InvoiceApprovalTask
        {
            InvoiceApplicationId = application.Id,
            StepType = InvoiceApprovalStepType.ProjectManager,
            Sequence = 1,
            AssigneeUserId = _applicant.Id,
            Status = InvoiceApprovalTaskStatus.Pending
        };
        _db.InvoiceApprovalTasks.Add(task);
        await _db.SaveChangesAsync();

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            _service.ActOnApplicationAsync(task.Id, InvoiceApprovalTaskStatus.Approved, "Self", _applicant, false, false));
    }

    [TestMethod]
    public async Task ProjectNodesRequireEffectiveUniqueSameProjectSelection()
    {
        var node = await AddNodeAsync(1, "Design");
        var otherProject = new Project
        {
            Code = $"OTHER-{Guid.NewGuid():N}"[..20], Name = "Other", Type = ProjectType.Internal,
            Status = ProjectStatus.Active, Customer = _customer, OwningCompanyEntity = _seller,
            ManagerId = _projectManager.Id
        };
        var otherNode = new ProjectNode { Project = otherProject, Sequence = 1, Name = "Other node" };
        _db.Add(otherNode);
        await _db.SaveChangesAsync();
        var contract = await CreateDraftContractAsync(1000m);

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _service.AddInvoicePlanAsync(
            contract.Id, "Missing", null, 100m, DateTime.UtcNow.Date, null, null, _finance));
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _service.AddInvoicePlanAsync(
            contract.Id, "Cross-project", otherNode.Id, 100m, DateTime.UtcNow.Date, null, null, _finance));
        await _service.AddInvoicePlanAsync(
            contract.Id, "Design", node.Id, 100m, DateTime.UtcNow.Date, null, null, _finance);
        _db.ChangeTracker.Clear();
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _service.AddInvoicePlanAsync(
            contract.Id, "Duplicate", node.Id, 100m, DateTime.UtcNow.Date, null, null, _finance));
        Assert.AreEqual(1, await _db.InvoicePlans.CountAsync(plan => plan.SalesContractId == contract.Id));
    }

    [TestMethod]
    public async Task ContractActivationRequiresExactInvoicePlanCoverage()
    {
        var contract = await CreateDraftContractAsync(1000m);
        var plan = await _service.AddInvoicePlanAsync(
            contract.Id, "Half", null, 500m, DateTime.UtcNow.Date, null, null, _finance);
        _db.ChangeTracker.Clear();
        contract = await _db.SalesContracts.SingleAsync(item => item.Id == contract.Id);

        var error = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            _service.ActivateContractAsync(contract.Id, contract.Version, _finance));
        StringAssert.Contains(error.Message, "short by CNY 500.00");
        Assert.AreEqual(SalesContractStatus.Draft, (await _db.SalesContracts.FindAsync(contract.Id))?.Status);

        _db.ChangeTracker.Clear();
        plan = await _db.InvoicePlans.SingleAsync(item => item.Id == plan.Id);
        await _service.EditInvoicePlanAsync(contract.Id, plan.Id, plan.Version, plan.StageName, null,
            1000m, plan.PlannedInvoiceDate, plan.ExpectedReceiptDate, plan.TriggerDescription, _finance);
        _db.ChangeTracker.Clear();
        contract = await _db.SalesContracts.SingleAsync(item => item.Id == contract.Id);
        await _service.ActivateContractAsync(contract.Id, contract.Version, _finance);
        Assert.AreEqual(SalesContractStatus.Active, (await _db.SalesContracts.FindAsync(contract.Id))?.Status);
    }

    [TestMethod]
    public async Task ProjectWithoutNodesAllowsUnlinkedPlan()
    {
        var contract = await CreateDraftContractAsync(1000m);
        var plan = await _service.AddInvoicePlanAsync(
            contract.Id, "Legacy-compatible", null, 100m, DateTime.UtcNow.Date, null, null, _finance);
        Assert.IsNull(plan.ProjectNodeId);
    }

    [TestMethod]
    public async Task ExactFreeNodesCanBeUsedOnceEach()
    {
        var first = await AddNodeAsync(1, "Design");
        var second = await AddNodeAsync(2, "Build");
        var contract = await CreateDraftContractAsync(1000m);

        await _service.AddInvoicePlanAsync(contract.Id, "Design", first.Id, 400m, DateTime.UtcNow.Date, null, null, _finance);
        _db.ChangeTracker.Clear();
        await _service.AddInvoicePlanAsync(contract.Id, "Build", second.Id, 600m, DateTime.UtcNow.Date, null, null, _finance);

        Assert.AreEqual(2, await _db.InvoicePlans.CountAsync(plan => plan.SalesContractId == contract.Id));
    }

    [TestMethod]
    public async Task ActivationRejectsLegacyDuplicateNullAndInactiveNodes()
    {
        var first = await AddNodeAsync(1, "Design");
        var second = await AddNodeAsync(2, "Build");
        var contract = await CreateDraftContractAsync(1000m);
        var firstPlan = LegacyPlan(contract.Id, 1, "First", first.Id, 300m);
        var invalidPlan = LegacyPlan(contract.Id, 2, "Invalid", null, 300m);
        _db.InvoicePlans.AddRange(firstPlan, invalidPlan);
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();
        contract = await _db.SalesContracts.SingleAsync(item => item.Id == contract.Id);

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            _service.ActivateContractAsync(contract.Id, contract.Version, _finance));

        invalidPlan = await _db.InvoicePlans.SingleAsync(plan => plan.Id == invalidPlan.Id);
        invalidPlan.ProjectNodeId = first.Id;
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();
        contract = await _db.SalesContracts.SingleAsync(item => item.Id == contract.Id);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            _service.ActivateContractAsync(contract.Id, contract.Version, _finance));

        invalidPlan = await _db.InvoicePlans.SingleAsync(plan => plan.Id == invalidPlan.Id);
        invalidPlan.ProjectNodeId = second.Id;
        second = await _db.ProjectNodes.SingleAsync(node => node.Id == second.Id);
        second.Status = ProjectNodeStatus.Cancelled;
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();
        contract = await _db.SalesContracts.SingleAsync(item => item.Id == contract.Id);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            _service.ActivateContractAsync(contract.Id, contract.Version, _finance));
    }

    [TestMethod]
    public async Task EditingLegacyDuplicateToFreeNodeRepairsItAndRecalculatesTotal()
    {
        var first = await AddNodeAsync(1, "Design");
        var second = await AddNodeAsync(2, "Build");
        var contract = await CreateDraftContractAsync(1000m);
        var keeper = LegacyPlan(contract.Id, 1, "Keeper", first.Id, 700m);
        var duplicate = LegacyPlan(contract.Id, 2, "Duplicate", first.Id, 300m);
        _db.InvoicePlans.AddRange(keeper, duplicate);
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();
        duplicate = await _db.InvoicePlans.SingleAsync(plan => plan.Id == duplicate.Id);

        await _service.EditInvoicePlanAsync(contract.Id, duplicate.Id, duplicate.Version, "Repaired", second.Id,
            250m, DateTime.UtcNow.Date.AddDays(1), DateTime.UtcNow.Date.AddDays(2), "Ready", _finance);
        _db.ChangeTracker.Clear();
        var repaired = await _db.InvoicePlans.SingleAsync(plan => plan.Id == duplicate.Id);
        Assert.AreEqual(second.Id, repaired.ProjectNodeId);
        Assert.AreEqual(250m, repaired.PlannedAmount);
        Assert.AreEqual(950m, await _db.InvoicePlans.Where(plan => plan.SalesContractId == contract.Id).SumAsync(plan => plan.PlannedAmount));
    }

    [TestMethod]
    public async Task EditValidatesTotalDateAndStalePlanVersion()
    {
        var contract = await CreateDraftContractAsync(1000m);
        var first = await _service.AddInvoicePlanAsync(contract.Id, "First", null, 600m, DateTime.UtcNow.Date, null, null, _finance);
        _db.ChangeTracker.Clear();
        await _service.AddInvoicePlanAsync(contract.Id, "Second", null, 400m, DateTime.UtcNow.Date, null, null, _finance);
        _db.ChangeTracker.Clear();
        first = await _db.InvoicePlans.SingleAsync(plan => plan.Id == first.Id);

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _service.EditInvoicePlanAsync(
            contract.Id, first.Id, first.Version, first.StageName, null, 700m,
            DateTime.UtcNow.Date, null, null, _finance));
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _service.EditInvoicePlanAsync(
            contract.Id, first.Id, first.Version, first.StageName, null, first.PlannedAmount,
            DateTime.UtcNow.Date, DateTime.UtcNow.Date.AddDays(-1), null, _finance));
        await Assert.ThrowsExactlyAsync<DbUpdateConcurrencyException>(() => _service.EditInvoicePlanAsync(
            contract.Id, first.Id, first.Version + 1, first.StageName, null, first.PlannedAmount,
            DateTime.UtcNow.Date, null, null, _finance));
    }

    [TestMethod]
    public async Task AddRejectsReceiptDateBeforeInvoiceDate()
    {
        var contract = await CreateDraftContractAsync(1000m);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _service.AddInvoicePlanAsync(
            contract.Id, "Bad date", null, 100m, DateTime.UtcNow.Date,
            DateTime.UtcNow.Date.AddDays(-1), null, _finance));
    }

    [TestMethod]
    public async Task BusinessDisplayOrderingHandlesLinkedTiesUnlinkedPlansAndKeepsRawSequence()
    {
        var node2 = await AddNodeAsync(2, "Build");
        var node1 = await AddNodeAsync(1, "Design");
        var contract = await CreateDraftContractAsync(1000m);
        var date = DateTime.UtcNow.Date;
        var sameNodeLaterSequence = LegacyPlan(contract.Id, 4, "Same node later raw sequence", node1.Id, 100m);
        sameNodeLaterSequence.PlannedInvoiceDate = date;
        var sameNodeEarlierSequence = LegacyPlan(contract.Id, 2, "Same node earlier raw sequence", node1.Id, 100m);
        sameNodeEarlierSequence.PlannedInvoiceDate = date;
        var laterNode = LegacyPlan(contract.Id, 1, "Later node", node2.Id, 100m);
        laterNode.PlannedInvoiceDate = date.AddDays(-10);
        var unlinkedEarlierDate = LegacyPlan(contract.Id, 3, "Unlinked earlier date", null, 100m);
        unlinkedEarlierDate.PlannedInvoiceDate = date.AddDays(-20);
        var unlinkedLaterDate = LegacyPlan(contract.Id, 5, "Unlinked later date", null, 100m);
        unlinkedLaterDate.PlannedInvoiceDate = date.AddDays(-10);
        _db.InvoicePlans.AddRange(sameNodeLaterSequence, sameNodeEarlierSequence, laterNode, unlinkedEarlierDate, unlinkedLaterDate);
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        var queryOrdered = await _db.InvoicePlans.AsNoTracking()
            .Include(plan => plan.ProjectNode)
            .Where(plan => plan.SalesContractId == contract.Id)
            .OrderByBusinessDisplay()
            .Select(plan => plan.StageName)
            .ToArrayAsync();
        var memoryPlans = await _db.InvoicePlans.AsNoTracking().Include(plan => plan.ProjectNode)
            .Where(plan => plan.SalesContractId == contract.Id).ToListAsync();
        var memoryOrdered = memoryPlans.OrderByBusinessDisplay().Select(plan => plan.StageName).ToArray();
        var expected = new[]
        {
            "Same node earlier raw sequence", "Same node later raw sequence", "Later node",
            "Unlinked earlier date", "Unlinked later date"
        };

        CollectionAssert.AreEqual(expected, queryOrdered);
        CollectionAssert.AreEqual(expected, memoryOrdered);
        CollectionAssert.AreEquivalent(new[] { 1, 2, 3, 4, 5 },
            await _db.InvoicePlans.Where(plan => plan.SalesContractId == contract.Id).Select(plan => plan.Sequence).ToArrayAsync());
    }

    [TestMethod]
    public async Task ReferencedPlanCannotBeEditedOrDeletedAndUnreferencedDeleteKeepsSequences()
    {
        var contract = await CreateDraftContractAsync(1000m);
        var first = await _service.AddInvoicePlanAsync(contract.Id, "First", null, 300m, DateTime.UtcNow.Date, null, null, _finance);
        _db.ChangeTracker.Clear();
        var second = await _service.AddInvoicePlanAsync(contract.Id, "Second", null, 300m, DateTime.UtcNow.Date, null, null, _finance);
        _db.ChangeTracker.Clear();
        var third = await _service.AddInvoicePlanAsync(contract.Id, "Third", null, 300m, DateTime.UtcNow.Date, null, null, _finance);
        var reference = new InvoiceApplication
        {
            ApplicationNo = $"REF-{Guid.NewGuid():N}"[..20], SalesContractId = contract.Id,
            InvoicePlanId = first.Id, ApplicantId = _applicant.Id, ApplicantDisplayName = _applicant.DisplayName,
            RequestedAmount = 10m, Currency = "CNY", RequestedInvoiceDate = DateTime.UtcNow.Date
        };
        _db.InvoiceApplications.Add(reference);
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();
        first = await _db.InvoicePlans.SingleAsync(plan => plan.Id == first.Id);
        second = await _db.InvoicePlans.SingleAsync(plan => plan.Id == second.Id);

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _service.EditInvoicePlanAsync(
            contract.Id, first.Id, first.Version, first.StageName, null, first.PlannedAmount,
            first.PlannedInvoiceDate, null, null, _finance));
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            _service.DeleteInvoicePlanAsync(contract.Id, first.Id, first.Version, _finance));
        await _service.DeleteInvoicePlanAsync(contract.Id, second.Id, second.Version, _finance);
        _db.ChangeTracker.Clear();
        CollectionAssert.AreEqual(new[] { 1, 3 }, await _db.InvoicePlans.Where(plan => plan.SalesContractId == contract.Id)
            .OrderBy(plan => plan.Sequence).Select(plan => plan.Sequence).ToArrayAsync());
        Assert.IsTrue(await _db.AuditEntries.AnyAsync(entry => entry.TargetType == "InvoicePlan" && entry.TargetId == second.Id.ToString() && entry.Action == "Deleted"));
        Assert.IsTrue(await _db.OutboxMessages.AnyAsync(message => message.Type == "InvoicePlanDeleted" && message.PayloadJson.Contains($"\"PlanId\":{second.Id}")));
    }

    [TestMethod]
    public async Task ConcurrentSameNodeAddsCannotBothSucceed()
    {
        var node = await AddNodeAsync(1, "Only node");
        var contract = await CreateDraftContractAsync(1000m);
        var options = new DbContextOptionsBuilder<SqliteContext>().UseSqlite(_connection).Options;
        await using var secondDb = new SqliteContext(options);
        var secondService = new BillingService(secondDb, new DocumentSequenceService(secondDb),
            new AuditService(secondDb), new OutboxService(secondDb),
            new Aiursoft.EmployeeCenter.Services.Currencies.CurrencyService(secondDb));
        var firstTask = _service.AddInvoicePlanAsync(contract.Id, "First", node.Id, 500m,
            DateTime.UtcNow.Date, null, null, _finance);
        var secondTask = secondService.AddInvoicePlanAsync(contract.Id, "Second", node.Id, 500m,
            DateTime.UtcNow.Date, null, null, _finance);
        var results = await Task.WhenAll(CaptureAsync(firstTask), CaptureAsync(secondTask));

        Assert.AreEqual(1, results.Count(error => error == null));
        Assert.AreEqual(1, await _db.InvoicePlans.CountAsync(plan => plan.SalesContractId == contract.Id));
    }

    [TestMethod]
    public async Task ConcurrentAddsCannotExceedContractTotal()
    {
        var contract = await CreateDraftContractAsync(1000m);
        var options = new DbContextOptionsBuilder<SqliteContext>().UseSqlite(_connection).Options;
        await using var secondDb = new SqliteContext(options);
        var secondService = new BillingService(secondDb, new DocumentSequenceService(secondDb),
            new AuditService(secondDb), new OutboxService(secondDb),
            new Aiursoft.EmployeeCenter.Services.Currencies.CurrencyService(secondDb));
        var firstTask = _service.AddInvoicePlanAsync(contract.Id, "First", null, 600m,
            DateTime.UtcNow.Date, null, null, _finance);
        var secondTask = secondService.AddInvoicePlanAsync(contract.Id, "Second", null, 600m,
            DateTime.UtcNow.Date, null, null, _finance);
        var results = await Task.WhenAll(CaptureAsync(firstTask), CaptureAsync(secondTask));

        Assert.AreEqual(1, results.Count(error => error == null));
        Assert.AreEqual(600m, await _db.InvoicePlans.Where(plan => plan.SalesContractId == contract.Id)
            .SumAsync(plan => plan.PlannedAmount));
    }

    private static async Task<Exception?> CaptureAsync(Task task)
    {
        try { await task; return null; }
        catch (Exception exception) { return exception; }
    }

    private async Task<Guid> AddIssuedInvoiceAttachmentAsync(string fileName = "issued.pdf")
    {
        var attachment = new Attachment
        {
            StoragePath = $"issued-invoices/{Guid.NewGuid():N}-{fileName}",
            OriginalFileName = fileName,
            Size = 1,
            Sha256 = Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N"),
            UploadedById = _finance.Id,
            UploadedByDisplayName = _finance.DisplayName
        };
        _db.Attachments.Add(attachment);
        await _db.SaveChangesAsync();
        return attachment.Id;
    }

    private async Task<SalesContract> CreateDraftContractAsync(decimal amount) => await _service.CreateContractAsync(
        $"SC-{Guid.NewGuid():N}"[..20], "Invoice plan contract", _project.Id, _seller.Id, _customer.Id,
        null, "CNY", amount, 0.1m, true, "Service", null, DateTime.UtcNow.Date, null,
        _projectManager.Id, _finance, true);

    private async Task<ProjectNode> AddNodeAsync(int sequence, string name)
    {
        var node = new ProjectNode { ProjectId = _project.Id, Sequence = sequence, Name = name };
        _db.ProjectNodes.Add(node);
        await _db.SaveChangesAsync();
        return node;
    }

    private static InvoicePlan LegacyPlan(Guid contractId, int sequence, string stage, int? nodeId, decimal amount) => new()
    {
        SalesContractId = contractId, Sequence = sequence, StageName = stage, ProjectNodeId = nodeId,
        PlannedAmount = amount, PlannedInvoiceDate = DateTime.UtcNow.Date
    };

    private async Task<SalesContract> CreateActiveContractAsync(decimal amount)
    {
        var contract = await _service.CreateContractAsync(
            "SC-2026-0001", "Software Contract", _project.Id, _seller.Id, _customer.Id,
            null, "CNY", amount, 0.1m, true, "Software service", "30 days",
            DateTime.UtcNow.Date, null, _projectManager.Id, _finance, canViewPrivateArchives: true);
        await _service.AddInvoicePlanAsync(
            contract.Id, "Acceptance", null, amount, DateTime.UtcNow.Date.AddDays(7),
            DateTime.UtcNow.Date.AddDays(37), "Project acceptance", _finance);
        _db.ChangeTracker.Clear();
        contract = await _db.SalesContracts.SingleAsync(item => item.Id == contract.Id);
        await _service.ActivateContractAsync(contract.Id, contract.Version, _finance);
        _db.ChangeTracker.Clear();
        return await _db.SalesContracts.SingleAsync(item => item.Id == contract.Id);
    }

    private async Task<(SalesContract Contract, InvoiceApplication Application)> CreateApprovedApplicationAsync(
        decimal amount,
        decimal taxRate,
        string? contractNo = null)
    {
        var contract = await _service.CreateContractAsync(
            contractNo ?? $"SC-{Guid.NewGuid():N}"[..20], "Invoice recording contract", _project.Id, _seller.Id, _customer.Id,
            null, "CNY", amount, taxRate, true, "Software service", "30 days",
            DateTime.UtcNow.Date, null, _projectManager.Id, _finance, canViewPrivateArchives: true);
        await _service.AddInvoicePlanAsync(
            contract.Id, "Acceptance", null, amount, DateTime.UtcNow.Date,
            DateTime.UtcNow.Date.AddDays(30), null, _finance);
        _db.ChangeTracker.Clear();
        contract = await _db.SalesContracts.SingleAsync(item => item.Id == contract.Id);
        await _service.ActivateContractAsync(contract.Id, contract.Version, _finance);
        _db.ChangeTracker.Clear();
        var application = await _service.CreateApplicationDraftAsync(
            contract.Id, null, amount, DateTime.UtcNow.Date, null, _applicant);
        await _service.SubmitApplicationAsync(application.Id, application.Version, _applicant);
        _db.ChangeTracker.Clear();
        var projectTask = await _db.InvoiceApprovalTasks.SingleAsync(task =>
            task.InvoiceApplicationId == application.Id && task.StepType == InvoiceApprovalStepType.ProjectManager);
        await _service.ActOnApplicationAsync(projectTask.Id, InvoiceApprovalTaskStatus.Approved, null, _projectManager, false, false);
        _db.ChangeTracker.Clear();
        var financeTask = await _db.InvoiceApprovalTasks.SingleAsync(task =>
            task.InvoiceApplicationId == application.Id && task.StepType == InvoiceApprovalStepType.Finance);
        await _service.ActOnApplicationAsync(financeTask.Id, InvoiceApprovalTaskStatus.Approved, null, _finance, true, false);
        _db.ChangeTracker.Clear();
        return (
            await _db.SalesContracts.SingleAsync(item => item.Id == contract.Id),
            await _db.InvoiceApplications.SingleAsync(item => item.Id == application.Id));
    }

    private static User CreateUser(string id, string displayName) => new()
    {
        Id = id,
        UserName = id,
        DisplayName = displayName,
        AvatarRelativePath = User.DefaultAvatarPath
    };
}
