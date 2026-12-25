using Aiursoft.EmployeeCenter.Services.Auditing;
using Aiursoft.EmployeeCenter.Services.Messaging;
using Aiursoft.EmployeeCenter.Services.Payments;
using Aiursoft.EmployeeCenter.Services.ProjectFinance;
using Aiursoft.EmployeeCenter.Services.ProjectManagement;
using Aiursoft.EmployeeCenter.Sqlite;
using Microsoft.Data.Sqlite;

namespace Aiursoft.EmployeeCenter.Tests;

[TestClass]
public class PaymentBudgetServiceTests
{
    private SqliteConnection _connection = null!;
    private SqliteContext _db = null!;
    private ProjectFinanceService _financeService = null!;
    private PaymentService _paymentService = null!;
    private User _requester = null!;
    private User _manager = null!;
    private User _finance = null!;
    private CompanyEntity _company = null!;
    private CostObject _costObject = null!;
    private FinanceAccount _bank = null!;
    private FinanceAccount _expense = null!;

    [TestInitialize]
    public async Task Initialize()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        await _connection.OpenAsync();
        _db = new SqliteContext(new DbContextOptionsBuilder<SqliteContext>().UseSqlite(_connection).Options);
        await _db.Database.EnsureCreatedAsync();
        _requester = User("payment-requester", "Payment Requester");
        _requester.BankName = "Test Bank - Suzhou Branch";
        _requester.BankAccountName = "Payment Requester";
        _requester.BankAccount = "6222022026000123456";
        _manager = User("payment-manager", "Payment Manager");
        _finance = User("payment-finance", "Payment Finance");
        _requester.ManagerId = _manager.Id;
        _company = new CompanyEntity { CompanyName = "Payment Company", EntityCode = "PAYMENT-COMPANY", CreateLedger = true, CanOwnProjects = true };
        var customer = new Customer { Code = "PAYMENT-CUSTOMER", LegalName = "Payment Customer", CompanyEntity = new CompanyEntity { CompanyName = "Test Customer Company", EntityCode = $"TEST-CUSTOMER-{Guid.NewGuid():N}", CustomerCode = $"TEST-CUSTOMER-{Guid.NewGuid():N}", CanBeCustomer = true, IsActive = true } };
        var project = new Project { Code = "PRJ-PAYMENT", Name = "Payment Project", Type = ProjectType.SoftwareDevelopment, Status = ProjectStatus.Active, Customer = customer, OwningCompanyEntity = _company, ManagerId = _manager.Id, Currency = "CNY" };
        _costObject = new CostObject { Code = project.Code, Name = project.Name, Kind = CostObjectKind.Project, CompanyEntity = _company, Currency = "CNY", Project = project };
        project.CostObject = _costObject;
        project.Members.Add(new ProjectMember
        {
            UserId = _requester.Id,
            UserDisplayName = _requester.DisplayName,
            Role = ProjectMemberRole.Member
        });
        _bank = new FinanceAccount { AccountName = "Payment Bank", AccountType = FinanceAccountType.Asset, CompanyEntity = _company, Currency = "CNY" };
        _expense = new FinanceAccount { AccountName = "Payment Expense", AccountType = FinanceAccountType.Expense, CompanyEntity = _company, Currency = "CNY" };
        _db.AddRange(_requester, _manager, _finance, project, _bank, _expense,
            new CurrencyDefinition { Code = "CNY", Name = "Chinese Yuan", Symbol = "¥" });
        await _db.SaveChangesAsync();
        var audit = new AuditService(_db); var outbox = new OutboxService(_db); var sequence = new DocumentSequenceService(_db);
        _financeService = new ProjectFinanceService(_db, audit, outbox, new Services.Currencies.CurrencyService(_db));
        _paymentService = new PaymentService(_db, sequence, _financeService, audit, outbox, new Services.Currencies.CurrencyService(_db));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task UncoveredExpensePaymentCannotExecuteOrWriteLedgerCostsOrAudit(bool missingCompanyItem)
    {
        var claim = new ExpenseClaim
        {
            ClaimNo = "EXP-LEGACY-UNPAID", Title = "Previously approved", SubmitterId = _requester.Id,
            SubmitterDisplayName = _requester.DisplayName, CompanyEntityId = _company.Id, ClaimCurrency = "CNY",
            BusinessStatus = ExpenseClaimBusinessStatus.PaymentPending, ApprovalStatus = ExpenseApprovalStatus.Approved,
            PaymentStatus = ExpensePaymentStatus.Pending, InvoiceComplianceStatus = ExpenseInvoiceComplianceStatus.Compliant,
            SubmittedTotal = 125m, ApprovedTotal = 125m
        };
        foreach (var (amount, method) in new[] { (100m, ExpensePaymentSourceCodes.EmployeePersonalAdvance), (25m, ExpensePaymentSourceCodes.CompanyBankTransfer) })
        {
            var item = new ExpenseItem
            {
                Sequence = claim.Items.Count + 1, ExpenseDate = DateTime.UtcNow.Date, CategoryCode = "Other", Description = "Historical item",
                OriginalAmount = amount, ReimbursableAmount = amount, PaymentMethod = method, PaidById = _requester.Id
            };
            item.CostObjectId = _costObject.Id;
            item.NoInvoiceException = new ExpenseNoInvoiceException
            {
                Status = NoInvoiceExceptionStatus.Approved, ReasonCode = NoInvoiceReasonCode.Emergency,
                Explanation = "Historical exemption", RequestedById = _requester.Id, RequestedByDisplayName = _requester.DisplayName
            };
            claim.Items.Add(item);
        }
        var payment = new Payment
        {
            PaymentNo = "PAY-LEGACY-UNPAID", CompanyEntityId = _company.Id, ExpenseClaim = claim, Purpose = PaymentPurpose.ExpenseClaim,
            RequestedById = _requester.Id, PayeeUserId = _requester.Id, Amount = 100m, Currency = "CNY", Description = "Old payment",
            BusinessStatus = PaymentBusinessStatus.Approved, ApprovalStatus = PaymentApprovalStatus.Approved, ExecutionStatus = PaymentExecutionStatus.Pending
        };
        _db.Add(payment);
        await _db.SaveChangesAsync();
        if (missingCompanyItem)
        {
            await ExpenseInvoiceFixture.AddConfirmedAsync(_db, claim.Id);
            var companyDocument = await _db.InvoiceDocuments.SingleAsync(value => value.ExpenseClaimId == claim.Id && value.GrossAmount == 25m);
            companyDocument.ExpenseItemId = null;
            await _db.SaveChangesAsync();
        }
        var error = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _paymentService.ExecuteAsync(payment.Id, _bank.Id, _expense.Id, _finance));
        Assert.AreEqual(Services.Expenses.ExpenseInvoiceCompliance.RequiredMessage, error.Message);
        Assert.IsFalse(_db.ChangeTracker.HasChanges());
        _db.ChangeTracker.Clear();
        Assert.AreEqual(0, await _db.Transactions.CountAsync());
        Assert.AreEqual(0, await _db.ProjectCosts.CountAsync());
        Assert.AreEqual(0, await _db.AuditEntries.CountAsync());
        Assert.AreEqual(0, await _db.OutboxMessages.CountAsync());
        Assert.AreEqual(PaymentExecutionStatus.Pending, (await _db.Payments.FindAsync(payment.Id))!.ExecutionStatus);
        Assert.AreEqual(ExpenseClaimBusinessStatus.PaymentPending, (await _db.ExpenseClaims.FindAsync(claim.Id))!.BusinessStatus);
    }

    [TestMethod]
    public async Task UncoveredApprovedClaimCannotCreatePayment()
    {
        var claim = new ExpenseClaim
        {
            ClaimNo = "EXP-MISSING-INVOICE", Title = "Uncovered", SubmitterId = _requester.Id,
            SubmitterDisplayName = _requester.DisplayName, CompanyEntityId = _company.Id, ClaimCurrency = "CNY",
            BusinessStatus = ExpenseClaimBusinessStatus.PaymentPending, ApprovalStatus = ExpenseApprovalStatus.Approved,
            SubmittedTotal = 100m, ApprovedTotal = 100m
        };
        claim.Items.Add(new ExpenseItem { Sequence = 1, ExpenseDate = DateTime.UtcNow.Date, CategoryCode = "Other", Description = "Uncovered",
            OriginalAmount = 100m, ReimbursableAmount = 100m });
        _db.Add(claim); await _db.SaveChangesAsync();
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _paymentService.CreateForApprovedExpenseClaimAsync(claim, _finance));
        Assert.IsFalse(_db.ChangeTracker.HasChanges());
        Assert.AreEqual(0, await _db.Payments.CountAsync());
        Assert.AreEqual(0, await _db.AuditEntries.CountAsync());
        Assert.AreEqual(0, await _db.OutboxMessages.CountAsync());
    }

    [TestCleanup]
    public async Task Cleanup() { await _db.DisposeAsync(); await _connection.DisposeAsync(); }

    [TestMethod]
    public async Task BudgetRejectsOverPrecisionWhenClientValidationIsBypassed()
    {
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            _financeService.CreateAndActivateBudgetAsync(_costObject.ProjectId!.Value, 1.234m, DateTime.UtcNow.Date, null, _finance));
        Assert.AreEqual(0, await _db.ProjectBudgets.CountAsync());
    }

    [TestMethod]
    public async Task DirectPaymentRejectsOverPrecisionWhenClientValidationIsBypassed()
    {
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            _paymentService.CreateDirectPaymentDraftAsync(_company.Id, null, "Supplier", 1.234m, "CNY", "Crafted POST",
                new Dictionary<int, decimal> { [_costObject.Id] = 1.234m }, _requester));
        Assert.AreEqual(0, await _db.Payments.CountAsync());
    }

    [TestMethod]
    public async Task BudgetActivationRejectsInactiveProjectCurrencyWithoutMutation()
    {
        var currency = await _db.CurrencyDefinitions.FindAsync("CNY");
        currency!.IsActive = false;
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            _financeService.CreateAndActivateBudgetAsync(
                _costObject.ProjectId!.Value, 500m, DateTime.UtcNow.Date, null, _finance));
        Assert.AreEqual(0, await _db.ProjectBudgets.CountAsync());
        Assert.AreEqual(0m, (await _db.Projects.FindAsync(_costObject.ProjectId))!.BudgetAmount);
    }

    [TestMethod]
    public async Task BudgetActivationRejectsStaleProjectFinanceLock()
    {
        var trackedProject = _costObject.Project!;
        await _db.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE Projects SET Version = Version + 1 WHERE Id = {trackedProject.Id}");

        await Assert.ThrowsExactlyAsync<DbUpdateConcurrencyException>(() =>
            _financeService.CreateAndActivateBudgetAsync(
                trackedProject.Id, 500m, DateTime.UtcNow.Date, null, _finance));
        _db.ChangeTracker.Clear();
        Assert.AreEqual(0, await _db.ProjectBudgets.CountAsync(budget => budget.ProjectId == trackedProject.Id));
    }

    [TestMethod]
    public async Task DirectPaymentCommitsBudgetThenBecomesActualOnExecution()
    {
        await _financeService.CreateAndActivateBudgetAsync(_costObject.ProjectId!.Value, 1000m, DateTime.UtcNow.Date, null, _finance);
        var payment = await _paymentService.CreateDirectPaymentDraftAsync(_company.Id, null, "Supplier", 400m, "CNY", "Cloud service", new Dictionary<int, decimal> { [_costObject.Id] = 400m }, _requester);
        await _paymentService.SubmitDirectPaymentAsync(payment.Id, payment.Version, _requester);
        _db.ChangeTracker.Clear();
        var summary = await _financeService.GetBudgetSummaryAsync(_costObject.ProjectId.Value);
        Assert.AreEqual(400m, summary.Committed);
        Assert.AreEqual(600m, summary.Available);
        var managerTask = await _db.PaymentApprovalTasks.SingleAsync(item => item.PaymentId == payment.Id && item.StepType == PaymentApprovalStepType.ProjectManager);
        await _paymentService.ActAsync(managerTask.Id, PaymentApprovalTaskStatus.Approved, "Approved", _manager, false);
        _db.ChangeTracker.Clear();
        var financeTask = await _db.PaymentApprovalTasks.SingleAsync(item => item.PaymentId == payment.Id && item.StepType == PaymentApprovalStepType.Finance);
        await _paymentService.ActAsync(financeTask.Id, PaymentApprovalTaskStatus.Approved, "Finance approved", _finance, true);
        _db.ChangeTracker.Clear();
        var executor = User("payment-executor", "Payment Executor");
        _db.Users.Add(executor);
        await _db.SaveChangesAsync();
        await _paymentService.ExecuteAsync(payment.Id, _bank.Id, _expense.Id, executor);
        _db.ChangeTracker.Clear();
        summary = await _financeService.GetBudgetSummaryAsync(_costObject.ProjectId.Value);
        Assert.AreEqual(0m, summary.Committed);
        Assert.AreEqual(400m, summary.Actual);
        Assert.AreEqual(600m, summary.Available);
        Assert.AreEqual(1, await _db.ProjectCosts.CountAsync());
        Assert.AreEqual(ProjectCostStatus.Actual, (await _db.ProjectCosts.SingleAsync()).Status);
        Assert.IsNotNull((await _db.Payments.FindAsync(payment.Id))?.LedgerTransactionId);
    }

    [TestMethod]
    public async Task EmployeeReimbursementRequiresSnapshotAndExecutionEvidence()
    {
        var claim = new ExpenseClaim
        {
            ClaimNo = "EXP-EVIDENCE-REQUIRED", Title = "Evidence required", SubmitterId = _requester.Id,
            SubmitterDisplayName = _requester.DisplayName, CompanyEntityId = _company.Id, ClaimCurrency = "CNY",
            BusinessStatus = ExpenseClaimBusinessStatus.PaymentPending, ApprovalStatus = ExpenseApprovalStatus.Approved,
            PaymentStatus = ExpensePaymentStatus.Pending, InvoiceComplianceStatus = ExpenseInvoiceComplianceStatus.Compliant,
            SubmittedTotal = 100m, ApprovedTotal = 100m
        };
        claim.Items.Add(new ExpenseItem
        {
            Sequence = 1, ExpenseDate = DateTime.UtcNow.Date, CategoryCode = "Other", Description = "Evidence required",
            OriginalAmount = 100m, ReimbursableAmount = 100m, PaymentMethod = ExpensePaymentSourceCodes.EmployeePersonalAdvance,
            PaidById = _requester.Id, PaidByDisplayName = _requester.DisplayName, CostObjectId = _costObject.Id
        });
        _db.Add(claim);
        await _db.SaveChangesAsync();
        await ExpenseInvoiceFixture.AddConfirmedAsync(_db, claim.Id);

        var payment = await _paymentService.CreateForApprovedExpenseClaimAsync(claim, _finance);
        Assert.IsNotNull(payment);
        Assert.AreEqual("Test Bank - Suzhou Branch", payment.RecipientBankNameSnapshot);
        Assert.AreEqual("Payment Requester", payment.RecipientAccountNameSnapshot);
        Assert.AreEqual("3456", payment.RecipientAccountLast4);
        Assert.AreEqual(PaymentEvidenceStatus.Pending, payment.EvidenceStatus);
        await _db.SaveChangesAsync();

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            _paymentService.ExecuteAsync(payment.Id, _bank.Id, _expense.Id, _finance));
        Assert.AreEqual(0, await _db.Transactions.CountAsync());

        await _paymentService.ExecuteAsync(payment.Id, _bank.Id, _expense.Id, "BANK-REF-001", "ledger-vouchers/payment.pdf", _finance);
        _db.ChangeTracker.Clear();
        var executed = await _db.Payments.FindAsync(payment.Id);
        Assert.IsNotNull(executed);
        Assert.AreEqual(PaymentEvidenceStatus.Complete, executed.EvidenceStatus);
        Assert.AreEqual("BANK-REF-001", executed.BankTransferReference);
        Assert.AreEqual("ledger-vouchers/payment.pdf", executed.PaymentVoucherPath);
        Assert.AreEqual(PaymentExecutionStatus.Paid, executed.ExecutionStatus);
    }

    [TestMethod]
    public async Task FirstBudgetAdoptsExistingUncontrolledCommitment()
    {
        var payment = await _paymentService.CreateDirectPaymentDraftAsync(
            _company.Id, null, "Supplier", 200m, "CNY", "Initially uncontrolled",
            new Dictionary<int, decimal> { [_costObject.Id] = 200m }, _requester);
        await _paymentService.SubmitDirectPaymentAsync(payment.Id, payment.Version, _requester);
        _db.ChangeTracker.Clear();
        Assert.AreEqual(0, await _db.ProjectBudgetCommitments.CountAsync());
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            _financeService.CreateAndActivateBudgetAsync(
                _costObject.ProjectId!.Value, 199m, DateTime.UtcNow.Date, null, _finance));
        _db.ChangeTracker.Clear();

        await _financeService.CreateAndActivateBudgetAsync(
            _costObject.ProjectId!.Value, 500m, DateTime.UtcNow.Date, null, _finance);
        _db.ChangeTracker.Clear();
        var summary = await _financeService.GetBudgetSummaryAsync(_costObject.ProjectId.Value);
        Assert.AreEqual(200m, summary.Committed);
        Assert.AreEqual(300m, summary.Available);
        Assert.AreEqual(1, await _db.ProjectBudgetCommitments.CountAsync(commitment =>
            commitment.SourceId == payment.Id.ToString() && commitment.Status == BudgetCommitmentStatus.Active));
    }

    [TestMethod]
    public async Task PayeeCannotBePaymentApprover()
    {
        var payment = await _paymentService.CreateDirectPaymentDraftAsync(
            _company.Id, _manager.Id, null, 100m, "CNY", "Manager is payee",
            new Dictionary<int, decimal> { [_costObject.Id] = 100m }, _requester);

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            _paymentService.SubmitDirectPaymentAsync(payment.Id, payment.Version, _requester));
        Assert.AreEqual(PaymentBusinessStatus.Draft, (await _db.Payments.FindAsync(payment.Id))?.BusinessStatus);
        Assert.AreEqual(0, await _db.ProjectCosts.CountAsync(cost => cost.SourceId == payment.Id.ToString()));
    }

    [TestMethod]
    public async Task BudgetBlocksOverCommitment()
    {
        await _financeService.CreateAndActivateBudgetAsync(_costObject.ProjectId!.Value, 100m, DateTime.UtcNow.Date, null, _finance);
        var payment = await _paymentService.CreateDirectPaymentDraftAsync(_company.Id, null, "Supplier", 120m, "CNY", "Over budget", new Dictionary<int, decimal> { [_costObject.Id] = 120m }, _requester);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            _paymentService.SubmitDirectPaymentAsync(payment.Id, payment.Version, _requester));
        Assert.AreEqual(0, await _db.ProjectCosts.CountAsync());
        Assert.AreEqual(0, await _db.ProjectBudgetCommitments.CountAsync());
    }

    [TestMethod]
    public async Task ReturnedPaymentCanBeResubmittedWithoutDuplicatingCostOrCommitment()
    {
        await _financeService.CreateAndActivateBudgetAsync(_costObject.ProjectId!.Value, 500m, DateTime.UtcNow.Date, null, _finance);
        var payment = await _paymentService.CreateDirectPaymentDraftAsync(
            _company.Id, null, "Supplier", 200m, "CNY", "Return and resubmit",
            new Dictionary<int, decimal> { [_costObject.Id] = 200m }, _requester);
        await _paymentService.SubmitDirectPaymentAsync(payment.Id, payment.Version, _requester);
        _db.ChangeTracker.Clear();
        var firstTask = await _db.PaymentApprovalTasks.SingleAsync(item =>
            item.PaymentId == payment.Id && item.StepType == PaymentApprovalStepType.ProjectManager && item.Attempt == 1);
        await _paymentService.ActAsync(firstTask.Id, PaymentApprovalTaskStatus.Returned, "Correct details", _manager, false);
        _db.ChangeTracker.Clear();
        var released = await _financeService.GetBudgetSummaryAsync(_costObject.ProjectId.Value);
        Assert.AreEqual(0m, released.Committed);

        var returnedPayment = await _db.Payments.FindAsync(payment.Id);
        await _paymentService.SubmitDirectPaymentAsync(payment.Id, returnedPayment!.Version, _requester);
        _db.ChangeTracker.Clear();
        var restored = await _financeService.GetBudgetSummaryAsync(_costObject.ProjectId.Value);
        Assert.AreEqual(200m, restored.Committed);
        Assert.AreEqual(300m, restored.Available);
        Assert.AreEqual(1, await _db.ProjectCosts.CountAsync(cost => cost.SourceId == payment.Id.ToString()));
        Assert.AreEqual(ProjectCostStatus.Committed, await _db.ProjectCosts
            .Where(cost => cost.SourceId == payment.Id.ToString()).Select(cost => cost.Status).SingleAsync());
        Assert.AreEqual(1, await _db.ProjectBudgetCommitments.CountAsync(commitment => commitment.SourceId == payment.Id.ToString()));
        Assert.AreEqual(BudgetCommitmentStatus.Active, await _db.ProjectBudgetCommitments
            .Where(commitment => commitment.SourceId == payment.Id.ToString()).Select(commitment => commitment.Status).SingleAsync());
        Assert.AreEqual(2, await _db.PaymentApprovalTasks
            .Where(task => task.PaymentId == payment.Id && task.StepType == PaymentApprovalStepType.ProjectManager)
            .MaxAsync(task => task.Attempt));
    }

    [TestMethod]
    public async Task RejectedPaymentReleasesBudgetCommitment()
    {
        await _financeService.CreateAndActivateBudgetAsync(_costObject.ProjectId!.Value, 500m, DateTime.UtcNow.Date, null, _finance);
        var payment = await _paymentService.CreateDirectPaymentDraftAsync(_company.Id, null, "Supplier", 200m, "CNY", "Rejected", new Dictionary<int, decimal> { [_costObject.Id] = 200m }, _requester);
        await _paymentService.SubmitDirectPaymentAsync(payment.Id, payment.Version, _requester);
        _db.ChangeTracker.Clear();
        var task = await _db.PaymentApprovalTasks.SingleAsync(item => item.PaymentId == payment.Id && item.StepType == PaymentApprovalStepType.ProjectManager);
        await _paymentService.ActAsync(task.Id, PaymentApprovalTaskStatus.Rejected, "No", _manager, false);
        _db.ChangeTracker.Clear();
        var summary = await _financeService.GetBudgetSummaryAsync(_costObject.ProjectId.Value);
        Assert.AreEqual(0m, summary.Committed);
        Assert.AreEqual(500m, summary.Available);
        Assert.AreEqual(ProjectCostStatus.Reversed, (await _db.ProjectCosts.SingleAsync()).Status);
    }

    private static User User(string id, string displayName) => new() { Id = id, UserName = id, DisplayName = displayName, AvatarRelativePath = Entities.User.DefaultAvatarPath };
}
