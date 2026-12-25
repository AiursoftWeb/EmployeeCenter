using Aiursoft.EmployeeCenter.Services.Auditing;
using Aiursoft.EmployeeCenter.Services.Currencies;
using Aiursoft.EmployeeCenter.Services.Messaging;
using Aiursoft.EmployeeCenter.Services.ProjectFinance;
using Aiursoft.EmployeeCenter.Services.ProjectManagement;
using Aiursoft.EmployeeCenter.Services.Receipts;
using Aiursoft.EmployeeCenter.Sqlite;
using Microsoft.Data.Sqlite;

namespace Aiursoft.EmployeeCenter.Tests;

[TestClass]
public class ProjectFinanceDashboardServiceTests
{
    private SqliteConnection _connection = null!;
    private SqliteContext _db = null!;
    private ProjectFinanceDashboardService _service = null!;
    private Project _project = null!;
    private Project _otherProject = null!;
    private CompanyEntity _company = null!;
    private Customer _customer = null!;
    private User _user = null!;

    [TestInitialize]
    public async Task Initialize()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        await _connection.OpenAsync();
        _db = new SqliteContext(new DbContextOptionsBuilder<SqliteContext>().UseSqlite(_connection).Options);
        await _db.Database.EnsureCreatedAsync();
        _user = new User
        {
            Id = "dashboard-user",
            UserName = "dashboard-user",
            DisplayName = "Dashboard User",
            AvatarRelativePath = User.DefaultAvatarPath
        };
        _company = new CompanyEntity { CompanyName = "Dashboard Company", EntityCode = "DASHBOARD-COMPANY", CreateLedger = true, CanOwnProjects = true };
        _customer = new Customer { Code = "DASHBOARD-CUSTOMER", LegalName = "Dashboard Customer", CompanyEntity = new CompanyEntity { CompanyName = "Test Customer Company", EntityCode = $"TEST-CUSTOMER-{Guid.NewGuid():N}", CustomerCode = $"TEST-CUSTOMER-{Guid.NewGuid():N}", CanBeCustomer = true, IsActive = true } };
        _project = Project("PRJ-DASHBOARD", "Dashboard Project", _company, _customer, _user.Id);
        _otherProject = Project("PRJ-DASH-OTHER", "Other Project", _company, _customer, _user.Id);
        _db.AddRange(_user, _project, _otherProject);
        await _db.SaveChangesAsync();
        _service = new ProjectFinanceDashboardService(_db);
    }

    [TestCleanup]
    public async Task Cleanup()
    {
        await _db.DisposeAsync();
        await _connection.DisposeAsync();
    }

    private async Task<(ProjectFinanceService Finance, PurchaseContract Contract)> BudgetArrangement(decimal budget = 100m)
    {
        _db.CurrencyDefinitions.Add(new CurrencyDefinition { Code = "CNY", Name = "Yuan", Symbol = "¥", DecimalPlaces = 2 });
        var contract = new PurchaseContract { ContractNo = "BUDGET-PC", Name = "Budget arrangement", Project = _project,
            BuyerCompanyEntity = _company, Supplier = new Supplier { Code = "BUDGET-S", LegalName = "Supplier" },
            Currency = "CNY", ContractAmount = 100m, PaymentTiming = ContractPaymentTiming.Staged, Status = PurchaseContractStatus.Active };
        _db.Add(contract);
        await _db.SaveChangesAsync();
        var finance = new ProjectFinanceService(_db, new AuditService(_db), new OutboxService(_db), new CurrencyService(_db));
        await finance.CreateAndActivateBudgetAsync(_project.Id, budget, DateTime.UtcNow, "Initial", _user);
        return (finance, contract);
    }

    private async Task Mutate(Func<Task> action)
    {
        await using var transaction = await _db.Database.BeginTransactionAsync();
        await action();
        await _db.SaveChangesAsync();
        await transaction.CommitAsync();
    }

    [TestMethod]
    public async Task ArrangementReservesFullTotalReleasesAndResubmitsWithoutDuplicates()
    {
        var (finance, contract) = await BudgetArrangement();
        await Mutate(() => finance.ReserveContractAsync(contract));
        await Mutate(() => finance.ReserveContractAsync(contract));
        Assert.AreEqual(0m, (await finance.GetBudgetSummaryAsync(_project.Id)).Available);
        Assert.AreEqual(0, await _db.ProjectCosts.CountAsync());
        await Mutate(() => finance.ReleaseContractAsync(contract));
        await Mutate(() => finance.ReleaseContractAsync(contract));
        Assert.AreEqual(100m, (await finance.GetBudgetSummaryAsync(_project.Id)).Available);
        await Mutate(() => finance.ReserveContractAsync(contract));
        Assert.AreEqual(1, await _db.ProjectBudgetCommitments.CountAsync());
        Assert.AreEqual(100m, (await finance.GetBudgetSummaryAsync(_project.Id)).Committed);
    }

    [TestMethod]
    public async Task ArrangementRejectsOverspendAndWrongProjectBuyerCurrency()
    {
        var (finance, contract) = await BudgetArrangement(99m);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => Mutate(() => finance.ReserveContractAsync(contract)));
        Assert.AreEqual(0, await _db.ProjectBudgetCommitments.CountAsync());
        contract.ContractAmount = 50m;
        contract.Currency = "USD";
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => Mutate(() => finance.ReserveContractAsync(contract)));
        contract.Currency = "CNY";
        contract.BuyerCompanyEntityId++;
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => Mutate(() => finance.ReserveContractAsync(contract)));
    }

    [TestMethod]
    public async Task ArrangementPartialOrderTransferReleaseAndBudgetVersionKeepSameTotal()
    {
        var (finance, contract) = await BudgetArrangement();
        await Mutate(() => finance.ReserveContractAsync(contract));
        var replacement = await finance.CreateAndActivateBudgetAsync(_project.Id, 100m, DateTime.UtcNow, "Version 2", _user);
        var order = new PurchaseOrder { OrderNo = "BUDGET-PO", PurchaseContract = contract, SupplierId = contract.SupplierId,
            BuyerCompanyEntity = _company, Currency = "CNY", TotalAmount = 40m, RequestedById = _user.Id,
            RequestedByDisplayName = "Requester", BusinessStatus = PurchaseOrderBusinessStatus.Approved };
        var line = new PurchaseOrderLine { PurchaseOrder = order, Sequence = 1, Description = "Partial", Quantity = 1, UnitPrice = 40m, GrossAmount = 40m };
        line.Allocations.Add(new PurchaseOrderAllocation { CostObject = _project.CostObject, Amount = 40m });
        _db.Add(line); await _db.SaveChangesAsync();
        await finance.ValidatePurchaseOrderBudgetAvailabilityAsync(order);
        await Mutate(() => finance.CommitPurchaseOrderAsync(order, _user));
        await Mutate(() => finance.CommitPurchaseOrderAsync(order, _user));
        Assert.AreEqual(60m, (await finance.GetContractReservationAsync(contract.Id))!.Amount);
        Assert.AreEqual(0m, (await finance.GetBudgetSummaryAsync(_project.Id)).Available);
        Assert.IsTrue(await _db.ProjectBudgetCommitments.AllAsync(item => item.ProjectBudgetId == replacement.Id));
        await Mutate(() => finance.ReleasePurchaseOrderAsync(order.Id, _user));
        await Mutate(() => finance.ReleasePurchaseOrderAsync(order.Id, _user));
        Assert.AreEqual(100m, (await finance.GetContractReservationAsync(contract.Id))!.Amount);
        await Mutate(() => finance.CommitPurchaseOrderAsync(order, _user));
        Assert.AreEqual(60m, (await finance.GetContractReservationAsync(contract.Id))!.Amount);
        Assert.AreEqual(0m, (await finance.GetBudgetSummaryAsync(_project.Id)).Available);
    }

    [TestMethod]
    public async Task CompetingArrangementCannotSpendAlreadyReservedBudget()
    {
        var (finance, contract) = await BudgetArrangement(150m);
        await Mutate(() => finance.ReserveContractAsync(contract));
        var competing = new PurchaseContract { ContractNo = "COMPETING-PC", Name = "Competing", ProjectId = contract.ProjectId,
            BuyerCompanyEntityId = contract.BuyerCompanyEntityId, SupplierId = contract.SupplierId, Currency = "CNY", ContractAmount = 60m };
        _db.Add(competing); await _db.SaveChangesAsync();
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => Mutate(() => finance.ReserveContractAsync(competing)));
        Assert.AreEqual(50m, (await finance.GetBudgetSummaryAsync(_project.Id)).Available);
        Assert.IsNull(await finance.GetContractReservationAsync(competing.Id));
    }

    [TestMethod]
    public async Task StaleBudgetWriterCannotReserveEvenWhenEnoughBudgetRemains()
    {
        var (finance, contract) = await BudgetArrangement(300m);
        await using var stale = new SqliteContext(new DbContextOptionsBuilder<SqliteContext>().UseSqlite(_connection).Options);
        await stale.Projects.SingleAsync(item => item.Id == _project.Id);
        await stale.ProjectBudgets.SingleAsync(item => item.ProjectId == _project.Id);
        var staleContract = await stale.PurchaseContracts.SingleAsync(item => item.Id == contract.Id);
        var staleFinance = new ProjectFinanceService(stale, new AuditService(stale), new OutboxService(stale), new CurrencyService(stale));
        await Mutate(() => finance.ReserveContractAsync(contract));
        await using var transaction = await stale.Database.BeginTransactionAsync();
        await Assert.ThrowsExactlyAsync<DbUpdateConcurrencyException>(() => staleFinance.ReserveContractAsync(staleContract));
        await transaction.RollbackAsync();
        Assert.AreEqual(100m, (await finance.GetBudgetSummaryAsync(_project.Id)).Committed);
    }

    [TestMethod]
    public async Task FailedOrderTransferRollsBackReservationAndActualizationNeverCountsAdvanceAsCost()
    {
        var (finance, contract) = await BudgetArrangement();
        await Mutate(() => finance.ReserveContractAsync(contract));
        var order = new PurchaseOrder { OrderNo = "ACTUAL-PO", PurchaseContract = contract, SupplierId = contract.SupplierId,
            BuyerCompanyEntity = _company, Currency = "CNY", TotalAmount = 40m, RequestedById = _user.Id,
            RequestedByDisplayName = "Requester", BusinessStatus = PurchaseOrderBusinessStatus.Approved };
        var line = new PurchaseOrderLine { PurchaseOrder = order, Sequence = 1, Description = "Partial", Quantity = 1, UnitPrice = 40m, GrossAmount = 40m };
        line.Allocations.Add(new PurchaseOrderAllocation { CostObject = _project.CostObject, Amount = 40m });
        _db.Add(line); await _db.SaveChangesAsync();
        await using (var transaction = await _db.Database.BeginTransactionAsync())
        {
            await finance.CommitPurchaseOrderAsync(order, _user);
            await transaction.RollbackAsync();
        }
        _db.ChangeTracker.Clear();
        Assert.AreEqual(100m, (await finance.GetContractReservationAsync(contract.Id))!.Amount);
        Assert.AreEqual(0, await _db.ProjectCosts.CountAsync());
        order = await _db.PurchaseOrders.Include(item => item.Lines).ThenInclude(item => item.Allocations).SingleAsync();
        await Mutate(() => finance.CommitPurchaseOrderAsync(order, _user));
        var acceptance = new DeliveryAcceptance { AcceptanceNo = "ACTUAL-DA", PurchaseOrder = order, Amount = 20m, Currency = "CNY", AcceptedAt = DateTime.UtcNow, Status = DeliveryAcceptanceStatus.Accepted };
        _db.Add(acceptance); await _db.SaveChangesAsync();
        await Mutate(() => finance.RecordDeliveryAcceptanceCostsAsync(order, acceptance, 20m,
            [new ProjectFinanceService.AcceptedPurchaseCostLine(_project.CostObject!.Id, 20m)], _user));
        var summary = await finance.GetBudgetSummaryAsync(_project.Id);
        Assert.AreEqual(80m, summary.Committed);
        Assert.AreEqual(20m, summary.Actual);
        Assert.AreEqual(0m, summary.Available);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => Mutate(() => finance.CommitPurchaseOrderAsync(order, _user)));
    }

    [TestMethod]
    public async Task LegacyArrangementIsNotBackfilledByBudgetActivationOrRelease()
    {
        var (finance, contract) = await BudgetArrangement();
        Assert.IsNull(await finance.GetContractReservationAsync(contract.Id));
        await Mutate(() => finance.ReleaseContractAsync(contract));
        Assert.AreEqual(0, await _db.ProjectBudgetCommitments.CountAsync());
        Assert.AreEqual(PurchaseContractStatus.Active, contract.Status);
        Assert.AreEqual(100m, contract.ContractAmount);
    }

    [TestMethod]
    public async Task PaidSupplierAdvancesUseOrderProjectProportionsAndIgnoreOffsets()
    {
        var supplier = new Supplier { Code = "ADV", LegalName = "Advance supplier" };
        var order = new PurchaseOrder { OrderNo = "PO-ADV", BuyerCompanyEntity = _company, Supplier = supplier,
            Currency = "CNY", TotalAmount = 200m, RequestedById = _user.Id, RequestedByDisplayName = "Requester",
            BusinessStatus = PurchaseOrderBusinessStatus.Approved, ApprovalStatus = PurchaseOrderApprovalStatus.Approved };
        var line = new PurchaseOrderLine { PurchaseOrder = order, Sequence = 1, Description = "Shared project order",
            Quantity = 1, UnitPrice = 200m, GrossAmount = 200m };
        line.Allocations.Add(new PurchaseOrderAllocation { CostObject = _project.CostObject, Amount = 150m });
        line.Allocations.Add(new PurchaseOrderAllocation { CostObject = _otherProject.CostObject, Amount = 50m });
        var contract = new PurchaseContract { ContractNo = "PC-ADV", Name = "Advance contract", Project = _project,
            BuyerCompanyEntity = _company, Supplier = supplier, Currency = "CNY", ContractAmount = 200m };
        var milestone = new PurchaseContractPaymentMilestone { PurchaseContract = contract, PurchaseOrder = order,
            Trigger = "Deposit", Amount = 141m };
        var bank = new FinanceAccount { AccountName = "Bank", AccountType = FinanceAccountType.Asset,
            CompanyEntity = _company, Currency = "CNY" };
        var advanceAccount = new FinanceAccount { AccountName = "Supplier advance", AccountType = FinanceAccountType.Asset,
            CompanyEntity = _company, Currency = "CNY", IsSupplierAdvanceAccount = true };
        var advance = new SupplierPrepayment { Milestone = milestone, CompanyEntityId = _company.Id,
            SupplierId = supplier.Id, Currency = "CNY", Amount = 141m, OffsetAmount = 141m,
            RequestedById = _user.Id, Status = SupplierPrepaymentStatus.Paid,
            LedgerTransaction = Transaction("Advance", bank, advanceAccount, 141m) };
        _db.AddRange(line, advance);
        await _db.SaveChangesAsync();

        var dashboard = await _service.GetAsync(_project.Id);
        Assert.AreEqual(105.75m, dashboard.CashPaid);
        Assert.AreEqual(-105.75m, dashboard.CashNetFlow);
        Assert.AreEqual(35.25m, (await _service.GetAsync(_otherProject.Id)).CashPaid);
        Assert.AreEqual(0m, dashboard.ActualCost);

        advance.OffsetAmount = 0;
        await _db.SaveChangesAsync();
        Assert.AreEqual(105.75m, (await _service.GetAsync(_project.Id)).CashPaid);
        advance.Status = SupplierPrepaymentStatus.Approved;
        await _db.SaveChangesAsync();
        Assert.AreEqual(0m, (await _service.GetAsync(_project.Id)).CashPaid);
    }

    [TestMethod]
    public async Task DashboardReconcilesAuthoritativeSourcesWithoutJoinMultiplication()
    {
        var includedContract = Contract("SC-DASH-1", _project, 1000m, 0.06m, true, SalesContractStatus.Active, "CNY");
        var netContract = Contract("SC-DASH-2", _project, 100m, 0.13m, false, SalesContractStatus.Active, "CNY");
        var closedContract = Contract("SC-DASH-CLOSED", _project, 500m, 0.06m, true, SalesContractStatus.Closed, "CNY");
        var foreignContract = Contract("SC-DASH-USD", _project, 100m, 0.13m, false, SalesContractStatus.Active, "USD");
        var application = Application("IA-DASH-1", includedContract, 600m);
        var issuedInvoice = Invoice("INV-DASH-ISSUED", includedContract, application, 500m, 100m, SalesInvoiceStatus.Issued);
        var receivable = new Receivable
        {
            SalesInvoice = issuedInvoice,
            Project = _project,
            Customer = _customer,
            Currency = "CNY",
            OriginalAmount = 600m,
            SettledAmount = 250m,
            DueDate = DateTime.UtcNow.Date.AddDays(30),
            Status = ReceivableStatus.PartiallySettled
        };
        issuedInvoice.Receivable = receivable;
        var voidApplication = Application("IA-DASH-VOID", includedContract, 70m);
        var voidInvoice = Invoice("INV-DASH-VOID", includedContract, voidApplication, 60m, 10m, SalesInvoiceStatus.Voided);
        var redApplication = Application("IA-DASH-RED", includedContract, 20m);
        var redInvoice = Invoice("INV-DASH-RED", includedContract, redApplication, 18m, 2m, SalesInvoiceStatus.RedAdjusted);

        var bank = new FinanceAccount { AccountName = "Dashboard Bank", AccountType = FinanceAccountType.Asset, CompanyEntity = _company, Currency = "CNY" };
        var income = new FinanceAccount { AccountName = "Dashboard Income", AccountType = FinanceAccountType.Income, CompanyEntity = _company, Currency = "CNY" };
        var expense = new FinanceAccount { AccountName = "Dashboard Expense", AccountType = FinanceAccountType.Expense, CompanyEntity = _company, Currency = "CNY" };
        var receiptTransaction = Transaction("Dashboard receipt", income, bank, 300m);
        var receipt = new Receipt
        {
            ReceiptNo = "RC-DASH-1",
            CompanyEntity = _company,
            Customer = _customer,
            FinanceAccount = bank,
            Amount = 300m,
            Currency = "CNY",
            ReceivedAt = DateTime.UtcNow.Date,
            Status = ReceiptStatus.Confirmed,
            LedgerTransaction = receiptTransaction
        };
        receipt.Allocations.Add(new ReceiptAllocation
        {
            Receivable = receivable,
            Amount = 250m,
            Status = ReceiptAllocationStatus.Active,
            AllocatedById = _user.Id
        });
        var unlinkedReceipt = new Receipt
        {
            ReceiptNo = "RC-DASH-UNLINKED",
            CompanyEntity = _company,
            Customer = _customer,
            FinanceAccount = bank,
            Amount = 30m,
            Currency = "CNY",
            ReceivedAt = DateTime.UtcNow.Date,
            Status = ReceiptStatus.Confirmed
        };
        unlinkedReceipt.Allocations.Add(new ReceiptAllocation
        {
            Receivable = receivable,
            Amount = 30m,
            Status = ReceiptAllocationStatus.Active,
            AllocatedById = _user.Id
        });
        receivable.SettledAmount = 280m;
        var cancelledReceipt = new Receipt
        {
            ReceiptNo = "RC-DASH-CANCELLED",
            CompanyEntity = _company,
            Customer = _customer,
            FinanceAccount = bank,
            Amount = 50m,
            Currency = "CNY",
            ReceivedAt = DateTime.UtcNow.Date,
            Status = ReceiptStatus.Cancelled
        };
        cancelledReceipt.Allocations.Add(new ReceiptAllocation
        {
            Receivable = receivable,
            Amount = 50m,
            Status = ReceiptAllocationStatus.Cancelled,
            AllocatedById = _user.Id
        });

        var budget = new ProjectBudget
        {
            Project = _project,
            VersionNumber = 1,
            Amount = 1000m,
            Currency = "CNY",
            Status = ProjectBudgetStatus.Active,
            EffectiveFrom = DateTime.UtcNow.Date,
            CreatedById = _user.Id
        };
        budget.Commitments.Add(new ProjectBudgetCommitment
        {
            SourceType = "DirectPayment",
            SourceId = Guid.NewGuid().ToString(),
            SourceLineId = _project.CostObject!.Id.ToString(),
            Amount = 200m,
            Status = BudgetCommitmentStatus.Active
        });
        budget.Commitments.Add(new ProjectBudgetCommitment
        {
            SourceType = "DirectPayment",
            SourceId = Guid.NewGuid().ToString(),
            SourceLineId = "released",
            Amount = 75m,
            Status = BudgetCommitmentStatus.Released
        });
        var committedCost = Cost(_project, _project.CostObject!, "committed", 200m, "CNY", ProjectCostStatus.Committed);
        var actualCost = Cost(_project, _project.CostObject!, "actual", 300m, "CNY", ProjectCostStatus.Actual);
        var reversedCost = Cost(_project, _project.CostObject!, "reversed", 40m, "CNY", ProjectCostStatus.Reversed);
        var foreignCost = Cost(_project, _project.CostObject!, "foreign", 10m, "USD", ProjectCostStatus.Actual);

        var pendingPayment = Payment("PM-DASH-PENDING", _company, 120m, PaymentBusinessStatus.Approved, PaymentExecutionStatus.Pending);
        pendingPayment.Allocations.Add(new PaymentAllocation { CostObject = _project.CostObject, Amount = 120m });
        var paidTransaction = Transaction("Dashboard payment", bank, expense, 200m);
        var paidPayment = Payment("PM-DASH-PAID", _company, 200m, PaymentBusinessStatus.Paid, PaymentExecutionStatus.Paid);
        paidPayment.LedgerTransaction = paidTransaction;
        paidPayment.PaidAt = DateTime.UtcNow.Date;
        paidPayment.Allocations.Add(new PaymentAllocation { CostObject = _project.CostObject, Amount = 180m });
        paidPayment.Allocations.Add(new PaymentAllocation { CostObject = _otherProject.CostObject, Amount = 20m });
        var invalidPaid = Payment("PM-DASH-NO-LEDGER", _company, 90m, PaymentBusinessStatus.Paid, PaymentExecutionStatus.Paid);
        invalidPaid.Allocations.Add(new PaymentAllocation { CostObject = _project.CostObject, Amount = 90m });
        var rejectedPayment = Payment("PM-DASH-REJECTED", _company, 60m, PaymentBusinessStatus.Rejected, PaymentExecutionStatus.NotStarted);
        rejectedPayment.ApprovalStatus = PaymentApprovalStatus.Rejected;
        rejectedPayment.Allocations.Add(new PaymentAllocation { CostObject = _project.CostObject, Amount = 60m });
        var invalidForeignPayment = Payment("PM-DASH-USD-NO-LEDGER", _company, 80m, PaymentBusinessStatus.Paid, PaymentExecutionStatus.Paid);
        invalidForeignPayment.Currency = "USD";
        invalidForeignPayment.Allocations.Add(new PaymentAllocation { CostObject = _project.CostObject, Amount = 80m });

        _db.AddRange(
            includedContract, netContract, closedContract, foreignContract,
            issuedInvoice, voidInvoice, redInvoice,
            receipt, unlinkedReceipt, cancelledReceipt, budget,
            committedCost, actualCost, reversedCost, foreignCost,
            pendingPayment, paidPayment, invalidPaid, rejectedPayment, invalidForeignPayment);
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        var dashboard = await _service.GetAsync(_project.Id);

        Assert.AreEqual("CNY", dashboard.Currency);
        Assert.AreEqual(1113m, dashboard.ActiveContractGross);
        Assert.AreEqual(500m, dashboard.IssuedInvoiceNet);
        Assert.AreEqual(600m, dashboard.IssuedInvoiceGross);
        Assert.AreEqual(320m, dashboard.OutstandingReceivable);
        Assert.AreEqual(280m, dashboard.CashReceived);
        Assert.AreEqual(250m, dashboard.LedgerLinkedCashReceived);
        Assert.AreEqual(1000m, dashboard.Budget);
        Assert.AreEqual(200m, dashboard.BudgetCommitted);
        Assert.AreEqual(200m, dashboard.CommittedCost);
        Assert.AreEqual(300m, dashboard.ActualCost);
        Assert.AreEqual(500m, dashboard.BudgetAvailable);
        Assert.AreEqual(50m, dashboard.BudgetUtilizationPercent);
        Assert.AreEqual(120m, dashboard.PendingPayment);
        Assert.AreEqual(180m, dashboard.CashPaid);
        Assert.AreEqual(200m, dashboard.InvoiceBasisGrossMargin);
        Assert.AreEqual(40m, dashboard.InvoiceBasisGrossMarginPercent);
        Assert.AreEqual(100m, dashboard.CashNetFlow);
        Assert.AreEqual(1, dashboard.RedAdjustedInvoiceCount);
        Assert.HasCount(1, dashboard.RedAdjustedInvoices);
        Assert.AreEqual("INV-DASH-RED", dashboard.RedAdjustedInvoices[0].InvoiceNo);
        Assert.HasCount(2, dashboard.Contracts);
        Assert.HasCount(1, dashboard.Invoices);
        Assert.HasCount(1, dashboard.Receivables);
        Assert.HasCount(2, dashboard.Receipts);
        Assert.AreEqual(1, dashboard.Receipts.Count(item => item.IsLedgerLinked));
        Assert.HasCount(2, dashboard.Payments);
        Assert.HasCount(2, dashboard.Costs);
        Assert.AreEqual(dashboard.CashReceived, dashboard.Receipts.Sum(item => item.Amount));
        Assert.AreEqual(dashboard.CashPaid, dashboard.Payments.Where(item => item.Status == PaymentBusinessStatus.Paid).Sum(item => item.Amount));
        Assert.AreEqual(dashboard.ActualCost, dashboard.Costs.Where(item => item.Status == ProjectCostStatus.Actual).Sum(item => item.Amount));
        Assert.HasCount(2, dashboard.CurrencyWarnings);
        var contractWarning = dashboard.CurrencyWarnings.Single(item => item.Source == "ActiveContract");
        Assert.AreEqual("USD", contractWarning.Currency);
        Assert.AreEqual(113m, contractWarning.Amount);
        Assert.IsFalse(dashboard.CurrencyWarnings.Any(item => item.Source == "PaymentAllocation"));
        Assert.HasCount(1, dashboard.Budgets);
        Assert.HasCount(2, dashboard.Commitments);
        Assert.AreEqual(dashboard.BudgetCommitted, dashboard.Commitments
            .Where(item => item.Status == BudgetCommitmentStatus.Active)
            .Sum(item => item.Amount));
    }

    [TestMethod]
    public async Task LateLedgerPostingUpdatesLinkedCashWithoutChangingCashReceived()
    {
        var application = Application("IA-LATE-CASH", Contract("SC-LATE-CASH", _project, 6000m, 0m, true, SalesContractStatus.Active, "CNY"), 6000m);
        var invoice = Invoice("INV-LATE-CASH", application.SalesContract!, application, 6000m, 0m, SalesInvoiceStatus.Issued);
        var receivable = new Receivable
        {
            SalesInvoice = invoice,
            Project = _project,
            Customer = _customer,
            Currency = "CNY",
            OriginalAmount = 6000m,
            SettledAmount = 6000m,
            DueDate = DateTime.UtcNow.Date,
            Status = ReceivableStatus.Settled
        };
        invoice.Receivable = receivable;
        var bank = new FinanceAccount { AccountName = "Late Cash Bank", AccountType = FinanceAccountType.Asset, CompanyEntity = _company, Currency = "CNY" };
        var income = new FinanceAccount { AccountName = "Late Cash Income", AccountType = FinanceAccountType.Income, CompanyEntity = _company, Currency = "CNY" };
        var receipt = new Receipt
        {
            ReceiptNo = "RC-2026-0001",
            CompanyEntity = _company,
            Customer = _customer,
            FinanceAccount = bank,
            Amount = 6000m,
            Currency = "CNY",
            ReceivedAt = DateTime.UtcNow.Date,
            Status = ReceiptStatus.Confirmed,
            CreatedById = _user.Id
        };
        receipt.Allocations.Add(new ReceiptAllocation
        {
            Receivable = receivable,
            Amount = 6000m,
            Status = ReceiptAllocationStatus.Active,
            AllocatedById = _user.Id
        });
        _db.AddRange(income, invoice, receipt, new CurrencyDefinition
        {
            Code = "CNY", Name = "Chinese Yuan", Symbol = "¥", DecimalPlaces = 2
        });
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        var before = await _service.GetAsync(_project.Id);
        Assert.AreEqual(6000m, before.CashReceived);
        Assert.AreEqual(0m, before.LedgerLinkedCashReceived);

        var receiptService = new ReceiptService(
            _db,
            new DocumentSequenceService(_db),
            new AuditService(_db),
            new OutboxService(_db),
            new CurrencyService(_db));
        await receiptService.CreateAndLinkLedgerTransactionAsync(receipt.Id, income.Id, _user);
        _db.ChangeTracker.Clear();

        var after = await _service.GetAsync(_project.Id);
        Assert.AreEqual(6000m, after.CashReceived);
        Assert.AreEqual(6000m, after.LedgerLinkedCashReceived);
    }

    [TestMethod]
    public async Task EmptyUncontrolledProjectReturnsTraceableZeroMetrics()
    {
        var dashboard = await _service.GetAsync(_project.Id);

        Assert.IsFalse(dashboard.BudgetControlled);
        Assert.IsNull(dashboard.BudgetUtilizationPercent);
        Assert.AreEqual(0m, dashboard.Budget);
        Assert.AreEqual(0m, dashboard.InvoiceBasisGrossMargin);
        Assert.IsNull(dashboard.InvoiceBasisGrossMarginPercent);
        Assert.AreEqual(0m, dashboard.CashNetFlow);
        Assert.IsEmpty(dashboard.Budgets);
        Assert.IsEmpty(dashboard.Commitments);
        Assert.IsEmpty(dashboard.Contracts);
        Assert.IsEmpty(dashboard.Invoices);
        Assert.IsEmpty(dashboard.RedAdjustedInvoices);
        Assert.IsEmpty(dashboard.Receipts);
        Assert.IsEmpty(dashboard.Payments);
        Assert.IsEmpty(dashboard.Costs);
    }

    [TestMethod]
    public async Task MissingProjectIsRejected()
    {
        await Assert.ThrowsExactlyAsync<KeyNotFoundException>(() => _service.GetAsync(int.MaxValue));
    }

    private InvoiceApplication Application(string number, SalesContract contract, decimal amount) => new()
    {
        ApplicationNo = number,
        SalesContract = contract,
        ApplicantId = _user.Id,
        ApplicantDisplayName = _user.DisplayName,
        RequestedAmount = amount,
        Currency = contract.Currency,
        RequestedInvoiceDate = DateTime.UtcNow.Date,
        BusinessStatus = InvoiceApplicationBusinessStatus.Issued,
        ApprovalStatus = InvoiceApplicationApprovalStatus.Approved
    };

    private SalesInvoice Invoice(string number, SalesContract contract, InvoiceApplication application, decimal net, decimal tax, SalesInvoiceStatus status) => new()
    {
        InvoiceNo = number,
        SalesContract = contract,
        InvoiceApplication = application,
        SellerCompanyEntity = _company,
        Customer = _customer,
        InvoiceDate = DateTime.UtcNow.Date,
        DueDate = DateTime.UtcNow.Date.AddDays(30),
        Currency = contract.Currency,
        NetAmount = net,
        TaxAmount = tax,
        GrossAmount = net + tax,
        Status = status
    };

    private SalesContract Contract(string number, Project project, decimal amount, decimal taxRate, bool taxIncluded, SalesContractStatus status, string currency) => new()
    {
        ContractNo = number,
        Name = number,
        Project = project,
        SellerCompanyEntity = _company,
        Customer = _customer,
        Currency = currency,
        ContractAmount = amount,
        TaxRate = taxRate,
        TaxIncluded = taxIncluded,
        SignedAt = DateTime.UtcNow.Date,
        Status = status,
        CreatedById = _user.Id
    };

    private Payment Payment(string number, CompanyEntity company, decimal amount, PaymentBusinessStatus status, PaymentExecutionStatus executionStatus) => new()
    {
        PaymentNo = number,
        CompanyEntity = company,
        PayeeDisplayName = "Dashboard Payee",
        Amount = amount,
        Currency = "CNY",
        Description = number,
        BusinessStatus = status,
        ApprovalStatus = PaymentApprovalStatus.Approved,
        ExecutionStatus = executionStatus,
        RequestedById = _user.Id
    };

    private static ProjectCost Cost(Project project, CostObject costObject, string sourceId, decimal amount, string currency, ProjectCostStatus status) => new()
    {
        Project = project,
        CostObject = costObject,
        SourceType = ProjectCostSourceType.DirectPayment,
        SourceId = sourceId,
        SourceLineId = costObject.Code + sourceId,
        Amount = amount,
        Currency = currency,
        BaseAmount = amount,
        BaseCurrency = currency,
        CostDate = DateTime.UtcNow.Date,
        Status = status
    };

    private static Transaction Transaction(string description, FinanceAccount source, FinanceAccount destination, decimal amount) => new()
    {
        Description = description,
        SourceAccount = source,
        DestinationAccount = destination,
        Amount = amount,
        ExchangeRate = 1,
        TransactionTime = DateTime.UtcNow
    };

    private static Project Project(string code, string name, CompanyEntity company, Customer customer, string managerId)
    {
        var project = new Project
        {
            Code = code,
            Name = name,
            Type = ProjectType.SoftwareDevelopment,
            Status = ProjectStatus.Active,
            Customer = customer,
            OwningCompanyEntity = company,
            ManagerId = managerId,
            Currency = "CNY"
        };
        project.CostObject = new CostObject
        {
            Code = code,
            Name = name,
            Kind = CostObjectKind.Project,
            CompanyEntity = company,
            Currency = "CNY",
            Project = project
        };
        return project;
    }
}
