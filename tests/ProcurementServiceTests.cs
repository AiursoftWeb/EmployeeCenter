using Aiursoft.EmployeeCenter.Authorization;
using Aiursoft.EmployeeCenter.Services.Auditing;
using Aiursoft.EmployeeCenter.Services.Documents;
using Aiursoft.EmployeeCenter.Services.FileStorage;
using Aiursoft.EmployeeCenter.Services.Messaging;
using Aiursoft.EmployeeCenter.Services.Payments;
using Aiursoft.EmployeeCenter.Services.Procurement;
using Aiursoft.EmployeeCenter.Services.ProjectFinance;
using Aiursoft.EmployeeCenter.Services.ProjectManagement;
using Aiursoft.EmployeeCenter.Sqlite;
using Microsoft.Data.Sqlite;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;

namespace Aiursoft.EmployeeCenter.Tests;

[TestClass]
public class ProcurementServiceTests
{
    private SqliteConnection _connection = null!;
    private SqliteContext _db = null!;
    private ProcurementService _procurement = null!;
    private StorageService _storage = null!;
    private PaymentService _payments = null!;
    private ProjectFinanceService _financeService = null!;
    private User _requester = null!;
    private User _manager = null!;
    private User _finance = null!;
    private User _executor = null!;
    private CompanyEntity _company = null!;
    private Project _project = null!;
    private Supplier _supplier = null!;
    private FinanceAccount _bank = null!;
    private FinanceAccount _payableAccount = null!;

    [TestInitialize]
    public async Task Initialize()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        await _connection.OpenAsync();
        _db = new SqliteContext(new DbContextOptionsBuilder<SqliteContext>().UseSqlite(_connection).Options);
        await _db.Database.EnsureCreatedAsync();
        _requester = User("procurement-requester", "Procurement Requester");
        _manager = User("procurement-manager", "Procurement Manager");
        _finance = User("procurement-finance", "Procurement Finance");
        _executor = User("procurement-executor", "Procurement Executor");
        _requester.ManagerId = _manager.Id;
        _company = new CompanyEntity { CompanyName = "Procurement Company", EntityCode = "PROCUREMENT-COMPANY", CreateLedger = true, CanOwnProjects = true };
        var customer = new Customer { Code = "PROCUREMENT-INTERNAL", LegalName = "Procurement Internal", CompanyEntity = new CompanyEntity { CompanyName = "Test Customer Company", EntityCode = $"TEST-CUSTOMER-{Guid.NewGuid():N}", CustomerCode = $"TEST-CUSTOMER-{Guid.NewGuid():N}", CanBeCustomer = true, IsActive = true } };
        _project = new Project
        {
            Code = "PRJ-PROCUREMENT", Name = "Procurement Project", Type = ProjectType.SoftwareDevelopment,
            Status = ProjectStatus.Active, Customer = customer, OwningCompanyEntity = _company,
            ManagerId = _manager.Id, CreatedById = _requester.Id, Currency = "CNY"
        };
        _project.CostObject = new CostObject
        {
            Code = _project.Code, Name = _project.Name, Kind = CostObjectKind.Project,
            CompanyEntity = _company, Currency = "CNY", Project = _project
        };
        _project.Members.Add(new ProjectMember { UserId = _requester.Id, UserDisplayName = _requester.DisplayName, Role = ProjectMemberRole.Member });
        _project.Members.Add(new ProjectMember { UserId = _finance.Id, UserDisplayName = _finance.DisplayName, Role = ProjectMemberRole.Member });
        _supplier = new Supplier { Code = "SUP-TEST", LegalName = "Test Supplier", IsActive = true, BankName = "Fixture Bank", BankAccountName = "Test Supplier", BankAccount = "TEST-ONLY-1234" };
        _bank = new FinanceAccount { AccountName = "Procurement Bank", AccountType = FinanceAccountType.Asset, CompanyEntity = _company, Currency = "CNY" };
        _payableAccount = new FinanceAccount { AccountName = "Accounts Payable", AccountType = FinanceAccountType.Liability, CompanyEntity = _company, Currency = "CNY" };
        _db.AddRange(_requester, _manager, _finance, _executor, _project, _supplier, _bank, _payableAccount,
            new CurrencyDefinition { Code = "CNY", Name = "Chinese Yuan", Symbol = "¥" });
        _db.UserClaims.Add(new IdentityUserClaim<string> { UserId = _manager.Id, ClaimType = AppPermissions.Type, ClaimValue = AppPermissionNames.CanCreatePurchaseContracts });
        _db.UserClaims.Add(new IdentityUserClaim<string> { UserId = _executor.Id, ClaimType = AppPermissions.Type, ClaimValue = AppPermissionNames.CanManagePurchaseContracts });
        await _db.SaveChangesAsync();
        var audit = new AuditService(_db);
        var outbox = new OutboxService(_db);
        var sequence = new DocumentSequenceService(_db);
        _financeService = new ProjectFinanceService(_db, audit, outbox, new Services.Currencies.CurrencyService(_db));
        var currencyService = new Services.Currencies.CurrencyService(_db);
        _procurement = new ProcurementService(_db, sequence, _financeService, audit, outbox, currencyService);
        _storage = new StorageService(
            new FeatureFoldersProvider(new StorageRootPathProvider(new ConfigurationBuilder().Build())),
            new FileLockProvider(new MemoryCache(new MemoryCacheOptions())), new EphemeralDataProtectionProvider());
        _payments = new PaymentService(_db, sequence, _financeService, audit, outbox, currencyService,
            new SupplierInvoiceService(_db, _storage, audit), new PayablePaymentVoucherService(_db, _storage));
    }

    [TestCleanup]
    public async Task Cleanup()
    {
        await _db.DisposeAsync();
        await _connection.DisposeAsync();
    }

    [TestMethod]
    public async Task PrepaymentDraftChecksFullTotalWithoutPersistingRejectedWritesOrReservingBudget()
    {
        await _financeService.CreateAndActivateBudgetAsync(_project.Id, 800m, DateTime.UtcNow, "Draft check", _manager);
        _db.ProjectCosts.Add(new ProjectCost { ProjectId = _project.Id, CostObjectId = _project.CostObject!.Id,
            SourceId = "existing", SourceLineId = "1", Amount = 500m, BaseAmount = 500m, Currency = "CNY",
            BaseCurrency = "CNY", Status = ProjectCostStatus.Actual });
        await _db.SaveChangesAsync();
        var audits = await _db.AuditEntries.CountAsync();
        var outbox = await _db.OutboxMessages.CountAsync();
        foreach (var timing in new[] { ContractPaymentTiming.BeforeDelivery, ContractPaymentTiming.Staged })
        {
            var error = await Assert.ThrowsExactlyAsync<PrepaymentDraftBudgetException>(() =>
                _procurement.CreateContractAsync(_project.Id, _supplier.Id, _company.Id, null, null, "Overspend", 340m,
                    "CNY", DateTime.UtcNow.Date, null, "Original terms", _manager, false, paymentTiming: timing));
            Assert.AreEqual(300m, error.Available);
            Assert.AreEqual(340m, error.Entered);
            Assert.AreEqual(40m, error.Shortfall);
        }
        await _db.SaveChangesAsync();
        Assert.AreEqual(0, await _db.PurchaseContracts.CountAsync());
        Assert.AreEqual(0, await _db.DocumentSequences.CountAsync());
        Assert.AreEqual(audits, await _db.AuditEntries.CountAsync());
        Assert.AreEqual(outbox, await _db.OutboxMessages.CountAsync());
        foreach (var amount in new[] { 300m, 299m })
            await _procurement.CreateContractAsync(_project.Id, _supplier.Id, _company.Id, null, null, "Within budget", amount,
                "CNY", DateTime.UtcNow.Date, null, "Original terms", _manager, false, paymentTiming: ContractPaymentTiming.BeforeDelivery);
        var summary = await _financeService.GetBudgetSummaryAsync(_project.Id);
        Assert.AreEqual(300m, summary.Available);
        Assert.AreEqual(0m, summary.Committed);
        Assert.AreEqual(0, await _db.ProjectBudgetCommitments.CountAsync());
    }

    [TestMethod]
    public async Task PrepaymentDraftRequiresActiveBudgetAndManagerPermissionButLegacyCreationDoesNot()
    {
        await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => _procurement.CreateContractAsync(
            _project.Id, _supplier.Id, _company.Id, null, null, "Unauthorized", 100m, "CNY", DateTime.UtcNow.Date,
            null, "Original terms", _requester, false, paymentTiming: ContractPaymentTiming.BeforeDelivery));
        var error = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _procurement.CreateContractAsync(
            _project.Id, _supplier.Id, _company.Id, null, null, "Missing budget", 100m, "CNY", DateTime.UtcNow.Date,
            null, "Original terms", _manager, false, paymentTiming: ContractPaymentTiming.BeforeDelivery));
        Assert.AreEqual("Activate a project budget before saving a procurement prepayment draft.", error.Message);
        Assert.AreEqual(0, await _db.PurchaseContracts.CountAsync());
        await _procurement.CreateContractAsync(_project.Id, _supplier.Id, _company.Id, null, null, "Legacy", 100m,
            "CNY", DateTime.UtcNow.Date, null, "Original terms", _manager, false);
    }

    [TestMethod]
    public async Task FixedStageValidationRejectsMixedTotalsCurrencyScaleAndMissingAllocation()
    {
        await _financeService.CreateAndActivateBudgetAsync(_project.Id, 100m, DateTime.UtcNow, "Prepayment draft budget", _manager);
        var contract = await _procurement.CreateContractAsync(_project.Id, _supplier.Id, _company.Id,
            null, "FIXED-VALIDATE", "Fixed plan", 100m, "CNY", DateTime.UtcNow.Date, null,
            "Fixed signing and acceptance payments", _manager, false, paymentTiming: ContractPaymentTiming.Staged);
        var first = new ContractPaymentPlanStage(ContractPaymentTiming.BeforeDelivery, 0, "Signing", false,
            30m, "CNY", ContractStageAllocation.ProportionalPartialOrders);
        var last = new ContractPaymentPlanStage(ContractPaymentTiming.AfterAcceptance, 0, "Acceptance", true,
            70m, "CNY", ContractStageAllocation.ProportionalPartialOrders);
        foreach (var invalid in new[] {
            new[] { first with { Percentage = 30 }, last },
            new[] { first with { Currency = "USD" }, last },
            new[] { first with { FixedAmount = 31 }, last },
            new[] { first with { FixedAmount = 30.001m }, last with { FixedAmount = 69.999m } },
            new[] { first with { Allocation = ContractStageAllocation.Unspecified }, last },
            new[] { first with { Allocation = ContractStageAllocation.FullContractOrderOnly }, last },
            new[] { first, last with { Trigger = "Signing" } },
            new[] { first, last with { FixedAmount = null, Percentage = 70 } },
            new[] { first with { Trigger = "" }, last },
            new[] { first, last with { Timing = ContractPaymentTiming.BeforeDelivery } } })
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
                _procurement.SaveContractStagesAsync(contract.Id, contract.Version, invalid, _manager));
        Assert.IsNull(contract.PaymentPlanJson);
        await _procurement.SaveContractStagesAsync(contract.Id, contract.Version, [first, last], _manager);
        var saved = System.Text.Json.JsonSerializer.Deserialize<List<ContractPaymentPlanStage>>(contract.PaymentPlanJson!);
        Assert.AreEqual(30m, saved![0].FixedAmount);
        Assert.AreEqual(0m, saved[0].Percentage);
    }

    [TestMethod]
    public async Task TwentyStagesPersistAndTinyOrderCannotCreatePartialMilestones()
    {
        await _financeService.CreateAndActivateBudgetAsync(_project.Id, 100m, DateTime.UtcNow, "Prepayment draft budget", _manager);
        var contract = await _procurement.CreateContractAsync(_project.Id, _supplier.Id, _company.Id,
            null, "FIXED-TWENTY", "Twenty fixed stages", 100m, "CNY", DateTime.UtcNow.Date, null,
            "Fixed payments", _manager, false, paymentTiming: ContractPaymentTiming.Staged);
        var stages = Enumerable.Range(0, 20).Select(index => new ContractPaymentPlanStage(
            index == 0 ? ContractPaymentTiming.BeforeDelivery : ContractPaymentTiming.AfterAcceptance,
            0, $"Stage {index}", index > 0, index == 0 ? 99.81m : 0.01m, "CNY",
            ContractStageAllocation.ProportionalPartialOrders)).ToList();
        await _procurement.SaveContractStagesAsync(contract.Id, contract.Version, stages, _manager);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            _procurement.SaveContractStagesAsync(contract.Id, contract.Version, stages.Append(stages[0]).ToList(), _manager));
        contract.Status = PurchaseContractStatus.Active;
        contract.OwnerConfirmedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();
        var order = await _procurement.CreateOrderDraftAsync(_company.Id, _supplier.Id, contract.Id, "CNY", "Tiny order", _requester);
        await _procurement.AddOrderLineAsync(order.Id, "Goods", null, 1m, 1m, false,
            new Dictionary<int, decimal> { [_project.CostObject!.Id] = 1m }, _requester);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _procurement.SubmitOrderAsync(order.Id, order.Version, _requester));
        Assert.AreEqual(0, await _db.PurchaseContractPaymentMilestones.CountAsync());
        Assert.IsFalse(_db.ChangeTracker.Entries<PurchaseContractPaymentMilestone>().Any(item => item.State == EntityState.Added));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task FixedStagesAllocatePartialOrdersWithCapsAndNoPaymentCreation(bool fullOnly)
    {
        await _financeService.CreateAndActivateBudgetAsync(_project.Id, 100m, DateTime.UtcNow, "Prepayment draft budget", _manager);
        var contract = await _procurement.CreateContractAsync(_project.Id, _supplier.Id, _company.Id,
            null, "FIXED-ALLOCATE", "Fixed allocation", 100m, "CNY", DateTime.UtcNow.Date, null,
            "Fixed signing and acceptance payments", _manager, false, paymentTiming: ContractPaymentTiming.Staged);
        var allocation = fullOnly ? ContractStageAllocation.FullContractOrderOnly : ContractStageAllocation.ProportionalPartialOrders;
        await _procurement.SaveContractStagesAsync(contract.Id, contract.Version, [
            new(ContractPaymentTiming.BeforeDelivery, 0, "Signing", false, 30m, "CNY", allocation),
            new(ContractPaymentTiming.AfterAcceptance, 0, "Delivery acceptance", true, 20m, "CNY", allocation),
            new(ContractPaymentTiming.AfterAcceptance, 0, "Final acceptance", true, 50m, "CNY", allocation)], _manager);
        // Isolate allocation from signed-original/owner HTTP coverage.
        contract.Status = PurchaseContractStatus.Active;
        contract.OwnerConfirmedAt = DateTime.UtcNow;
        contract.OwnerConfirmedById = _manager.Id;
        await _db.SaveChangesAsync();
        async Task<PurchaseOrder> Order(decimal amount)
        {
            var order = await _procurement.CreateOrderDraftAsync(_company.Id, _supplier.Id, contract.Id, "CNY", "Partial order", _requester);
            await _procurement.AddOrderLineAsync(order.Id, "Goods", null, 1m, amount, false,
                new Dictionary<int, decimal> { [_project.CostObject!.Id] = amount }, _requester);
            return order;
        }
        var first = await Order(33.33m);
        if (fullOnly)
        {
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _procurement.SubmitOrderAsync(first.Id, first.Version, _requester));
            Assert.AreEqual(0, await _db.PurchaseContractPaymentMilestones.CountAsync());
            await _db.Entry(contract).ReloadAsync();
            var full = await Order(100m);
            await _procurement.SubmitOrderAsync(full.Id, full.Version, _requester);
        }
        else
        {
            await _procurement.SubmitOrderAsync(first.Id, first.Version, _requester);
            var firstMilestones = await _db.PurchaseContractPaymentMilestones.Where(item => item.PurchaseOrderId == first.Id).ToListAsync();
            Assert.AreEqual(3, firstMilestones.Count);
            Assert.AreEqual(10m, firstMilestones.Single(item => item.Trigger == "Signing").Amount);
            Assert.AreEqual(33.33m, firstMilestones.Sum(item => item.Amount));
            var second = await Order(66.67m);
            await _procurement.SubmitOrderAsync(second.Id, second.Version, _requester);
            var extra = await Order(1m);
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _procurement.SubmitOrderAsync(extra.Id, extra.Version, _requester));
        }
        var all = await _db.PurchaseContractPaymentMilestones.ToListAsync();
        Assert.AreEqual(30m, all.Where(item => item.Trigger == "Signing").Sum(item => item.Amount));
        Assert.AreEqual(20m, all.Where(item => item.Trigger == "Delivery acceptance").Sum(item => item.Amount));
        Assert.AreEqual(50m, all.Where(item => item.Trigger == "Final acceptance").Sum(item => item.Amount));
        Assert.IsTrue(all.All(item => item.InvoiceRequirementConfirmed));
        Assert.AreEqual(0, await _db.SupplierPrepayments.CountAsync());
        Assert.AreEqual(0, await _db.Payments.CountAsync());
    }

    [TestMethod]
    public async Task AmendPaymentTermsRequiresSignedContractEvidenceAndAuditsCorrection()
    {
        var contract = await _procurement.CreateContractAsync(_project.Id, _supplier.Id, _company.Id,
            null, "SIGNED-1", "Test contract", 100m, "CNY", DateTime.UtcNow.Date, null,
            "Original terms", _manager, false);
        contract.RequiresOwnerConfirmation = false; // Historical contract fixture.
        await _db.SaveChangesAsync();
        await _procurement.ActivateContractAsync(contract.Id, contract.Version, _finance);
        var attachment = new Attachment { StoragePath = "vault/contracts/signed.pdf", OriginalFileName = "signed.pdf",
            Size = 300, Sha256 = new string('a', 64), StorageArea = AttachmentStorageArea.Vault };
        var link = new AttachmentLink { Attachment = attachment, OwnerType = AttachmentOwnerType.PurchaseContract,
            OwnerId = contract.Id.ToString().ToLowerInvariant(), Category = AttachmentCategory.General };
        _db.AttachmentLinks.Add(link);
        await _db.SaveChangesAsync();

        var exception = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _procurement.AmendPaymentTermsAsync(
            contract.Id, contract.Version, "Corrected terms", "Signed correction", attachment.Id, _finance));
        StringAssert.Contains(exception.Message, "SIGNED_CONTRACT_ATTACHMENT_REQUIRED");
        Assert.AreEqual("Original terms", contract.PaymentTerms);
        link.Category = AttachmentCategory.Contract;
        await _db.SaveChangesAsync();
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _procurement.AmendPaymentTermsAsync(
            contract.Id, contract.Version, "不得付款", "Not valid", attachment.Id, _finance));
        var oldVersion = contract.Version;
        await _procurement.AmendPaymentTermsAsync(contract.Id, oldVersion, "Corrected terms", "Signed correction", attachment.Id, _finance);
        Assert.AreEqual("Corrected terms", contract.PaymentTerms);
        Assert.IsTrue(contract.Version > oldVersion);
        Assert.AreEqual("SIGNED-1", contract.ExternalContractNo);
        var audit = await _db.AuditEntries.SingleAsync(item => item.TargetId == contract.Id.ToString() && item.Action == "PaymentTermsAmended");
        StringAssert.Contains(audit.BeforeJson!, "Original terms");
        StringAssert.Contains(audit.AfterJson!, "Corrected terms");
        StringAssert.Contains(audit.MetadataJson!, "Signed correction");
        Assert.IsTrue(await _db.OutboxMessages.AnyAsync(item => item.Type == "PurchaseContractPaymentTermsAmended"));
        await Assert.ThrowsExactlyAsync<DbUpdateConcurrencyException>(() => _procurement.AmendPaymentTermsAsync(
            contract.Id, oldVersion, "Another term", "Stale", attachment.Id, _finance));
    }

    [TestMethod]
    public async Task AmendPaymentTermsBlocksLinkedOrdersAndInvalidEvidence()
    {
        var contract = await _procurement.CreateContractAsync(_project.Id, _supplier.Id, _company.Id,
            null, null, "Test contract", 100m, "CNY", DateTime.UtcNow.Date, null,
            "Original terms", _manager, false);
        contract.RequiresOwnerConfirmation = false; // Historical contract fixture.
        await _db.SaveChangesAsync();
        await _procurement.ActivateContractAsync(contract.Id, contract.Version, _finance);
        var attachment = new Attachment { StoragePath = "vault/contracts/signed.pdf", OriginalFileName = "signed.pdf",
            Size = 300, Sha256 = new string('a', 64), StorageArea = AttachmentStorageArea.Vault };
        _db.AttachmentLinks.Add(new AttachmentLink { Attachment = attachment, OwnerType = AttachmentOwnerType.PurchaseContract,
            OwnerId = contract.Id.ToString(), Category = AttachmentCategory.Contract });
        await _db.SaveChangesAsync();
        attachment.ScanStatus = AttachmentScanStatus.Rejected;
        await _db.SaveChangesAsync();
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _procurement.AmendPaymentTermsAsync(
            contract.Id, contract.Version, "Corrected terms", "Reason", attachment.Id, _finance));
        attachment.ScanStatus = AttachmentScanStatus.NotScanned;
        await _db.SaveChangesAsync();
        await _procurement.CreateOrderDraftAsync(_company.Id, _supplier.Id, contract.Id, "CNY", "Linked order", _requester);
        var error = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _procurement.AmendPaymentTermsAsync(
            contract.Id, contract.Version, "Corrected terms", "Reason", attachment.Id, _finance));
        StringAssert.Contains(error.Message, "purchase order");
        Assert.AreEqual("Original terms", contract.PaymentTerms);
    }

    [TestMethod]
    public async Task PurchaseContractRejectsOverPrecisionWhenClientValidationIsBypassed()
    {
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _procurement.CreateContractAsync(
            _project.Id, _supplier.Id, _company.Id, null, "PC-PRECISION", "Precision", 1.234m, "CNY",
            DateTime.UtcNow.Date, null, null, _manager, true));
        Assert.AreEqual(0, await _db.PurchaseContracts.CountAsync());
        Assert.AreEqual(0, await _db.DocumentSequences.CountAsync());
    }

    [TestMethod]
    public async Task SupplierBankMaintenanceMasksAuditAndPreservesPaidSnapshot()
    {
        _supplier.BankName = "Old bank";
        _supplier.BankAccountName = "Old recipient";
        _supplier.BankAccount = "OLDSECRET1234";
        await _db.SaveChangesAsync();
        var paid = new SupplierPrepayment
        {
            SupplierId = _supplier.Id, CompanyEntityId = _company.Id, Currency = "CNY", Amount = 10,
            MilestoneId = Guid.NewGuid(), RequestedById = _requester.Id, Status = SupplierPrepaymentStatus.Paid,
            RecipientBankNameSnapshot = _supplier.BankName, RecipientAccountNameSnapshot = _supplier.BankAccountName,
            RecipientBankAccountSnapshot = _supplier.BankAccount
        };
        // A historical payment snapshot is not edited by supplier maintenance.
        paid.Milestone = await CreateBankMaintenanceMilestoneAsync();
        _db.SupplierPrepayments.Add(paid);
        await _db.SaveChangesAsync();

        var version = _supplier.Version;
        var updated = await _procurement.UpdateSupplierBankDetailsAsync(_supplier.Id, version,
            " New bank ", " New recipient ", "NEWSECRET5678", " Verified change ", _finance);
        Assert.AreEqual("New bank", updated.BankName);
        Assert.AreEqual("New recipient", updated.BankAccountName);
        Assert.AreEqual("NEWSECRET5678", updated.BankAccount);
        Assert.IsTrue(updated.Version > version);
        Assert.AreEqual("OLDSECRET1234", paid.RecipientBankAccountSnapshot);
        Assert.AreEqual("Old bank", paid.RecipientBankNameSnapshot);
        var audit = await _db.AuditEntries.SingleAsync(item => item.TargetType == "Supplier" && item.Action == "BankDetailsUpdated");
        Assert.AreEqual(_finance.Id, audit.ActorId);
        StringAssert.Contains(audit.BeforeJson!, "****1234");
        StringAssert.Contains(audit.AfterJson!, "****5678");
        StringAssert.Contains(audit.MetadataJson!, "Verified change");
        var outbox = await _db.OutboxMessages.SingleAsync(item => item.Type == "SupplierBankDetailsUpdated");
        Assert.IsFalse((audit.BeforeJson + audit.AfterJson + audit.MetadataJson + outbox.PayloadJson).Contains("OLDSECRET"));
        Assert.IsFalse((audit.BeforeJson + audit.AfterJson + audit.MetadataJson + outbox.PayloadJson).Contains("NEWSECRET"));
        await Assert.ThrowsExactlyAsync<DbUpdateConcurrencyException>(() => _procurement.UpdateSupplierBankDetailsAsync(
            _supplier.Id, version, "Different bank", "Different recipient", "ANOTHER9999", "Stale", _finance));
    }

    [TestMethod]
    public async Task SupplierBankMaintenanceRejectsMissingFieldsInactiveSupplierAndPendingPrepayment()
    {
        _supplier.BankAccount = null;
        await _db.SaveChangesAsync();
        foreach (var invalid in new[] { (" ", "Recipient", "1234", "Reason"), ("Bank", " ", "1234", "Reason"),
                     ("Bank", "Recipient", " ", "Reason"), ("Bank", "Recipient", "1234", " "),
                     (new string('x', 201), "Recipient", "1234", "Reason"),
                     ("Bank", new string('x', 101), "1234", "Reason"),
                     ("Bank", "Recipient", new string('x', 101), "Reason") })
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _procurement.UpdateSupplierBankDetailsAsync(
                _supplier.Id, _supplier.Version, invalid.Item1, invalid.Item2, invalid.Item3, invalid.Item4, _finance));
        Assert.IsNull(_supplier.BankAccount);
        _supplier.IsActive = false;
        await _db.SaveChangesAsync();
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _procurement.UpdateSupplierBankDetailsAsync(
            _supplier.Id, _supplier.Version, "Bank", "Recipient", "1234", "Reason", _finance));
        _supplier.IsActive = true;
        await _db.SaveChangesAsync();
        var pending = new SupplierPrepayment
        {
            SupplierId = _supplier.Id, CompanyEntityId = _company.Id, Currency = "CNY", Amount = 10,
            MilestoneId = Guid.NewGuid(), RequestedById = _requester.Id, Status = SupplierPrepaymentStatus.PendingProjectApproval,
            RecipientBankNameSnapshot = "Original", RecipientAccountNameSnapshot = "Original", RecipientBankAccountSnapshot = "ORIGINAL1234"
        };
        pending.Milestone = await CreateBankMaintenanceMilestoneAsync();
        _db.SupplierPrepayments.Add(pending);
        await _db.SaveChangesAsync();
        foreach (var status in new[] { SupplierPrepaymentStatus.PendingProjectApproval,
                     SupplierPrepaymentStatus.PendingFinanceApproval, SupplierPrepaymentStatus.Approved })
        {
            pending.Status = status;
            await _db.SaveChangesAsync();
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _procurement.UpdateSupplierBankDetailsAsync(
                _supplier.Id, _supplier.Version, "Bank", "Recipient", "1234", "Reason", _finance));
        }
        Assert.IsNull(_supplier.BankAccount);
        Assert.IsFalse(await _db.AuditEntries.AnyAsync(item => item.Action == "BankDetailsUpdated"));
    }

    private async Task<PurchaseContractPaymentMilestone> CreateBankMaintenanceMilestoneAsync()
    {
        var contract = await _procurement.CreateContractAsync(_project.Id, _supplier.Id, _company.Id,
            null, null, "Snapshot contract", 10m, "CNY", DateTime.UtcNow.Date, null, null, _manager, false);
        contract.RequiresOwnerConfirmation = false; // Historical contract fixture.
        await _db.SaveChangesAsync();
        await _procurement.ActivateContractAsync(contract.Id, contract.Version, _finance);
        var order = await _procurement.CreateOrderDraftAsync(_company.Id, _supplier.Id, contract.Id,
            "CNY", "Snapshot order", _requester);
        var milestone = new PurchaseContractPaymentMilestone
        {
            PurchaseContractId = contract.Id, PurchaseOrderId = order.Id, Trigger = "Snapshot test", Amount = 10m
        };
        _db.PurchaseContractPaymentMilestones.Add(milestone);
        await _db.SaveChangesAsync();
        return milestone;
    }

    [TestMethod]
    [DataRow("sup-test")]
    [DataRow("  SUP-TEST  ")]
    public async Task DuplicateSupplierCodeIsRejectedWithoutChangingExistingData(string code)
    {
        var supplierCount = await _db.Suppliers.CountAsync();
        var auditCount = await _db.AuditEntries.CountAsync();
        var messageCount = await _db.OutboxMessages.CountAsync();

        await Assert.ThrowsExactlyAsync<SupplierCodeConflictException>(() => _procurement.CreateSupplierAsync(
            code, "Different supplier", null, null, null, null, null, null, null, _finance));

        Assert.AreEqual(supplierCount, await _db.Suppliers.CountAsync());
        Assert.AreEqual(auditCount, await _db.AuditEntries.CountAsync());
        Assert.AreEqual(messageCount, await _db.OutboxMessages.CountAsync());
        Assert.IsFalse(_db.ChangeTracker.Entries().Any(entry => entry.State == EntityState.Added));
        _db.ChangeTracker.Clear();
        Assert.AreEqual("Test Supplier", (await _db.Suppliers.SingleAsync(item => item.Code == "SUP-TEST")).LegalName);
    }

    [TestMethod]
    public async Task ConcurrentSupplierCodeInsertIsTranslatedAndFailedChangesAreDetached()
    {
        var interceptor = new SupplierSaveFailureInterceptor(conflict: true);
        await using var db = new SqliteContext(new DbContextOptionsBuilder<SqliteContext>()
            .UseSqlite(_connection).AddInterceptors(interceptor).Options);
        var service = SupplierService(db);

        var error = await Assert.ThrowsExactlyAsync<SupplierCodeConflictException>(() => service.CreateSupplierAsync(
            "sup-race", "Losing supplier", null, null, null, null, null, null, null, _finance));
        Assert.IsInstanceOfType<DbUpdateException>(error.InnerException);
        Assert.AreEqual(1, await db.Suppliers.CountAsync(item => item.Code == "SUP-RACE"));
        Assert.AreEqual("Competing supplier", (await db.Suppliers.SingleAsync(item => item.Code == "SUP-RACE")).LegalName);
        Assert.IsFalse(db.ChangeTracker.Entries().Any(entry => entry.State == EntityState.Added));
        Assert.AreEqual(0, await db.AuditEntries.CountAsync());
        Assert.AreEqual(0, await db.OutboxMessages.CountAsync());
        var retry = await service.CreateSupplierAsync("sup-retry", "Corrected supplier", null, null, null, null, null, null, null, _finance);
        Assert.AreEqual("SUP-RETRY", retry.Code);
        Assert.AreEqual(1, await db.AuditEntries.CountAsync(item => item.TargetType == "Supplier"));
        Assert.AreEqual(1, await db.OutboxMessages.CountAsync(item => item.Type == "SupplierCreated"));
    }

    [TestMethod]
    public async Task NonDuplicateDatabaseFailureIsNotMisreportedAsCodeConflict()
    {
        var interceptor = new SupplierSaveFailureInterceptor(conflict: false);
        await using var db = new SqliteContext(new DbContextOptionsBuilder<SqliteContext>()
            .UseSqlite(_connection).AddInterceptors(interceptor).Options);
        await Assert.ThrowsExactlyAsync<DbUpdateException>(() => SupplierService(db).CreateSupplierAsync(
            "sup-failure", "Unsaved supplier", null, null, null, null, null, null, null, _finance));
        Assert.IsFalse(await db.Suppliers.AnyAsync(item => item.Code == "SUP-FAILURE"));
        Assert.IsFalse(db.ChangeTracker.Entries().Any(entry => entry.State == EntityState.Added));
        Assert.AreEqual(0, await db.AuditEntries.CountAsync());
        Assert.AreEqual(0, await db.OutboxMessages.CountAsync());
    }

    private static ProcurementService SupplierService(SqliteContext db) => new(db, new DocumentSequenceService(db),
        new ProjectFinanceService(db, new AuditService(db), new OutboxService(db), new Services.Currencies.CurrencyService(db)),
        new AuditService(db), new OutboxService(db), new Services.Currencies.CurrencyService(db));

    private sealed class SupplierSaveFailureInterceptor(bool conflict) : Microsoft.EntityFrameworkCore.Diagnostics.SaveChangesInterceptor
    {
        private bool _triggered;

        public override async ValueTask<Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int>> SavingChangesAsync(
            Microsoft.EntityFrameworkCore.Diagnostics.DbContextEventData eventData,
            Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            var db = eventData.Context!;
            var supplier = db.ChangeTracker.Entries<Supplier>().SingleOrDefault(entry => entry.State == EntityState.Added)?.Entity;
            if (_triggered || supplier == null) return result;
            _triggered = true;
            if (!conflict)
                throw new DbUpdateException("Storage failure", new SqliteException("Fixture database write failure", 10));
            await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO Suppliers (Code, LegalName, IsActive, CreationTime, UpdateTime, Version) VALUES ({supplier.Code}, 'Competing supplier', 1, {DateTime.UtcNow}, {DateTime.UtcNow}, 0)", cancellationToken);
            return result;
        }
    }

    [TestMethod]
    public async Task SupplierIsIndependentFromLegacyAssetVendor()
    {
        var supplier = await _procurement.CreateSupplierAsync(
            "sup-new", "New Supplier", null, "tax-1", null, null, null, null, null, _finance);

        Assert.AreEqual("SUP-NEW", supplier.Code);
        Assert.AreEqual("TAX-1", supplier.TaxIdentifier);
        Assert.AreEqual(2, await _db.Suppliers.CountAsync());
        Assert.AreEqual(0, await _db.Vendors.CountAsync());
    }

    [TestMethod]
    public async Task PurchaseContractRequiresProjectCompanyCurrencyAndVisibleArchive()
    {
        var otherCompany = new CompanyEntity { CompanyName = "Other Buyer", EntityCode = "OTHER-BUYER", CanOwnProjects = true };
        var privateArchive = new Contract { Name = "Private procurement archive", FilePath = "private.pdf", Status = ContractStatus.Active, IsPublic = false };
        _db.AddRange(otherCompany, privateArchive);
        await _db.SaveChangesAsync();

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _procurement.CreateContractAsync(
            _project.Id, _supplier.Id, otherCompany.Id, null, "PC-INVALID", "Invalid", 100m, "CNY",
            DateTime.UtcNow.Date, null, null, _manager, false));
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _procurement.CreateContractAsync(
            _project.Id, _supplier.Id, _company.Id, privateArchive.Id, "PC-PRIVATE", "Private", 100m, "CNY",
            DateTime.UtcNow.Date, null, null, _manager, false));

        var contract = await _procurement.CreateContractAsync(
            _project.Id, _supplier.Id, _company.Id, privateArchive.Id, "PC-VALID", "Valid", 100m, "CNY",
            DateTime.UtcNow.Date, null, null, _manager, true);
        contract.RequiresOwnerConfirmation = false; // Historical contract fixture.
        await _db.SaveChangesAsync();
        await _procurement.ActivateContractAsync(contract.Id, contract.Version, _finance);
        Assert.AreEqual(PurchaseContractStatus.Active, (await _db.PurchaseContracts.FindAsync(contract.Id))?.Status);
    }

    [TestMethod]
    public async Task ContractNumbersAreMonthlyPerCompanyAndIndependentOfSignedDate()
    {
        var now = DateTime.UtcNow;
        var previousMonth = now.AddMonths(-1);
        var first = await _procurement.CreateContractAsync(_project.Id, _supplier.Id, _company.Id,
            null, " Original-Signed-123 ", "First", 100m, "CNY", previousMonth, null, null, _manager, false);
        var second = await _procurement.CreateContractAsync(_project.Id, _supplier.Id, _company.Id,
            null, null, "Second", 100m, "CNY", previousMonth, null, null, _manager, false);
        Assert.AreEqual($"PC-C{_company.Id}-{now:yyyyMM}-0001", first.ContractNo);
        Assert.AreEqual($"PC-C{_company.Id}-{now:yyyyMM}-0002", second.ContractNo);
        Assert.AreEqual("Original-Signed-123", first.ExternalContractNo);
        Assert.AreEqual(PurchaseContractStatus.Draft, first.Status);
        Assert.IsNull(second.ExternalContractNo);
        Assert.AreEqual(PurchaseContractStatus.Draft, second.Status);
        _db.ChangeTracker.Clear();
        var persisted = await _db.PurchaseContracts.SingleAsync(item => item.Id == first.Id);
        Assert.AreEqual(first.ContractNo, persisted.ContractNo);
        Assert.AreEqual(first.ExternalContractNo, persisted.ExternalContractNo);
        Assert.AreEqual(1, await _db.DocumentSequences.CountAsync(item => item.DocumentType == $"PurchaseContract:C{_company.Id}:M{now.Month:D2}" && item.Year == now.Year));

        var otherCompany = new CompanyEntity { CompanyName = "Second Company", EntityCode = "SECOND-PROC-COMPANY", CanOwnProjects = true };
        _db.CompanyEntities.Add(otherCompany);
        await _db.SaveChangesAsync();
        var sequence = new DocumentSequenceService(_db);
        Assert.AreEqual($"PC-C{otherCompany.Id}-{now:yyyyMM}-0001", await sequence.NextPurchaseContractNoAsync(otherCompany.Id));
        var nextMonth = now.AddMonths(1);
        Assert.AreEqual($"PC-C{_company.Id}-{nextMonth:yyyyMM}-0001",
            await sequence.NextPurchaseContractNoAsync(_company.Id, createdAtUtc: nextMonth));
    }

    [TestMethod]
    public async Task ContractSequenceSkipsHistoricalNumbersAndRejectsInvalidFieldsWithoutCreatingContract()
    {
        var now = DateTime.UtcNow;
        var occupied = $"PC-C{_company.Id}-{now:yyyyMM}-0001";
        _db.PurchaseContracts.Add(new PurchaseContract
        {
            ContractNo = occupied, Name = "Historical", ProjectId = _project.Id,
            BuyerCompanyEntityId = _company.Id, SupplierId = _supplier.Id, Currency = "CNY",
            ContractAmount = 100m, SignedAt = now
        });
        await _db.SaveChangesAsync();
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _procurement.CreateContractAsync(
            _project.Id, _supplier.Id, _company.Id, null, new string('X', 101), "Invalid", 100m,
            "CNY", now, null, null, _manager, false));
        Assert.AreEqual(1, await _db.PurchaseContracts.CountAsync());
        Assert.AreEqual(0, await _db.DocumentSequences.CountAsync());
        var created = await _procurement.CreateContractAsync(_project.Id, _supplier.Id, _company.Id,
            null, "Original", "New", 100m, "CNY", now, null, null, _manager, false);
        Assert.AreEqual($"PC-C{_company.Id}-{now:yyyyMM}-0002", created.ContractNo);
    }

    [TestMethod]
    public async Task FailedContractPersistenceDoesNotConsumeSequence()
    {
        var now = DateTime.UtcNow;
        var missingActor = User("not-persisted-actor", "Missing actor");
        await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => _procurement.CreateContractAsync(
            _project.Id, _supplier.Id, _company.Id, null, "EXT-FAILED", "Failed", 100m,
            "CNY", now, null, null, missingActor, false));
        _db.ChangeTracker.Clear();
        Assert.AreEqual(0, await _db.PurchaseContracts.CountAsync());
        Assert.AreEqual(0, await _db.DocumentSequences.CountAsync());
        var created = await _procurement.CreateContractAsync(_project.Id, _supplier.Id, _company.Id,
            null, null, "Successful", 100m, "CNY", now, null, null, _manager, false);
        Assert.AreEqual($"PC-C{_company.Id}-{now:yyyyMM}-0001", created.ContractNo);
    }

    [TestMethod]
    public async Task ContractSequenceRetriesStaleConcurrentWriters()
    {
        var databaseName = $"contract-sequence-{Guid.NewGuid():N}";
        var connectionString = $"Data Source={databaseName};Mode=Memory;Cache=Shared";
        await using var keeper = new SqliteConnection(connectionString);
        await keeper.OpenAsync();
        var options = new DbContextOptionsBuilder<SqliteContext>().UseSqlite(connectionString).Options;
        await using var stale = new SqliteContext(options);
        await stale.Database.EnsureCreatedAsync();
        await using var fresh = new SqliteContext(options);
        var first = await new DocumentSequenceService(fresh).NextPurchaseContractNoAsync(17);
        var sequence = await stale.DocumentSequences.SingleAsync();
        var second = await new DocumentSequenceService(fresh).NextPurchaseContractNoAsync(17);
        var third = await new DocumentSequenceService(stale).NextPurchaseContractNoAsync(17);
        Assert.AreEqual($"PC-C17-{DateTime.UtcNow:yyyyMM}-0001", first);
        Assert.AreEqual($"PC-C17-{DateTime.UtcNow:yyyyMM}-0002", second);
        Assert.AreEqual($"PC-C17-{DateTime.UtcNow:yyyyMM}-0003", third);
        Assert.AreEqual(3, await fresh.DocumentSequences.AsNoTracking().Select(item => item.CurrentValue).SingleAsync());
        var maximumCompanyNumber = await new DocumentSequenceService(fresh).NextPurchaseContractNoAsync(int.MaxValue);
        Assert.AreEqual($"PC-C{int.MaxValue}-{DateTime.UtcNow:yyyyMM}-0001", maximumCompanyNumber);
        Assert.IsTrue(maximumCompanyNumber.Length <= 50);
        Assert.IsTrue(fresh.DocumentSequences.Local.All(item => item.DocumentType.Length <= 50));
    }

    [TestMethod]
    public async Task ContradictoryContractTimingCannotBypassBeforeDeliveryGate()
    {
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _procurement.CreateContractAsync(
            _project.Id, _supplier.Id, _company.Id, null, null, "Contradictory", 141m,
            "CNY", DateTime.UtcNow.Date, null, "100%，先付款后发货", _manager, false,
            paymentTiming: ContractPaymentTiming.AfterAcceptance));
    }

    [TestMethod]
    public async Task ContractCreationAndDraftEditsRequireActualManagerAndDedicatedPermission()
    {
        await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => _procurement.CreateContractAsync(_project.Id, _supplier.Id, _company.Id,
            null, null, "Forged project", 100m, "CNY", DateTime.UtcNow.Date, null, null, _requester, false));
        var contract = await _procurement.CreateContractAsync(_project.Id, _supplier.Id, _company.Id,
            null, null, "Scoped draft", 100m, "CNY", DateTime.UtcNow.Date, null, null, _manager, false);
        await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => _procurement.UpdateDraftPaymentPlanAsync(contract.Id, contract.Version,
            ContractPaymentTiming.AfterAcceptance, "forged", _executor));
        foreach (var assignee in new[] { _manager.Id, _finance.Id, "missing", "" })
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _procurement.SubmitContractConfirmationAsync(contract.Id, contract.Version,
                _manager, procurementAssigneeId: assignee));
        contract.ConfirmationAssigneeId = _manager.Id;
        contract.ConfirmationSubmittedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();
        await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => _procurement.ConfirmContractAsync(contract.Id, contract.Version, true, "self review", _manager));
        Assert.AreEqual(PurchaseContractStatus.Draft, contract.Status);
    }

    [TestMethod]
    public async Task NewContractRequiresIndependentProcurementApprovalAndReturnResubmission()
    {
        await _financeService.CreateAndActivateBudgetAsync(_project.Id, 141m, DateTime.UtcNow, "Arrangement", _finance);
        var contract = await _procurement.CreateContractAsync(_project.Id, _supplier.Id, _company.Id,
            null, "NEW-OWNER", "Owner confirmation", 141m, "CNY", DateTime.UtcNow.Date, null,
            "30% before delivery; remainder after acceptance", _manager, false, paymentTiming: ContractPaymentTiming.Staged);
        Assert.IsTrue(contract.RequiresOwnerConfirmation);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _procurement.ActivateContractAsync(contract.Id, contract.Version, _finance));
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _procurement.SubmitContractConfirmationAsync(contract.Id, contract.Version, _manager, procurementAssigneeId: _executor.Id));
        await _procurement.SaveContractStagesAsync(contract.Id, contract.Version,
            [new ContractPaymentPlanStage(ContractPaymentTiming.BeforeDelivery, 30m, "Signing", false),
             new ContractPaymentPlanStage(ContractPaymentTiming.AfterAcceptance, 70m, "Acceptance", true)], _manager);
        var attachment = new Attachment { OriginalFileName = "signed.pdf", StorageArea = AttachmentStorageArea.Vault,
            StoragePath = "owner-confirmation/signed.pdf", Size = 100, Sha256 = new string('a', 64),
            UploadedById = _requester.Id, UploadedByDisplayName = _requester.DisplayName };
        _db.AttachmentLinks.Add(new AttachmentLink { Attachment = attachment, OwnerType = AttachmentOwnerType.PurchaseContract,
            OwnerId = contract.Id.ToString(), Category = AttachmentCategory.Contract,
            CreatedById = _requester.Id, CreatedByDisplayName = _requester.DisplayName });
        await _db.SaveChangesAsync();
        await _procurement.SubmitContractConfirmationAsync(contract.Id, contract.Version, _manager, procurementAssigneeId: _executor.Id);
        Assert.AreEqual(_executor.Id, contract.ConfirmationAssigneeId);
        Assert.AreEqual(_executor.Id, contract.ConfirmationAssigneeId);
        Assert.AreEqual(141m, (await _financeService.GetBudgetSummaryAsync(_project.Id)).Committed);
        Assert.IsNotNull(contract.ConfirmationSubmittedAt);
        await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => _procurement.ConfirmContractAsync(contract.Id, contract.Version, true, "Confirmed", _finance));
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _procurement.UpdateDraftPaymentPlanAsync(contract.Id, contract.Version,
            ContractPaymentTiming.BeforeDelivery, "Changed during review", _manager));
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _procurement.DeleteContractDraftAsync(contract.Id, contract.Version, "Delete pending", _manager, true));
        await _procurement.ConfirmContractAsync(contract.Id, contract.Version, false, "Clarify invoice requirement", _executor);
        Assert.IsNull(contract.ConfirmationAssigneeId);
        Assert.AreEqual("Clarify invoice requirement", contract.ConfirmationReturnReason);
        Assert.AreEqual(141m, (await _financeService.GetBudgetSummaryAsync(_project.Id)).Available);
        await _procurement.UpdateDraftPaymentPlanAsync(contract.Id, contract.Version, ContractPaymentTiming.Staged,
            "30% before delivery without invoice; 70% after acceptance with genuine invoice", _manager);
        await _procurement.SubmitContractConfirmationAsync(contract.Id, contract.Version, _manager, procurementAssigneeId: _executor.Id);
        Assert.AreEqual(_executor.Id, contract.ConfirmationAssigneeId);
        await _procurement.ConfirmContractAsync(contract.Id, contract.Version, true, "Original and plan checked", _executor);
        Assert.AreEqual(PurchaseContractStatus.Draft, contract.Status);
        _db.UserClaims.Add(new IdentityUserClaim<string> { UserId = _finance.Id, ClaimType = "Permission", ClaimValue = "CanApprovePayments" });
        await _db.SaveChangesAsync();
        await _procurement.ClaimContractDutyAsync(contract.Id, contract.Version, _finance);
        await _db.Entry(contract).ReloadAsync();
        await _procurement.ConfirmContractAsync(contract.Id, contract.Version, true, "Budget and terms checked", _finance);
        Assert.AreEqual(PurchaseContractStatus.Active, contract.Status);
        Assert.AreEqual(_finance.Id, contract.OwnerConfirmedById);
        Assert.IsNotNull(contract.OwnerConfirmedAt);
        Assert.AreEqual(0, await _db.SupplierPrepayments.CountAsync());
        Assert.AreEqual(0, await _db.Payments.CountAsync());
        var order = await _procurement.CreateOrderDraftAsync(_company.Id, _supplier.Id, contract.Id, "CNY", "Confirmed contract", _requester);
        await _procurement.AddOrderLineAsync(order.Id, "Goods", null, 1m, 141m, false,
            new Dictionary<int, decimal> { [_project.CostObject!.Id] = 141m }, _requester);
        await _procurement.SubmitOrderAsync(order.Id, order.Version, _requester);
        var milestones = await _db.PurchaseContractPaymentMilestones.Where(item => item.PurchaseOrderId == order.Id).ToListAsync();
        Assert.AreEqual(2, milestones.Count);
        Assert.AreEqual(42.30m, milestones.Single(item => item.PaymentTiming == ContractPaymentTiming.BeforeDelivery).Amount);
        Assert.AreEqual(98.70m, milestones.Single(item => item.PaymentTiming == ContractPaymentTiming.AfterAcceptance).Amount);
        Assert.IsTrue(milestones.All(item => item.InvoiceRequirementConfirmed));
        Assert.AreEqual(0, await _db.SupplierPrepayments.CountAsync());
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task BeforeDeliveryFinanceGateRequiresConfirmedFullStructuredMilestones(bool staged)
    {
        var contract = await _procurement.CreateContractAsync(_project.Id, _supplier.Id, _company.Id,
            null, "PC-FIRST", "First payment", 141m, "CNY", DateTime.UtcNow.Date, null,
            "Original terms", _manager, false);
        contract.PaymentTerms = "100%，先付款后发货";
        contract.PaymentTiming = staged ? ContractPaymentTiming.Staged : ContractPaymentTiming.BeforeDelivery;
        contract.RequiresOwnerConfirmation = false; // Historical contract fixture: not a new prepayment draft.
        await _db.SaveChangesAsync();
        await _procurement.ActivateContractAsync(contract.Id, contract.Version, _finance);
        var order = await _procurement.CreateOrderDraftAsync(_company.Id, _supplier.Id, contract.Id, "CNY", null, _requester);
        await _procurement.AddOrderLineAsync(order.Id, "Goods", null, 1, 141m, true,
            new Dictionary<int, decimal> { [_project.CostObject!.Id] = 141m }, _requester);
        _db.ChangeTracker.Clear();
        order = await _db.PurchaseOrders.SingleAsync(item => item.Id == order.Id);
        await _procurement.SubmitOrderAsync(order.Id, order.Version, _requester);
        var projectTask = await _db.PurchaseOrderApprovalTasks.SingleAsync(item =>
            item.PurchaseOrderId == order.Id && item.StepType == PurchaseOrderApprovalStepType.ProjectManager);
        await _procurement.ActOnOrderAsync(projectTask.Id, PurchaseOrderApprovalTaskStatus.Approved, "Approved", _manager, false);
        var procurementTask = await _db.PurchaseOrderApprovalTasks.SingleAsync(item =>
            item.PurchaseOrderId == order.Id && item.StepType == PurchaseOrderApprovalStepType.Procurement);
        await _procurement.ActOnOrderAsync(procurementTask.Id, PurchaseOrderApprovalTaskStatus.Approved,
            "Approved", _executor, false, canExecuteProcurement: true);
        var financeTask = await _db.PurchaseOrderApprovalTasks.SingleAsync(item =>
            item.PurchaseOrderId == order.Id && item.StepType == PurchaseOrderApprovalStepType.Finance);
        async Task Blocked() => await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            _procurement.ActOnOrderAsync(financeTask.Id, PurchaseOrderApprovalTaskStatus.Approved, "Approved", _finance, true));
        await Blocked();
        var milestone = new PurchaseContractPaymentMilestone { PurchaseContractId = contract.Id,
            PurchaseOrderId = order.Id, Amount = 140m, Trigger = "Before delivery", DueDate = DateTime.UtcNow,
            PaymentTiming = ContractPaymentTiming.BeforeDelivery };
        _db.PurchaseContractPaymentMilestones.Add(milestone);
        await _db.SaveChangesAsync();
        await Blocked();
        milestone.Amount = 141m;
        await _db.SaveChangesAsync();
        await Blocked();
        milestone.InvoiceRequirementConfirmed = true;
        milestone.PaymentTiming = ContractPaymentTiming.AfterAcceptance;
        await _db.SaveChangesAsync();
        await Blocked();
        milestone.PaymentTiming = ContractPaymentTiming.BeforeDelivery;
        if (staged)
        {
            await _db.SaveChangesAsync();
            await Blocked();
            milestone.Amount = 42.30m;
            _db.PurchaseContractPaymentMilestones.Add(new PurchaseContractPaymentMilestone
            {
                PurchaseContractId = contract.Id, PurchaseOrderId = order.Id, Amount = 98.70m,
                Trigger = "Acceptance and genuine invoice", PaymentTiming = ContractPaymentTiming.AfterAcceptance,
                InvoiceRequirementConfirmed = true, RequiresInvoiceBeforePayment = true
            });
        }
        await _db.SaveChangesAsync();
        await _procurement.ActOnOrderAsync(financeTask.Id, PurchaseOrderApprovalTaskStatus.Approved, "Approved", _finance, true);
        Assert.AreEqual(PurchaseOrderApprovalStatus.Approved, order.ApprovalStatus);
    }

    [TestMethod]
    public async Task UnclassifiedPaymentTermsBlockFinanceButUncontractedOrdersRemainUnchanged()
    {
        var contract = await _procurement.CreateContractAsync(_project.Id, _supplier.Id, _company.Id,
            null, "PC-OLD", "Old payment", 141m, "CNY", DateTime.UtcNow.Date, null,
            "Legacy terms", _manager, false);
        contract.RequiresOwnerConfirmation = false; // Historical contract fixture.
        await _db.SaveChangesAsync();
        await _procurement.ActivateContractAsync(contract.Id, contract.Version, _finance);
        var order = await _procurement.CreateOrderDraftAsync(_company.Id, _supplier.Id, contract.Id, "CNY", null, _requester);
        await _procurement.AddOrderLineAsync(order.Id, "Goods", null, 1, 141m, true,
            new Dictionary<int, decimal> { [_project.CostObject!.Id] = 141m }, _requester);
        _db.ChangeTracker.Clear();
        order = await _db.PurchaseOrders.SingleAsync(item => item.Id == order.Id);
        await _procurement.SubmitOrderAsync(order.Id, order.Version, _requester);
        var projectTask = await _db.PurchaseOrderApprovalTasks.SingleAsync(item => item.PurchaseOrderId == order.Id && item.StepType == PurchaseOrderApprovalStepType.ProjectManager);
        await _procurement.ActOnOrderAsync(projectTask.Id, PurchaseOrderApprovalTaskStatus.Approved, "Approved", _manager, false);
        var procurementTask = await _db.PurchaseOrderApprovalTasks.SingleAsync(item => item.PurchaseOrderId == order.Id && item.StepType == PurchaseOrderApprovalStepType.Procurement);
        await _procurement.ActOnOrderAsync(procurementTask.Id, PurchaseOrderApprovalTaskStatus.Approved, "Approved", _executor, false, canExecuteProcurement: true);
        var financeTask = await _db.PurchaseOrderApprovalTasks.SingleAsync(item => item.PurchaseOrderId == order.Id && item.StepType == PurchaseOrderApprovalStepType.Finance);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _procurement.ActOnOrderAsync(financeTask.Id,
            PurchaseOrderApprovalTaskStatus.Approved, "Approved", _finance, true));
        Assert.AreEqual(PurchaseOrderApprovalTaskStatus.Pending, financeTask.Status);
    }

    [TestMethod]
    public async Task ExistingReturnedOrderCanClassifySignedContractBeforeMilestones()
    {
        var contract = await _procurement.CreateContractAsync(_project.Id, _supplier.Id, _company.Id,
            null, null, "Before delivery contract", 100m, "CNY", DateTime.UtcNow.Date,
            null, "100%，先付款后发货", _manager, false);
        contract.RequiresOwnerConfirmation = false; // Historical contract fixture.
        await _db.SaveChangesAsync();
        await _procurement.ActivateContractAsync(contract.Id, contract.Version, _finance);
        var order = await _procurement.CreateOrderDraftAsync(_company.Id, _supplier.Id, contract.Id,
            "CNY", "Signed order", _requester);
        order.BusinessStatus = PurchaseOrderBusinessStatus.Returned;
        order.ApprovalStatus = PurchaseOrderApprovalStatus.Returned;
        var signed = new Attachment { StoragePath = $"business-attachments/{_finance.Id}/signed.pdf",
            OriginalFileName = "signed.pdf", StorageArea = AttachmentStorageArea.Vault,
            UploadedById = _finance.Id, Size = 12, Sha256 = new string('a', 64) };
        _db.AttachmentLinks.Add(new AttachmentLink { Attachment = signed,
            OwnerType = AttachmentOwnerType.PurchaseContract, OwnerId = contract.Id.ToString(),
            Category = AttachmentCategory.Contract });
        await _db.SaveChangesAsync();
        var classified = await _procurement.ClassifyActiveContractPaymentTimingAsync(contract.Id,
            contract.Version, ContractPaymentTiming.BeforeDelivery, "Signed original reviewed", signed.Id, _finance);
        Assert.AreEqual(ContractPaymentTiming.BeforeDelivery, classified.PaymentTiming);
        Assert.AreEqual("100%，先付款后发货", classified.PaymentTerms);
        Assert.IsTrue(await _db.AuditEntries.AnyAsync(entry => entry.Action == "PaymentTimingClassified" && entry.TargetId == contract.Id.ToString()));
        Assert.IsTrue(await _db.OutboxMessages.AnyAsync(message => message.Type == "PurchaseContractPaymentTimingClassified"));
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _procurement.ClassifyActiveContractPaymentTimingAsync(
            contract.Id, contract.Version, ContractPaymentTiming.AfterAcceptance, "Contradicts signed original", signed.Id, _finance));
    }

    [TestMethod]
    public async Task ContractBackedOrdersCannotExceedContractAmount()
    {
        var contract = await _procurement.CreateContractAsync(
            _project.Id, _supplier.Id, _company.Id, null, "PC-LIMIT", "Limited", 100m, "CNY",
            DateTime.UtcNow.Date, null, null, _manager, false);
        contract.RequiresOwnerConfirmation = false; // Historical contract fixture.
        await _db.SaveChangesAsync();
        await _procurement.ActivateContractAsync(contract.Id, contract.Version, _finance);
        var first = await _procurement.CreateOrderDraftAsync(_company.Id, _supplier.Id, contract.Id, "CNY", null, _requester);
        await _procurement.AddOrderLineAsync(first.Id, "First", null, 1, 80m, true,
            new Dictionary<int, decimal> { [_project.CostObject!.Id] = 80m }, _requester);
        _db.ChangeTracker.Clear();
        first = await _db.PurchaseOrders.SingleAsync(item => item.Id == first.Id);
        await _procurement.SubmitOrderAsync(first.Id, first.Version, _requester);
        var second = await _procurement.CreateOrderDraftAsync(_company.Id, _supplier.Id, contract.Id, "CNY", null, _requester);
        await _procurement.AddOrderLineAsync(second.Id, "Second", null, 1, 30m, true,
            new Dictionary<int, decimal> { [_project.CostObject!.Id] = 30m }, _requester);
        _db.ChangeTracker.Clear();
        second = await _db.PurchaseOrders.SingleAsync(item => item.Id == second.Id);

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _procurement.SubmitOrderAsync(second.Id, second.Version, _requester));
        _db.ChangeTracker.Clear();
        Assert.AreEqual(PurchaseOrderBusinessStatus.Draft, (await _db.PurchaseOrders.FindAsync(second.Id))?.BusinessStatus);
    }

    private Task<PurchaseContract> CreateDeletionDraftAsync() => _procurement.CreateContractAsync(
        _project.Id, _supplier.Id, _company.Id, null, null, "Deletion draft", 100m, "CNY",
        DateTime.UtcNow.Date, null, null, _manager, false);

    [TestMethod]
    public async Task ContractDraftDeletionRetainsDataAttachmentsAndTransactionalAudit()
    {
        var contract = await CreateDeletionDraftAsync();
        var attachment = new Attachment { StoragePath = "retained.pdf", OriginalFileName = "retained.pdf",
            StorageArea = AttachmentStorageArea.Vault, Size = 10, Sha256 = new string('a', 64) };
        var link = new AttachmentLink { Attachment = attachment, OwnerType = AttachmentOwnerType.PurchaseContract,
            OwnerId = contract.Id.ToString(), Category = AttachmentCategory.Contract };
        _db.AttachmentLinks.Add(link);
        await _db.SaveChangesAsync();
        var version = contract.Version;
        await _procurement.DeleteContractDraftAsync(contract.Id, version, " duplicate draft ", _manager, true);
        _db.ChangeTracker.Clear();
        var retained = await _db.PurchaseContracts.SingleAsync(item => item.Id == contract.Id);
        Assert.AreEqual(PurchaseContractStatus.Cancelled, retained.Status);
        Assert.IsTrue(retained.Version > version);
        Assert.AreEqual(contract.ContractNo, retained.ContractNo);
        Assert.AreEqual(100m, retained.ContractAmount);
        Assert.IsTrue(await _db.AttachmentLinks.AnyAsync(item => item.Id == link.Id && item.RemovedAt == null));
        Assert.IsTrue(await _db.Attachments.AnyAsync(item => item.Id == attachment.Id && item.DeletedAt == null));
        var audit = await _db.AuditEntries.SingleAsync(item => item.TargetId == contract.Id.ToString() && item.Action == "DraftDeleted");
        Assert.AreEqual(_manager.Id, audit.ActorId);
        Assert.Contains("duplicate draft", audit.MetadataJson!);
        Assert.Contains("DeletedAtUtc", audit.MetadataJson!);
        Assert.IsTrue(await _db.OutboxMessages.AnyAsync(item => item.Type == "PurchaseContractDraftDeleted"));
    }

    [TestMethod]
    public async Task ContractDraftDeletionRejectsPermissionReasonActiveAndStaleVersion()
    {
        var contract = await CreateDeletionDraftAsync();
        await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => _procurement.DeleteContractDraftAsync(contract.Id, contract.Version, "reason", _finance, false));
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _procurement.DeleteContractDraftAsync(contract.Id, contract.Version, " ", _manager, true));
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _procurement.DeleteContractDraftAsync(contract.Id, contract.Version, new string('x', 1001), _manager, true));
        await Assert.ThrowsExactlyAsync<DbUpdateConcurrencyException>(() => _procurement.DeleteContractDraftAsync(contract.Id, contract.Version - 1, "reason", _manager, true));
        contract.RequiresOwnerConfirmation = false; // Historical contract fixture.
        await _db.SaveChangesAsync();
        await _procurement.ActivateContractAsync(contract.Id, contract.Version, _finance);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _procurement.DeleteContractDraftAsync(contract.Id, contract.Version, "reason", _manager, true));
        Assert.IsFalse(await _db.AuditEntries.AnyAsync(item => item.Action == "DraftDeleted"));
        Assert.IsFalse(await _db.OutboxMessages.AnyAsync(item => item.Type == "PurchaseContractDraftDeleted"));
    }

    [TestMethod]
    public async Task ContractDraftDeletionRejectsAnyOrderOrMilestoneReference()
    {
        var contract = await CreateDeletionDraftAsync();
        var order = await _procurement.CreateOrderDraftAsync(_company.Id, _supplier.Id, null, "CNY", null, _requester);
        order.PurchaseContractId = contract.Id;
        order.BusinessStatus = PurchaseOrderBusinessStatus.Cancelled;
        await _db.SaveChangesAsync();
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _procurement.DeleteContractDraftAsync(contract.Id, contract.Version, "reason", _manager, true));
        order.PurchaseContractId = null;
        _db.PurchaseContractPaymentMilestones.Add(new PurchaseContractPaymentMilestone
        { PurchaseContractId = contract.Id, PurchaseOrderId = order.Id, Trigger = "Referenced", Amount = 1m });
        await _db.SaveChangesAsync();
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _procurement.DeleteContractDraftAsync(contract.Id, contract.Version, "reason", _manager, true));
        Assert.AreEqual(PurchaseContractStatus.Draft, contract.Status);
        Assert.IsFalse(await _db.AuditEntries.AnyAsync(item => item.Action == "DraftDeleted"));
    }

    [TestMethod]
    public async Task RequesterCanDeleteUnsubmittedPurchaseOrderDraft()
    {
        var order = await _procurement.CreateOrderDraftAsync(_company.Id, _supplier.Id, null, "CNY", "Discard me", _requester);
        await _procurement.AddOrderLineAsync(order.Id, "Draft line", null, 1, 50m, true,
            new Dictionary<int, decimal> { [_project.CostObject!.Id] = 50m }, _requester);

        await _procurement.DeleteUnsubmittedOrderDraftAsync(order.Id, _requester);

        Assert.AreEqual(0, await _db.PurchaseOrders.CountAsync(item => item.Id == order.Id));
        Assert.AreEqual(0, await _db.PurchaseOrderLines.CountAsync(item => item.PurchaseOrderId == order.Id));
        Assert.IsTrue(await _db.AuditEntries.AnyAsync(entry => entry.TargetType == "PurchaseOrder" && entry.TargetId == order.Id.ToString() && entry.Action == "DraftDeleted"));
        Assert.IsTrue(await _db.OutboxMessages.AnyAsync(message => message.Type == "PurchaseOrderDraftDeleted"));
    }

    [TestMethod]
    public async Task SubmittedPurchaseOrderCannotBeDeletedAsDraft()
    {
        var order = await CreateAndApproveOrderAsync(50m);

        await Assert.ThrowsExactlyAsync<KeyNotFoundException>(() => _procurement.DeleteUnsubmittedOrderDraftAsync(order.Id, _requester));

        Assert.IsNotNull(await _db.PurchaseOrders.FindAsync(order.Id));
    }

    [TestMethod]
    public async Task AddingPurchaseOrderLineCannotExceedAvailableBudget()
    {
        await _financeService.CreateAndActivateBudgetAsync(_project.Id, 100m, DateTime.UtcNow.Date, null, _finance);
        var order = await _procurement.CreateOrderDraftAsync(_company.Id, _supplier.Id, null, "CNY", null, _requester);

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _procurement.AddOrderLineAsync(
            order.Id, "Over budget", null, 1, 100.01m, true,
            new Dictionary<int, decimal> { [_project.CostObject!.Id] = 100.01m }, _requester));

        _db.ChangeTracker.Clear();
        Assert.AreEqual(0m, (await _db.PurchaseOrders.FindAsync(order.Id))?.TotalAmount);
        Assert.AreEqual(0, await _db.PurchaseOrderLines.CountAsync(line => line.PurchaseOrderId == order.Id));
    }

    [TestMethod]
    public async Task FinanceBudgetRaceReturnsOrderToRequesterWithoutCommitment()
    {
        await _financeService.CreateAndActivateBudgetAsync(_project.Id, 100m, DateTime.UtcNow.Date, null, _finance);
        var order = await _procurement.CreateOrderDraftAsync(_company.Id, _supplier.Id, null, "CNY", null, _requester);
        await _procurement.AddOrderLineAsync(order.Id, "Budget race", null, 1, 100m, true,
            new Dictionary<int, decimal> { [_project.CostObject!.Id] = 100m }, _requester);
        _db.ChangeTracker.Clear();
        order = await _db.PurchaseOrders.SingleAsync(item => item.Id == order.Id);
        await _procurement.SubmitOrderAsync(order.Id, order.Version, _requester);
        _db.ChangeTracker.Clear();
        var projectTask = await _db.PurchaseOrderApprovalTasks.SingleAsync(item =>
            item.PurchaseOrderId == order.Id && item.StepType == PurchaseOrderApprovalStepType.ProjectManager);
        await _procurement.ActOnOrderAsync(projectTask.Id, PurchaseOrderApprovalTaskStatus.Approved, "Approved", _manager, false);
        _db.ChangeTracker.Clear();
        var procurementTask = await _db.PurchaseOrderApprovalTasks.SingleAsync(item =>
            item.PurchaseOrderId == order.Id && item.StepType == PurchaseOrderApprovalStepType.Procurement);
        await _procurement.ActOnOrderAsync(procurementTask.Id, PurchaseOrderApprovalTaskStatus.Approved, "Procurement approved", _finance, false, false, true);

        _db.ProjectCosts.Add(new ProjectCost
        {
            ProjectId = _project.Id,
            CostObjectId = _project.CostObject!.Id,
            SourceType = ProjectCostSourceType.DirectPayment,
            SourceId = "budget-race",
            SourceLineId = _project.CostObject.Id.ToString(),
            Amount = 50m,
            Currency = "CNY",
            BaseAmount = 50m,
            BaseCurrency = "CNY",
            CostDate = DateTime.UtcNow.Date,
            Status = ProjectCostStatus.Actual
        });
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();
        var financeTask = await _db.PurchaseOrderApprovalTasks.SingleAsync(item =>
            item.PurchaseOrderId == order.Id && item.StepType == PurchaseOrderApprovalStepType.Finance);

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _procurement.ActOnOrderAsync(
            financeTask.Id, PurchaseOrderApprovalTaskStatus.Approved, "Approved", _finance, true));

        _db.ChangeTracker.Clear();
        Assert.AreEqual(PurchaseOrderBusinessStatus.Returned,
            (await _db.PurchaseOrders.FindAsync(order.Id))?.BusinessStatus);
        var returnedTask = await _db.PurchaseOrderApprovalTasks.FindAsync(financeTask.Id);
        Assert.AreEqual(PurchaseOrderApprovalTaskStatus.Returned, returnedTask?.Status);
        Assert.AreEqual("BudgetInsufficient", returnedTask?.Comment);
        Assert.AreEqual(0, await _db.ProjectCosts.CountAsync(cost =>
            cost.SourceType == ProjectCostSourceType.PurchaseOrder && cost.SourceId == order.Id.ToString()));
        Assert.AreEqual(0, await _db.ProjectBudgetCommitments.CountAsync(commitment =>
            commitment.SourceType == "PurchaseOrder" && commitment.SourceId == order.Id.ToString()));
    }

    [TestMethod]
    public async Task PurchaseOrderRejectionRequiresExplicitConfirmation()
    {
        var order = await _procurement.CreateOrderDraftAsync(_company.Id, _supplier.Id, null, "CNY", null, _requester);
        await _procurement.AddOrderLineAsync(order.Id, "Reject me", null, 1, 50m, true,
            new Dictionary<int, decimal> { [_project.CostObject!.Id] = 50m }, _requester);
        _db.ChangeTracker.Clear();
        order = await _db.PurchaseOrders.SingleAsync(item => item.Id == order.Id);
        await _procurement.SubmitOrderAsync(order.Id, order.Version, _requester);
        _db.ChangeTracker.Clear();
        var task = await _db.PurchaseOrderApprovalTasks.SingleAsync(item => item.PurchaseOrderId == order.Id && item.StepType == PurchaseOrderApprovalStepType.ProjectManager);

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _procurement.ActOnOrderAsync(
            task.Id, PurchaseOrderApprovalTaskStatus.Rejected, "Not needed", _manager, false));
        _db.ChangeTracker.Clear();
        Assert.AreEqual(PurchaseOrderApprovalTaskStatus.Pending,
            (await _db.PurchaseOrderApprovalTasks.FindAsync(task.Id))?.Status);

        await _procurement.ActOnOrderAsync(
            task.Id, PurchaseOrderApprovalTaskStatus.Rejected, "Not needed", _manager, false, true);
        _db.ChangeTracker.Clear();
        Assert.AreEqual(PurchaseOrderApprovalTaskStatus.Rejected,
            (await _db.PurchaseOrderApprovalTasks.FindAsync(task.Id))?.Status);
        Assert.AreEqual(PurchaseOrderBusinessStatus.Rejected,
            (await _db.PurchaseOrders.FindAsync(order.Id))?.BusinessStatus);
    }

    [TestMethod]
    public async Task ProjectManagerRequesterSkipsSelfApprovalThenRequiresProcurementAndFinance()
    {
        var order = await _procurement.CreateOrderDraftAsync(_company.Id, _supplier.Id, null, "CNY", null, _manager);
        await _procurement.AddOrderLineAsync(order.Id, "Manager request", null, 1, 50m, true,
            new Dictionary<int, decimal> { [_project.CostObject!.Id] = 50m }, _manager);
        _db.ChangeTracker.Clear();
        order = await _db.PurchaseOrders.SingleAsync(item => item.Id == order.Id);

        await _procurement.SubmitOrderAsync(order.Id, order.Version, _manager);
        _db.ChangeTracker.Clear();
        Assert.AreEqual(PurchaseOrderBusinessStatus.ProcurementReview, (await _db.PurchaseOrders.FindAsync(order.Id))?.BusinessStatus);
        Assert.AreEqual(0, await _db.PurchaseOrderApprovalTasks.CountAsync(task =>
            task.PurchaseOrderId == order.Id && task.StepType == PurchaseOrderApprovalStepType.ProjectManager));
        var procurementTask = await _db.PurchaseOrderApprovalTasks.SingleAsync(task =>
            task.PurchaseOrderId == order.Id && task.StepType == PurchaseOrderApprovalStepType.Procurement &&
            task.Status == PurchaseOrderApprovalTaskStatus.Pending);
        var financeTask = await _db.PurchaseOrderApprovalTasks.SingleAsync(task =>
            task.PurchaseOrderId == order.Id && task.StepType == PurchaseOrderApprovalStepType.Finance);
        Assert.AreEqual(PurchaseOrderApprovalTaskStatus.Waiting, financeTask.Status);

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _procurement.ActOnOrderAsync(
            procurementTask.Id, PurchaseOrderApprovalTaskStatus.Approved, "Self", _manager, false, false, true));
        await _procurement.ActOnOrderAsync(procurementTask.Id, PurchaseOrderApprovalTaskStatus.Approved, "Procurement approved", _finance, false, false, true);
        _db.ChangeTracker.Clear();
        Assert.AreEqual(PurchaseOrderBusinessStatus.FinanceReview, (await _db.PurchaseOrders.FindAsync(order.Id))?.BusinessStatus);
        financeTask = await _db.PurchaseOrderApprovalTasks.SingleAsync(task => task.Id == financeTask.Id);
        Assert.AreEqual(PurchaseOrderApprovalTaskStatus.Pending, financeTask.Status);

        await _procurement.ActOnOrderAsync(financeTask.Id, PurchaseOrderApprovalTaskStatus.Approved, "Finance approved", _finance, true);
        Assert.AreEqual(PurchaseOrderBusinessStatus.Approved, (await _db.PurchaseOrders.FindAsync(order.Id))?.BusinessStatus);
    }

    [TestMethod]
    public async Task ReturnedOrderSkipsProjectManagerWhenRequesterNowManagesTheProject()
    {
        var order = await _procurement.CreateOrderDraftAsync(_company.Id, _supplier.Id, null, "CNY", null, _requester);
        await _procurement.AddOrderLineAsync(order.Id, "Changed project manager", null, 1, 50m, true,
            new Dictionary<int, decimal> { [_project.CostObject!.Id] = 50m }, _requester);
        _db.ChangeTracker.Clear();
        order = await _db.PurchaseOrders.SingleAsync(item => item.Id == order.Id);
        await _procurement.SubmitOrderAsync(order.Id, order.Version, _requester);
        var managerTask = await _db.PurchaseOrderApprovalTasks.SingleAsync(task =>
            task.PurchaseOrderId == order.Id && task.StepType == PurchaseOrderApprovalStepType.ProjectManager);
        await _procurement.ActOnOrderAsync(managerTask.Id, PurchaseOrderApprovalTaskStatus.Returned, "Please revise", _manager, false);
        var project = await _db.Projects.SingleAsync(item => item.Id == _project.Id);
        project.ManagerId = _requester.Id;
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();
        order = await _db.PurchaseOrders.SingleAsync(item => item.Id == order.Id);

        await _procurement.SubmitOrderAsync(order.Id, order.Version, _requester);
        _db.ChangeTracker.Clear();

        Assert.AreEqual(PurchaseOrderBusinessStatus.ProcurementReview, (await _db.PurchaseOrders.FindAsync(order.Id))?.BusinessStatus);
        var tasks = await _db.PurchaseOrderApprovalTasks.Where(task => task.PurchaseOrderId == order.Id).ToListAsync();
        var oldAttempt = tasks.Where(task => task.Attempt == 1).ToList();
        Assert.HasCount(3, oldAttempt);
        var returned = oldAttempt.Single(task => task.Id == managerTask.Id);
        Assert.AreEqual(PurchaseOrderApprovalTaskStatus.Returned, returned.Status);
        Assert.AreEqual("Please revise", returned.Comment);
        Assert.IsTrue(oldAttempt.Where(task => task.Id != managerTask.Id).All(task => task.Status == PurchaseOrderApprovalTaskStatus.Cancelled));
        var currentAttempt = tasks.Where(task => task.Attempt == 2).ToList();
        Assert.HasCount(2, currentAttempt);
        var procurement = currentAttempt.Single(task => task.StepType == PurchaseOrderApprovalStepType.Procurement);
        var finance = currentAttempt.Single(task => task.StepType == PurchaseOrderApprovalStepType.Finance);
        Assert.AreEqual(PurchaseOrderApprovalTaskStatus.Pending, procurement.Status);
        Assert.AreEqual(PurchaseOrderApprovalTaskStatus.Waiting, finance.Status);

        await _procurement.ActOnOrderAsync(procurement.Id, PurchaseOrderApprovalTaskStatus.Approved, "Approved", _executor, false, false, true);
        await _procurement.ActOnOrderAsync(finance.Id, PurchaseOrderApprovalTaskStatus.Approved, "Approved", _finance, true);
        Assert.AreEqual(PurchaseOrderBusinessStatus.Approved, (await _db.PurchaseOrders.FindAsync(order.Id))?.BusinessStatus);
    }

    [TestMethod]
    public async Task RequesterCannotApproveOwnPurchaseOrder()
    {
        var order = await _procurement.CreateOrderDraftAsync(_company.Id, _supplier.Id, null, "CNY", null, _requester);
        await _procurement.AddOrderLineAsync(order.Id, "Self approve", null, 1, 50m, true,
            new Dictionary<int, decimal> { [_project.CostObject!.Id] = 50m }, _requester);
        _db.ChangeTracker.Clear();
        order = await _db.PurchaseOrders.SingleAsync(item => item.Id == order.Id);
        await _procurement.SubmitOrderAsync(order.Id, order.Version, _requester);
        _db.ChangeTracker.Clear();
        var task = await _db.PurchaseOrderApprovalTasks.SingleAsync(item => item.PurchaseOrderId == order.Id && item.StepType == PurchaseOrderApprovalStepType.ProjectManager);

        await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => _procurement.ActOnOrderAsync(task.Id, PurchaseOrderApprovalTaskStatus.Approved, "Self", _requester, false));
    }

    [TestMethod]
    public async Task PhysicalBatchesRequirePhotoPmConfirmationAndSingleFinalFinancePosting()
    {
        await _financeService.CreateAndActivateBudgetAsync(_project.Id, 1000m, DateTime.UtcNow.Date, null, _finance);
        var order = await CreateAndApproveOrderAsync(400m);
        order = await _db.PurchaseOrders.Include(item => item.Lines).SingleAsync(item => item.Id == order.Id);

        var assetLine = order.Lines.Single();
        assetLine.CreatesAsset = true;
        await _db.SaveChangesAsync();
        var first = await _procurement.CreateDeliveryAcceptanceDraftAsync(order.Id, new Dictionary<long, decimal> { [assetLine.Id] = 150m }, DateTime.UtcNow.Date, DateTime.UtcNow.Date.AddDays(30), "First", _requester);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _procurement.SubmitDeliveryAcceptanceAsync(first.Id, _requester));
        await AttachReceiptPhotoOnlyAsync(first);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _procurement.SubmitDeliveryAcceptanceAsync(first.Id, _requester));
        await AttachDeliveryNoteAsync(first);
        first.IsCompleteReceiptDeclared = false;
        await _procurement.SubmitDeliveryAcceptanceAsync(first.Id, _requester);
        var firstEvidenceCategories = await _db.AttachmentLinks.Where(link => link.OwnerType == AttachmentOwnerType.DeliveryAcceptance && link.OwnerId == first.Id.ToString()).Select(link => link.Category).ToListAsync();
        CollectionAssert.AreEquivalent(new[] { AttachmentCategory.Receipt, AttachmentCategory.Delivery }, firstEvidenceCategories);
        var firstPm = await _db.DeliveryAcceptanceApprovalTasks.SingleAsync(task => task.DeliveryAcceptanceId == first.Id && task.StepType == DeliveryAcceptanceApprovalStepType.ProjectManager);
        await _procurement.ActOnDeliveryAcceptanceAsync(firstPm.Id, DeliveryAcceptanceApprovalTaskStatus.Approved, "Physical receipt confirmed", _manager, false);
        _db.ChangeTracker.Clear();
        Assert.AreEqual(DeliveryAcceptanceStatus.ProjectManagerApproved, (await _db.DeliveryAcceptances.FindAsync(first.Id))?.Status);
        Assert.AreEqual(0, await _db.Payables.CountAsync());
        Assert.AreEqual(0, await _db.AssetCandidates.CountAsync());
        Assert.AreEqual(0, await _db.DeliveryAcceptanceApprovalTasks.CountAsync(task => task.DeliveryAcceptanceId == first.Id && task.StepType == DeliveryAcceptanceApprovalStepType.Finance));
        Assert.IsNotNull((await _db.PurchaseOrderDeliveryClaims.SingleAsync()).ReleasedAt);

        var final = await _procurement.CreateDeliveryAcceptanceDraftAsync(order.Id,
            new Dictionary<long, decimal> { [assetLine.Id] = 250m }, DateTime.UtcNow.Date, DateTime.UtcNow.Date.AddDays(30), "Final", _requester);
        await AttachDeliveryNoteAsync(final);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _procurement.SubmitDeliveryAcceptanceAsync(final.Id, _requester));
        await AttachReceiptPhotoOnlyAsync(final);
        final.IsCompleteReceiptDeclared = true;
        await _procurement.SubmitDeliveryAcceptanceAsync(final.Id, _requester);
        var finalPm = await _db.DeliveryAcceptanceApprovalTasks.SingleAsync(task => task.DeliveryAcceptanceId == final.Id && task.StepType == DeliveryAcceptanceApprovalStepType.ProjectManager);
        await _procurement.ActOnDeliveryAcceptanceAsync(finalPm.Id, DeliveryAcceptanceApprovalTaskStatus.Approved, "Physical receipt confirmed", _manager, false);
        _db.ChangeTracker.Clear();
        var financeTask = await _db.DeliveryAcceptanceApprovalTasks.SingleAsync(task => task.DeliveryAcceptanceId == final.Id && task.StepType == DeliveryAcceptanceApprovalStepType.Finance && task.Status == DeliveryAcceptanceApprovalTaskStatus.Pending);
        Assert.AreEqual(0, await _db.Payables.CountAsync());
        await _procurement.ActOnDeliveryAcceptanceAsync(financeTask.Id, DeliveryAcceptanceApprovalTaskStatus.Approved, "Final aggregate approved", _finance, true);
        _db.ChangeTracker.Clear();
        Assert.AreEqual(1, await _db.Payables.CountAsync());
        Assert.AreEqual(250m, (await _db.DeliveryAcceptances.FindAsync(final.Id))!.Amount);
        Assert.AreEqual(1, await _db.AssetCandidates.CountAsync());
        var assetCandidate = await _db.AssetCandidates.SingleAsync();
        Assert.AreEqual(final.Id, assetCandidate.DeliveryAcceptanceId);
        Assert.AreEqual(400m, assetCandidate.AcceptedAmount);
        Assert.AreEqual(400m, (await _db.Payables.SingleAsync()).OriginalAmount);
        Assert.AreEqual(400m, await _db.ProjectCosts.Where(item => item.SourceType == ProjectCostSourceType.DeliveryAcceptance && item.Status == ProjectCostStatus.Actual).SumAsync(item => item.Amount));
        Assert.AreEqual(PurchaseOrderBusinessStatus.Accepted, (await _db.PurchaseOrders.FindAsync(order.Id))?.BusinessStatus);
        Assert.AreEqual(2, await _db.DeliveryAcceptances.CountAsync(item => item.PurchaseOrderId == order.Id && item.Status == DeliveryAcceptanceStatus.Approved));
    }

    [TestMethod]
    public async Task FinancePostingReconcilesSplitReceiptTailsOnEachOrderLine()
    {
        var order = await _procurement.CreateOrderDraftAsync(_company.Id, _supplier.Id, null, "CNY", null, _requester);
        var allocations = new Dictionary<int, decimal> { [_project.CostObject!.Id] = 0.01m };
        var firstLine = await _procurement.AddOrderLineAsync(order.Id, "Final batch completion", null, 1m, 0.01m, true, allocations, _requester);
        var secondLine = await _procurement.AddOrderLineAsync(order.Id, "Earlier batch completion", null, 1m, 0.01m, true, allocations, _requester);
        await SubmitAndApproveOrderAsync(order.Id);

        var batchQuantities = new Dictionary<long, decimal>[]
        {
            new() { [firstLine.Id] = 0.125m, [secondLine.Id] = 0.334m },
            new() { [firstLine.Id] = 0.125m, [secondLine.Id] = 0.333m },
            new() { [firstLine.Id] = 0.125m, [secondLine.Id] = 0.333m },
            new() { [firstLine.Id] = 0.625m }
        };
        var batchIds = new List<Guid>();
        var today = DateTime.UtcNow.Date;
        for (var i = 0; i < batchQuantities.Length; i++)
        {
            // Receipt dates need not follow confirmation order.
            var batch = await _procurement.CreateDeliveryAcceptanceDraftAsync(order.Id, batchQuantities[i], today.AddDays(-i), today.AddDays(30), null, _requester);
            batchIds.Add(batch.Id);
            await AttachPhotoAsync(batch);
            batch.IsCompleteReceiptDeclared = i == batchQuantities.Length - 1;
            await _procurement.SubmitDeliveryAcceptanceAsync(batch.Id, _requester);
            await ApproveAcceptanceAsync(batch.Id);
        }

        _db.ChangeTracker.Clear();
        var batches = await _db.DeliveryAcceptances.Include(batch => batch.Lines)
            .Where(batch => batch.PurchaseOrderId == order.Id).ToDictionaryAsync(batch => batch.Id);
        var allReceiptLines = batches.Values.SelectMany(batch => batch.Lines).ToList();
        Assert.HasCount(4, batches);
        Assert.IsTrue(batches.Values.All(batch => batch.Status == DeliveryAcceptanceStatus.Approved &&
            batch.Amount == batch.Lines.Sum(line => line.AcceptedAmount)));
        Assert.AreEqual(0.0034m, batches[batchIds[2]].Lines.Single(line => line.PurchaseOrderLineId == secondLine.Id).AcceptedAmount);
        Assert.AreEqual(0.0061m, batches[batchIds[3]].Lines.Single().AcceptedAmount);
        CollectionAssert.AreEqual(new[] { 0.0046m, 0.0046m, 0.0047m, 0.0061m }, batchIds.Select(id => batches[id].Amount).ToArray());

        var postedOrder = await _db.PurchaseOrders.Include(item => item.Lines).SingleAsync(item => item.Id == order.Id);
        Assert.AreEqual(PurchaseOrderBusinessStatus.Accepted, postedOrder.BusinessStatus);
        foreach (var line in postedOrder.Lines)
        {
            Assert.AreEqual(line.GrossAmount, line.AcceptedAmount);
            Assert.AreEqual(line.GrossAmount, allReceiptLines.Where(item => item.PurchaseOrderLineId == line.Id).Sum(item => item.AcceptedAmount));
        }
        var payable = await _db.Payables.SingleAsync();
        Assert.AreEqual(batchIds[^1], payable.DeliveryAcceptanceId);
        Assert.AreEqual(postedOrder.TotalAmount, payable.OriginalAmount);
        Assert.AreEqual(payable.OriginalAmount, batches.Values.Sum(batch => batch.Amount));
        Assert.AreEqual(payable.OriginalAmount, await _db.ProjectCosts.Where(cost =>
            cost.SourceType == ProjectCostSourceType.DeliveryAcceptance && cost.Status == ProjectCostStatus.Actual).SumAsync(cost => cost.Amount));
        var candidates = await _db.AssetCandidates.Where(candidate => candidate.PurchaseOrderId == order.Id).ToListAsync();
        Assert.HasCount(2, candidates);
        foreach (var candidate in candidates)
            Assert.AreEqual(postedOrder.Lines.Single(line => line.Id == candidate.PurchaseOrderLineId).GrossAmount, candidate.AcceptedAmount);
    }

    [TestMethod]
    public async Task DeliveryCompletionDeclarationMustMatchServerConfirmedQuantities()
    {
        var order = await CreateAndApproveOrderAsync(100m);
        order = await _db.PurchaseOrders.Include(item => item.Lines).SingleAsync(item => item.Id == order.Id);
        var partial = await _procurement.CreateDeliveryAcceptanceDraftAsync(order.Id,
            new Dictionary<long, decimal> { [order.Lines.Single().Id] = 50m }, DateTime.UtcNow.Date, DateTime.UtcNow.Date.AddDays(30), null, _requester);
        await AttachPhotoAsync(partial);
        partial.IsCompleteReceiptDeclared = true;

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _procurement.SubmitDeliveryAcceptanceAsync(partial.Id, _requester));

        partial.IsCompleteReceiptDeclared = false;
        await _procurement.SubmitDeliveryAcceptanceAsync(partial.Id, _requester);
        var managerTask = await _db.DeliveryAcceptanceApprovalTasks.SingleAsync(task => task.DeliveryAcceptanceId == partial.Id);
        await _procurement.ActOnDeliveryAcceptanceAsync(managerTask.Id, DeliveryAcceptanceApprovalTaskStatus.Approved, "Approved", _manager, false);
        _db.ChangeTracker.Clear();
        var final = await _procurement.CreateDeliveryAcceptanceDraftAsync(order.Id,
            new Dictionary<long, decimal> { [order.Lines.Single().Id] = 50m }, DateTime.UtcNow.Date, DateTime.UtcNow.Date.AddDays(30), null, _requester);
        await AttachPhotoAsync(final);
        final.IsCompleteReceiptDeclared = false;

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _procurement.SubmitDeliveryAcceptanceAsync(final.Id, _requester));

        final.IsCompleteReceiptDeclared = true;
        await _procurement.SubmitDeliveryAcceptanceAsync(final.Id, _requester);
        _db.ChangeTracker.Clear();
        Assert.IsFalse((await _db.DeliveryAcceptances.FindAsync(partial.Id))!.IsCompleteReceiptDeclared!.Value);
        Assert.IsTrue((await _db.DeliveryAcceptances.FindAsync(final.Id))!.IsCompleteReceiptDeclared!.Value);
    }

    [TestMethod]
    public async Task AtomicDeliveryAcceptanceApplicationFailureLeavesNoRecordClaimOrAttachmentLink()
    {
        var order = await CreateAndApproveOrderAsync(100m);
        order = await _db.PurchaseOrders.Include(item => item.Lines).SingleAsync(item => item.Id == order.Id);

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _procurement.SubmitDeliveryAcceptanceApplicationAsync(
            order.Id, new Dictionary<long, decimal> { [order.Lines.Single().Id] = 100m }, DateTime.UtcNow.Date, "No photo", true, "business-attachments/procurement-requester/evidence.pdf", "business-attachments/procurement-requester/note.pdf", _requester, new AttachmentAccessContext()));

        _db.ChangeTracker.Clear();
        Assert.AreEqual(0, await _db.DeliveryAcceptances.CountAsync(item => item.PurchaseOrderId == order.Id));
        Assert.AreEqual(0, await _db.PurchaseOrderDeliveryClaims.CountAsync());
        Assert.AreEqual(0, await _db.AttachmentLinks.CountAsync(item => item.OwnerType == AttachmentOwnerType.DeliveryAcceptance));
    }

    [TestMethod]
    public async Task FirstDeliveryAcceptanceDraftClaimsLineAndDeniesOtherMembers()
    {
        var order = await CreateAndApproveOrderAsync(100m);
        order = await _db.PurchaseOrders.Include(item => item.Lines).SingleAsync(item => item.Id == order.Id);
        var first = await _procurement.CreateDeliveryAcceptanceDraftAsync(order.Id,
            new Dictionary<long, decimal> { [order.Lines.Single().Id] = 50m }, DateTime.UtcNow.Date, DateTime.UtcNow.Date.AddDays(30), null, _requester);

        var claim = await _db.PurchaseOrderDeliveryClaims.SingleAsync();
        Assert.AreEqual(first.Id, claim.HeldDeliveryAcceptanceId);
        Assert.AreEqual(_requester.Id, claim.ClaimedById);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _procurement.CreateDeliveryAcceptanceDraftAsync(order.Id,
            new Dictionary<long, decimal> { [order.Lines.Single().Id] = 50m }, DateTime.UtcNow.Date, DateTime.UtcNow.Date.AddDays(30), null, _finance));
        Assert.AreEqual(1, await _db.DeliveryAcceptances.CountAsync());
    }

    [TestMethod]
    public async Task DeliveryAcceptanceClaimIsHeldAfterReturnAndReleasedAfterRejection()
    {
        var order = await CreateAndApproveOrderAsync(100m);
        order = await _db.PurchaseOrders.Include(item => item.Lines).SingleAsync(item => item.Id == order.Id);
        var acceptance = await CreateAndSubmitAcceptanceAsync(order, 100m, "Needs correction");
        var managerTask = await _db.DeliveryAcceptanceApprovalTasks.SingleAsync(task => task.DeliveryAcceptanceId == acceptance.Id && task.StepType == DeliveryAcceptanceApprovalStepType.ProjectManager);
        await _procurement.ActOnDeliveryAcceptanceAsync(managerTask.Id, DeliveryAcceptanceApprovalTaskStatus.Returned, "Correct note", _manager, false);
        _db.ChangeTracker.Clear();
        Assert.AreEqual(DeliveryAcceptanceStatus.Returned, (await _db.DeliveryAcceptances.FindAsync(acceptance.Id))?.Status);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _procurement.CreateDeliveryAcceptanceDraftAsync(order.Id,
            new Dictionary<long, decimal> { [order.Lines.Single().Id] = 100m }, DateTime.UtcNow.Date, DateTime.UtcNow.Date.AddDays(30), null, _finance));
        await _procurement.SubmitDeliveryAcceptanceAsync(acceptance.Id, _requester);
        var resubmittedTask = await _db.DeliveryAcceptanceApprovalTasks.SingleAsync(task => task.DeliveryAcceptanceId == acceptance.Id && task.StepType == DeliveryAcceptanceApprovalStepType.ProjectManager && task.Status == DeliveryAcceptanceApprovalTaskStatus.Pending);
        await _procurement.ActOnDeliveryAcceptanceAsync(resubmittedTask.Id, DeliveryAcceptanceApprovalTaskStatus.Rejected, "Rejected", _manager, false);
        _db.ChangeTracker.Clear();
        var claim = await _db.PurchaseOrderDeliveryClaims.SingleAsync();
        Assert.IsNotNull(claim.ReleasedAt);
        Assert.AreEqual("Rejected", claim.ReleaseReason);
        var replacement = await _procurement.CreateDeliveryAcceptanceDraftAsync(order.Id,
            new Dictionary<long, decimal> { [order.Lines.Single().Id] = 100m }, DateTime.UtcNow.Date, DateTime.UtcNow.Date.AddDays(30), null, _finance);
        Assert.AreEqual(_finance.Id, (await _db.PurchaseOrderDeliveryClaims.SingleAsync()).ClaimedById);
        Assert.AreEqual(replacement.Id, (await _db.PurchaseOrderDeliveryClaims.SingleAsync()).HeldDeliveryAcceptanceId);
    }

    [TestMethod]
    public async Task ApprovedPartialAcceptanceReleasesClaimForRemainder()
    {
        var order = await CreateAndApproveOrderAsync(200m);
        order = await _db.PurchaseOrders.Include(item => item.Lines).SingleAsync(item => item.Id == order.Id);
        var first = await CreateAndSubmitAcceptanceAsync(order, 100m, null);
        await ApproveAcceptanceAsync(first.Id);
        _db.ChangeTracker.Clear();
        var claim = await _db.PurchaseOrderDeliveryClaims.SingleAsync();
        Assert.IsNotNull(claim.ReleasedAt);
        order = await _db.PurchaseOrders.Include(item => item.Lines).SingleAsync(item => item.Id == order.Id);
        var second = await _procurement.CreateDeliveryAcceptanceDraftAsync(order.Id,
            new Dictionary<long, decimal> { [order.Lines.Single().Id] = 100m }, DateTime.UtcNow.Date, DateTime.UtcNow.Date.AddDays(30), null, _finance);
        Assert.AreEqual(_finance.Id, (await _db.PurchaseOrderDeliveryClaims.SingleAsync()).ClaimedById);
        Assert.AreEqual(second.Id, (await _db.PurchaseOrderDeliveryClaims.SingleAsync()).HeldDeliveryAcceptanceId);
    }

    [TestMethod]
    public async Task AcceptanceCannotExceedApprovedLineAndRollsBackAllEffects()
    {
        var order = await CreateAndApproveOrderAsync(100m);
        order = await _db.PurchaseOrders.Include(item => item.Lines).SingleAsync(item => item.Id == order.Id);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => CreateAndSubmitAcceptanceAsync(order, 101m, null));
        Assert.AreEqual(0, await _db.DeliveryAcceptances.CountAsync());
        Assert.AreEqual(0, await _db.Payables.CountAsync());
        Assert.AreEqual(0m, await _db.PurchaseOrderLines.Where(item => item.PurchaseOrderId == order.Id).Select(item => item.AcceptedAmount).SingleAsync());
    }

    [TestMethod]
    public async Task PayablePaymentSettlesViaLedgerWithoutDuplicatingProjectCost()
    {
        var order = await CreateAndApproveOrderAsync(300m);
        _db.ChangeTracker.Clear();
        order = await _db.PurchaseOrders.Include(item => item.Lines).SingleAsync(item => item.Id == order.Id);
        var acceptance = await CreateAndApproveAcceptanceAsync(order, 300m);
        _db.ChangeTracker.Clear();
        var payable = await _db.Payables.SingleAsync(item => item.DeliveryAcceptanceId == acceptance.Id);
        var actualCostBefore = await _db.ProjectCosts.Where(cost => cost.SourceType == ProjectCostSourceType.DeliveryAcceptance).SumAsync(cost => cost.Amount);
        var actualCountBefore = await _db.ProjectCosts.CountAsync(cost => cost.SourceType == ProjectCostSourceType.DeliveryAcceptance);
        await AddRegisteredInvoiceEvidenceAsync(order, 300m);

        var payment = await _payments.CreatePayablePaymentDraftAsync(new Dictionary<Guid, decimal> { [payable.Id] = 300m }, _requester);
        Assert.AreEqual(300m, payment.Allocations.Sum(item => item.Amount));
        await _payments.SubmitPayablePaymentAsync(payment.Id, payment.Version, _requester);
        _db.ChangeTracker.Clear();
        var managerTask = await _db.PaymentApprovalTasks.SingleAsync(item => item.PaymentId == payment.Id && item.StepType == PaymentApprovalStepType.ProjectManager);
        await _payments.ActAsync(managerTask.Id, PaymentApprovalTaskStatus.Approved, "Approved", _manager, false);
        _db.ChangeTracker.Clear();
        var financeTask = await _db.PaymentApprovalTasks.SingleAsync(item => item.PaymentId == payment.Id && item.StepType == PaymentApprovalStepType.Finance);
        await _payments.ActAsync(financeTask.Id, PaymentApprovalTaskStatus.Approved, "Approved", _finance, true);
        _db.ChangeTracker.Clear();
        await _payments.ExecuteAsync(payment.Id, _bank.Id, _payableAccount.Id, null, await SavePayableVoucherAsync(payment.Id), _executor);
        _db.ChangeTracker.Clear();

        payable = await _db.Payables.SingleAsync(item => item.Id == payable.Id);
        payment = await _db.Payments.SingleAsync(item => item.Id == payment.Id);
        Assert.AreEqual(PayableStatus.Settled, payable.Status);
        Assert.AreEqual(300m, payable.SettledAmount);
        Assert.AreEqual(PaymentBusinessStatus.Paid, payment.BusinessStatus);
        Assert.IsNotNull(payment.LedgerTransactionId);
        Assert.AreEqual(PaymentSettlementStatus.Settled, await _db.PaymentSettlements.Where(item => item.PaymentId == payment.Id).Select(item => item.Status).SingleAsync());
        Assert.AreEqual(await _db.ProjectCosts.CountAsync(cost => cost.SourceType == ProjectCostSourceType.DeliveryAcceptance), actualCountBefore);
        Assert.AreEqual(await _db.ProjectCosts.Where(cost => cost.SourceType == ProjectCostSourceType.DeliveryAcceptance).SumAsync(cost => cost.Amount), actualCostBefore);
        Assert.AreEqual(0, await _db.ProjectCosts.CountAsync(cost => cost.SourceType == ProjectCostSourceType.DirectPayment && cost.SourceId == payment.Id.ToString()));
        var dashboard = await new ProjectFinanceDashboardService(_db).GetAsync(_project.Id);
        Assert.AreEqual(300m, dashboard.ActualCost);
        Assert.AreEqual(0m, dashboard.OutstandingPayable);
        Assert.AreEqual(300m, dashboard.CashPaid);
        Assert.HasCount(1, dashboard.Payables);
        Assert.AreEqual(PayableStatus.Settled, dashboard.Payables[0].Status);
        Assert.IsFalse(dashboard.Costs.Any(cost => cost.Status == ProjectCostStatus.ConvertedToActual));
    }

    [TestMethod]
    public async Task OnePaymentCanSettleTwoPayablesFromSameSupplier()
    {
        var firstOrder = await CreateAndApproveOrderAsync(100m);
        _db.ChangeTracker.Clear();
        firstOrder = await _db.PurchaseOrders.Include(item => item.Lines).SingleAsync(item => item.Id == firstOrder.Id);
        var firstAcceptance = await CreateAndApproveAcceptanceAsync(firstOrder, 100m);
        var secondOrder = await CreateAndApproveOrderAsync(150m);
        _db.ChangeTracker.Clear();
        secondOrder = await _db.PurchaseOrders.Include(item => item.Lines).SingleAsync(item => item.Id == secondOrder.Id);
        var secondAcceptance = await CreateAndApproveAcceptanceAsync(secondOrder, 150m);
        _db.ChangeTracker.Clear();
        var firstPayable = await _db.Payables.SingleAsync(item => item.DeliveryAcceptanceId == firstAcceptance.Id);
        var secondPayable = await _db.Payables.SingleAsync(item => item.DeliveryAcceptanceId == secondAcceptance.Id);
        await AddRegisteredInvoiceEvidenceAsync(firstOrder, 100m);
        await AddRegisteredInvoiceEvidenceAsync(secondOrder, 150m);

        var payment = await _payments.CreatePayablePaymentDraftAsync(new Dictionary<Guid, decimal>
        {
            [firstPayable.Id] = 100m,
            [secondPayable.Id] = 150m
        }, _requester);
        await _payments.SubmitPayablePaymentAsync(payment.Id, payment.Version, _requester);
        _db.ChangeTracker.Clear();
        var managerTask = await _db.PaymentApprovalTasks.SingleAsync(item => item.PaymentId == payment.Id && item.StepType == PaymentApprovalStepType.ProjectManager);
        await _payments.ActAsync(managerTask.Id, PaymentApprovalTaskStatus.Approved, "Approved", _manager, false);
        _db.ChangeTracker.Clear();
        var financeTask = await _db.PaymentApprovalTasks.SingleAsync(item => item.PaymentId == payment.Id && item.StepType == PaymentApprovalStepType.Finance);
        await _payments.ActAsync(financeTask.Id, PaymentApprovalTaskStatus.Approved, "Approved", _finance, true);
        _db.ChangeTracker.Clear();
        await _payments.ExecuteAsync(payment.Id, _bank.Id, _payableAccount.Id, null, await SavePayableVoucherAsync(payment.Id), _executor);
        _db.ChangeTracker.Clear();

        Assert.AreEqual(2, await _db.Payables.CountAsync(item =>
            (item.Id == firstPayable.Id || item.Id == secondPayable.Id) && item.Status == PayableStatus.Settled));
        Assert.AreEqual(250m, await _db.PaymentSettlements.Where(item => item.PaymentId == payment.Id && item.Status == PaymentSettlementStatus.Settled).SumAsync(item => item.Amount));
        Assert.AreEqual(250m, await _db.ProjectCosts.Where(item =>
            item.SourceType == ProjectCostSourceType.DeliveryAcceptance && item.Status == ProjectCostStatus.Actual &&
            (item.SourceId == firstAcceptance.Id.ToString() || item.SourceId == secondAcceptance.Id.ToString())).SumAsync(item => item.Amount));
    }

    [TestMethod]
    public async Task PayablePaymentWithoutSupplierInvoiceCannotExecuteOrMutateLedgerOrPayable()
    {
        var order = await CreateAndApproveOrderAsync(100m);
        _db.ChangeTracker.Clear();
        order = await _db.PurchaseOrders.Include(item => item.Lines).SingleAsync(item => item.Id == order.Id);
        var acceptance = await CreateAndApproveAcceptanceAsync(order, 100m);
        _db.ChangeTracker.Clear();
        var payable = await _db.Payables.SingleAsync(item => item.DeliveryAcceptanceId == acceptance.Id);
        var payment = await _payments.CreatePayablePaymentDraftAsync(new Dictionary<Guid, decimal> { [payable.Id] = 100m }, _requester);
        await _payments.SubmitPayablePaymentAsync(payment.Id, payment.Version, _requester);
        _db.ChangeTracker.Clear();
        var managerTask = await _db.PaymentApprovalTasks.SingleAsync(item => item.PaymentId == payment.Id && item.StepType == PaymentApprovalStepType.ProjectManager);
        await _payments.ActAsync(managerTask.Id, PaymentApprovalTaskStatus.Approved, "Approved", _manager, false);
        _db.ChangeTracker.Clear();
        var financeTask = await _db.PaymentApprovalTasks.SingleAsync(item => item.PaymentId == payment.Id && item.StepType == PaymentApprovalStepType.Finance);
        await _payments.ActAsync(financeTask.Id, PaymentApprovalTaskStatus.Approved, "Approved", _finance, true);
        _db.ChangeTracker.Clear();
        var ledgerCountBefore = await _db.Transactions.CountAsync();

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            _payments.ExecuteAsync(payment.Id, _bank.Id, _payableAccount.Id, _executor));
        _db.ChangeTracker.Clear();

        Assert.AreEqual(ledgerCountBefore, await _db.Transactions.CountAsync());
        Assert.AreEqual(0m, (await _db.Payables.SingleAsync(item => item.Id == payable.Id)).SettledAmount);
        Assert.AreEqual(PayableStatus.Open, (await _db.Payables.SingleAsync(item => item.Id == payable.Id)).Status);
        var unchangedPayment = await _db.Payments.SingleAsync(item => item.Id == payment.Id);
        Assert.AreEqual(PaymentBusinessStatus.Approved, unchangedPayment.BusinessStatus);
        Assert.IsNull(unchangedPayment.LedgerTransactionId);
        Assert.AreEqual(PaymentSettlementStatus.Reserved, await _db.PaymentSettlements.Where(item => item.PaymentId == payment.Id).Select(item => item.Status).SingleAsync());
    }

    [TestMethod]
    public async Task SimulatedSupplierInvoiceCannotExecutePayment()
    {
        var order = await CreateAndApproveOrderAsync(100m);
        _db.ChangeTracker.Clear();
        order = await _db.PurchaseOrders.Include(item => item.Lines).SingleAsync(item => item.Id == order.Id);
        var acceptance = await CreateAndApproveAcceptanceAsync(order, 100m);
        _db.ChangeTracker.Clear();
        var payable = await _db.Payables.SingleAsync(item => item.DeliveryAcceptanceId == acceptance.Id);
        await AddRegisteredInvoiceEvidenceAsync(order, 100m);
        var invoice = await _db.SupplierInvoices.SingleAsync(item => item.PurchaseOrderId == order.Id);
        invoice.IsUatSimulation = true;
        await _db.SaveChangesAsync();
        var payment = await _payments.CreatePayablePaymentDraftAsync(new Dictionary<Guid, decimal> { [payable.Id] = 100m }, _requester);
        await _payments.SubmitPayablePaymentAsync(payment.Id, payment.Version, _requester);
        _db.ChangeTracker.Clear();
        var managerTask = await _db.PaymentApprovalTasks.SingleAsync(item => item.PaymentId == payment.Id && item.StepType == PaymentApprovalStepType.ProjectManager);
        await _payments.ActAsync(managerTask.Id, PaymentApprovalTaskStatus.Approved, "Approved", _manager, false);
        _db.ChangeTracker.Clear();
        var financeTask = await _db.PaymentApprovalTasks.SingleAsync(item => item.PaymentId == payment.Id && item.StepType == PaymentApprovalStepType.Finance);
        await _payments.ActAsync(financeTask.Id, PaymentApprovalTaskStatus.Approved, "Approved", _finance, true);
        _db.ChangeTracker.Clear();

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            _payments.ExecuteAsync(payment.Id, _bank.Id, _payableAccount.Id, _executor));
        _db.ChangeTracker.Clear();
        Assert.AreEqual(0, await _db.Transactions.CountAsync());
        Assert.AreEqual(0m, (await _db.Payables.SingleAsync(item => item.Id == payable.Id)).SettledAmount);
        Assert.IsNull((await _db.Payments.SingleAsync(item => item.Id == payment.Id)).LedgerTransactionId);
    }

    [TestMethod]
    public async Task AcceptedAssetCandidateLineCreatesImmutableCandidate()
    {
        var order = await _procurement.CreateOrderDraftAsync(_company.Id, _supplier.Id, null, "CNY", "Candidate test", _requester);
        await _procurement.AddOrderLineAsync(order.Id, "Network appliance", "Model X", 2m, 50m, true,
            new Dictionary<int, decimal> { [_project.CostObject!.Id] = 100m }, _requester);
        _db.ChangeTracker.Clear();
        order = await _db.PurchaseOrders.SingleAsync(item => item.Id == order.Id);
        await _procurement.SubmitOrderAsync(order.Id, order.Version, _requester);
        _db.ChangeTracker.Clear();
        var managerTask = await _db.PurchaseOrderApprovalTasks.SingleAsync(item => item.PurchaseOrderId == order.Id && item.StepType == PurchaseOrderApprovalStepType.ProjectManager);
        await _procurement.ActOnOrderAsync(managerTask.Id, PurchaseOrderApprovalTaskStatus.Approved, "Approved", _manager, false);
        _db.ChangeTracker.Clear();
        var procurementTask = await _db.PurchaseOrderApprovalTasks.SingleAsync(item => item.PurchaseOrderId == order.Id && item.StepType == PurchaseOrderApprovalStepType.Procurement);
        await _procurement.ActOnOrderAsync(procurementTask.Id, PurchaseOrderApprovalTaskStatus.Approved, "Approved", _finance, false, false, true);
        _db.ChangeTracker.Clear();
        var financeTask = await _db.PurchaseOrderApprovalTasks.SingleAsync(item => item.PurchaseOrderId == order.Id && item.StepType == PurchaseOrderApprovalStepType.Finance);
        await _procurement.ActOnOrderAsync(financeTask.Id, PurchaseOrderApprovalTaskStatus.Approved, "Approved", _finance, true);
        _db.ChangeTracker.Clear();
        order = await _db.PurchaseOrders.Include(item => item.Lines).SingleAsync(item => item.Id == order.Id);

        var acceptance = await CreateAndApproveAcceptanceAsync(order, 2m);
        _db.ChangeTracker.Clear();

        var candidate = await _db.AssetCandidates.SingleAsync();
        Assert.AreEqual(acceptance.Id, candidate.DeliveryAcceptanceId);
        Assert.AreEqual("Network appliance", candidate.Description);
        Assert.AreEqual("Model X", candidate.Specification);
        Assert.AreEqual(_company.CompanyName, candidate.BuyerCompanyName);
        Assert.AreEqual(_supplier.LegalName, candidate.SupplierName);
        Assert.AreEqual("CNY", candidate.Currency);
        Assert.AreEqual(100m, candidate.AcceptedAmount);
        Assert.AreEqual(2m, candidate.AcceptedQuantity);
        Assert.AreEqual(AssetCandidateStatus.Pending, candidate.Status);
        Assert.AreEqual(0, await _db.Assets.CountAsync());
        Assert.IsTrue(await _db.AuditEntries.AnyAsync(entry => entry.TargetType == "AssetCandidate" && entry.TargetId == candidate.Id.ToString() && entry.Action == "CreatedFromDeliveryAcceptance"));
        Assert.IsTrue(await _db.OutboxMessages.AnyAsync(message => message.Type == "AssetCandidateCreated"));
    }

    [TestMethod]
    public async Task ReservedPayableCannotBeReservedByAnotherPayment()
    {
        var order = await CreateAndApproveOrderAsync(200m);
        _db.ChangeTracker.Clear();
        order = await _db.PurchaseOrders.Include(item => item.Lines).SingleAsync(item => item.Id == order.Id);
        var acceptance = await CreateAndApproveAcceptanceAsync(order, 200m);
        _db.ChangeTracker.Clear();
        var payable = await _db.Payables.SingleAsync(item => item.DeliveryAcceptanceId == acceptance.Id);
        var first = await _payments.CreatePayablePaymentDraftAsync(new Dictionary<Guid, decimal> { [payable.Id] = 150m }, _requester);
        await _payments.SubmitPayablePaymentAsync(first.Id, first.Version, _requester);
        _db.ChangeTracker.Clear();
        var second = await _payments.CreatePayablePaymentDraftAsync(new Dictionary<Guid, decimal> { [payable.Id] = 100m }, _requester);

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _payments.SubmitPayablePaymentAsync(second.Id, second.Version, _requester));
        _db.ChangeTracker.Clear();
        Assert.AreEqual(PaymentBusinessStatus.Draft, (await _db.Payments.FindAsync(second.Id))?.BusinessStatus);
        Assert.AreEqual(PaymentSettlementStatus.Proposed, await _db.PaymentSettlements.Where(item => item.PaymentId == second.Id).Select(item => item.Status).SingleAsync());
    }

    [TestMethod]
    public async Task PayablePaymentReturnReleasesReservationForAnotherPayment()
    {
        var order = await CreateAndApproveOrderAsync(200m);
        _db.ChangeTracker.Clear();
        order = await _db.PurchaseOrders.Include(item => item.Lines).SingleAsync(item => item.Id == order.Id);
        var acceptance = await CreateAndApproveAcceptanceAsync(order, 200m);
        _db.ChangeTracker.Clear();
        var payable = await _db.Payables.SingleAsync(item => item.DeliveryAcceptanceId == acceptance.Id);
        var first = await _payments.CreatePayablePaymentDraftAsync(new Dictionary<Guid, decimal> { [payable.Id] = 200m }, _requester);
        await _payments.SubmitPayablePaymentAsync(first.Id, first.Version, _requester);
        _db.ChangeTracker.Clear();
        var task = await _db.PaymentApprovalTasks.SingleAsync(item => item.PaymentId == first.Id && item.StepType == PaymentApprovalStepType.ProjectManager);
        await _payments.ActAsync(task.Id, PaymentApprovalTaskStatus.Returned, "Return", _manager, false);
        _db.ChangeTracker.Clear();
        Assert.AreEqual(PaymentSettlementStatus.Proposed, await _db.PaymentSettlements.Where(item => item.PaymentId == first.Id).Select(item => item.Status).SingleAsync());

        var second = await _payments.CreatePayablePaymentDraftAsync(new Dictionary<Guid, decimal> { [payable.Id] = 200m }, _requester);
        await _payments.SubmitPayablePaymentAsync(second.Id, second.Version, _requester);
        Assert.AreEqual(PaymentSettlementStatus.Reserved, await _db.PaymentSettlements.Where(item => item.PaymentId == second.Id).Select(item => item.Status).SingleAsync());
    }

    private async Task<string> SavePayableVoucherAsync(Guid paymentId)
    {
        await using var receipt = new MemoryStream("%PDF-1.4 fixture payment receipt\n"u8.ToArray());
        var path = $"business-attachments/{_executor.Id}/payable-payments/{paymentId:D}/fixture-receipt.pdf";
        return await _storage.SaveFromStream(path, receipt, isVault: true);
    }

    private async Task AddRegisteredInvoiceEvidenceAsync(PurchaseOrder order, decimal amount)
    {
        // Seed the already-reviewed DB state only; OCR/file validation belongs to SupplierInvoiceService tests.
        var attachment = new Attachment
        {
            StorageArea = AttachmentStorageArea.Vault,
            StoragePath = $"business-attachments/{_finance.Id}/{Guid.NewGuid():N}.pdf",
            OriginalFileName = "supplier-invoice.pdf",
            ContentType = "application/pdf",
            Size = 100,
            Sha256 = new string('a', 64),
            UploadedById = _finance.Id,
            UploadedByDisplayName = _finance.DisplayName
        };
        _db.SupplierInvoices.Add(new SupplierInvoice
        {
            PurchaseOrderId = order.Id,
            SupplierId = order.SupplierId,
            InvoiceNumber = $"INV-{Guid.NewGuid():N}",
            IssueDate = DateTime.UtcNow.Date,
            GrossAmount = amount,
            Currency = order.Currency,
            Attachment = attachment,
            RegisteredById = _finance.Id,
            ReviewNote = "Independently reviewed supplier invoice"
        });
        _db.AttachmentLinks.Add(new AttachmentLink
        {
            Attachment = attachment,
            OwnerType = AttachmentOwnerType.PurchaseOrder,
            OwnerId = order.Id.ToString(),
            Category = AttachmentCategory.Invoice,
            CreatedById = _finance.Id,
            CreatedByDisplayName = _finance.DisplayName
        });
        await _db.SaveChangesAsync();
    }

    private async Task<DeliveryAcceptance> CreateAndSubmitAcceptanceAsync(PurchaseOrder order, decimal amount, string? note)
    {
        var acceptance = await _procurement.CreateDeliveryAcceptanceDraftAsync(order.Id,
            new Dictionary<long, decimal> { [order.Lines.Single().Id] = amount }, DateTime.UtcNow.Date, DateTime.UtcNow.Date.AddDays(30), note, _requester);
        await AttachPhotoAsync(acceptance);
        acceptance.IsCompleteReceiptDeclared = amount == order.Lines.Single().Quantity;
        await _procurement.SubmitDeliveryAcceptanceAsync(acceptance.Id, _requester);
        return acceptance;
    }

    private async Task AttachPhotoAsync(DeliveryAcceptance acceptance)
    {
        await AttachReceiptPhotoOnlyAsync(acceptance);
        await AttachDeliveryNoteAsync(acceptance);
    }

    private async Task AttachReceiptPhotoOnlyAsync(DeliveryAcceptance acceptance)
    {
        var photo = new Attachment { StoragePath = $"evidence/{Guid.NewGuid():N}.jpg", OriginalFileName = "delivery-photo.jpg",
            Sha256 = Convert.ToHexString(Guid.NewGuid().ToByteArray()), UploadedById = _requester.Id, UploadedByDisplayName = _requester.DisplayName };
        _db.AttachmentLinks.Add(new AttachmentLink { Attachment = photo, OwnerType = AttachmentOwnerType.DeliveryAcceptance,
            OwnerId = acceptance.Id.ToString(), Category = AttachmentCategory.Receipt, CreatedById = _requester.Id, CreatedByDisplayName = _requester.DisplayName });
        await _db.SaveChangesAsync();
    }

    private async Task AttachDeliveryNoteAsync(DeliveryAcceptance acceptance)
    {
        var note = new Attachment { StoragePath = $"evidence/{Guid.NewGuid():N}.pdf", OriginalFileName = "delivery-note.pdf",
            Sha256 = Convert.ToHexString(Guid.NewGuid().ToByteArray()), UploadedById = _requester.Id, UploadedByDisplayName = _requester.DisplayName };
        _db.AttachmentLinks.Add(new AttachmentLink { Attachment = note, OwnerType = AttachmentOwnerType.DeliveryAcceptance,
            OwnerId = acceptance.Id.ToString(), Category = AttachmentCategory.Delivery, CreatedById = _requester.Id, CreatedByDisplayName = _requester.DisplayName });
        await _db.SaveChangesAsync();
    }

    private async Task<DeliveryAcceptance> CreateAndApproveAcceptanceAsync(PurchaseOrder order, decimal amount)
    {
        var acceptance = await CreateAndSubmitAcceptanceAsync(order, amount, null);
        await ApproveAcceptanceAsync(acceptance.Id);
        return acceptance;
    }

    private async Task ApproveAcceptanceAsync(Guid acceptanceId)
    {
        _db.ChangeTracker.Clear();
        var managerTask = await _db.DeliveryAcceptanceApprovalTasks.SingleAsync(task => task.DeliveryAcceptanceId == acceptanceId && task.StepType == DeliveryAcceptanceApprovalStepType.ProjectManager && task.Status == DeliveryAcceptanceApprovalTaskStatus.Pending);
        await _procurement.ActOnDeliveryAcceptanceAsync(managerTask.Id, DeliveryAcceptanceApprovalTaskStatus.Approved, "Approved", _manager, false);
        _db.ChangeTracker.Clear();
        var financeTask = await _db.DeliveryAcceptanceApprovalTasks.SingleOrDefaultAsync(task => task.DeliveryAcceptanceId == acceptanceId && task.StepType == DeliveryAcceptanceApprovalStepType.Finance && task.Status == DeliveryAcceptanceApprovalTaskStatus.Pending);
        if (financeTask != null)
            await _procurement.ActOnDeliveryAcceptanceAsync(financeTask.Id, DeliveryAcceptanceApprovalTaskStatus.Approved, "Approved", _finance, true);
    }

    private async Task<PurchaseOrder> CreateAndApproveOrderAsync(decimal amount)
    {
        var order = await _procurement.CreateOrderDraftAsync(_company.Id, _supplier.Id, null, "CNY", "Procurement test", _requester);
        await _procurement.AddOrderLineAsync(
            order.Id, "Cloud appliance", null, amount, 1m, true,
            new Dictionary<int, decimal> { [_project.CostObject!.Id] = amount }, _requester);
        await SubmitAndApproveOrderAsync(order.Id);
        return await _db.PurchaseOrders.SingleAsync(item => item.Id == order.Id);
    }

    private async Task SubmitAndApproveOrderAsync(Guid orderId)
    {
        _db.ChangeTracker.Clear();
        var order = await _db.PurchaseOrders.SingleAsync(item => item.Id == orderId);
        await _procurement.SubmitOrderAsync(orderId, order.Version, _requester);
        _db.ChangeTracker.Clear();
        var managerTask = await _db.PurchaseOrderApprovalTasks.SingleAsync(item => item.PurchaseOrderId == order.Id && item.StepType == PurchaseOrderApprovalStepType.ProjectManager);
        await _procurement.ActOnOrderAsync(managerTask.Id, PurchaseOrderApprovalTaskStatus.Approved, "Approved", _manager, false);
        _db.ChangeTracker.Clear();
        var procurementTask = await _db.PurchaseOrderApprovalTasks.SingleAsync(item => item.PurchaseOrderId == order.Id && item.StepType == PurchaseOrderApprovalStepType.Procurement);
        await _procurement.ActOnOrderAsync(procurementTask.Id, PurchaseOrderApprovalTaskStatus.Approved, "Approved", _finance, false, false, true);
        _db.ChangeTracker.Clear();
        var financeTask = await _db.PurchaseOrderApprovalTasks.SingleAsync(item => item.PurchaseOrderId == order.Id && item.StepType == PurchaseOrderApprovalStepType.Finance);
        await _procurement.ActOnOrderAsync(financeTask.Id, PurchaseOrderApprovalTaskStatus.Approved, "Approved", _finance, true);
        _db.ChangeTracker.Clear();
    }

    private static User User(string id, string displayName) => new()
    {
        Id = id,
        UserName = id,
        DisplayName = displayName,
        AvatarRelativePath = Entities.User.DefaultAvatarPath
    };
}
