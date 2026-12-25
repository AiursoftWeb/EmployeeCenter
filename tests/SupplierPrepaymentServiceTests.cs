using System.Data.Common;
using Aiursoft.EmployeeCenter.Services.Approvals;
using Aiursoft.EmployeeCenter.Services.Billing;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Aiursoft.EmployeeCenter.Services.Currencies;
using Aiursoft.EmployeeCenter.Services.Auditing;
using Aiursoft.EmployeeCenter.Services.Messaging;
using Aiursoft.EmployeeCenter.Services.Payments;
using Aiursoft.EmployeeCenter.Services.ProjectFinance;
using Aiursoft.EmployeeCenter.Services.ProjectManagement;
using Aiursoft.EmployeeCenter.Services.FileStorage;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Aiursoft.EmployeeCenter.Services.Procurement;
using Aiursoft.EmployeeCenter.Sqlite;
using Microsoft.Data.Sqlite;
using System.Security.Cryptography;

namespace Aiursoft.EmployeeCenter.Tests;

[TestClass]
public class SupplierPrepaymentServiceTests
{
    private SqliteConnection _connection = null!;
    private SqliteContext _db = null!;
    private SupplierPrepaymentService _service = null!;
    private StorageService _storage = null!;
    private string _storageRoot = null!;
    private PurchaseContract _contract = null!;
    private PurchaseOrder _order = null!;
    private FinanceAccount _bank = null!, _advance = null!, _payableAccount = null!;
    private readonly User _ap = new() { Id = "advance-ap", UserName = "advance-ap", DisplayName = "AP", AvatarRelativePath = "avatar.jpg" };
    private readonly User _pm = new() { Id = "advance-pm", UserName = "advance-pm", DisplayName = "PM", AvatarRelativePath = "avatar.jpg" };
    private readonly User _finance = new() { Id = "advance-finance", UserName = "advance-finance", DisplayName = "Finance", AvatarRelativePath = "avatar.jpg" };
    private readonly User _cashier = new() { Id = "advance-cashier", UserName = "advance-cashier", DisplayName = "Cashier", AvatarRelativePath = "avatar.jpg" };

    [TestInitialize]
    public async Task Initialize()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        await _connection.OpenAsync();
        _db = new SqliteContext(new DbContextOptionsBuilder<SqliteContext>().UseSqlite(_connection).Options);
        await _db.Database.EnsureCreatedAsync();
        var company = new CompanyEntity { CompanyName = "Advance Buyer", EntityCode = "ADV-BUYER", CanOwnProjects = true };
        var customer = new Customer { Code = "ADV-CUSTOMER", LegalName = "Customer",
            CompanyEntity = new CompanyEntity { CompanyName = "Advance Customer", EntityCode = "ADV-CUSTOMER", CanBeCustomer = true, CustomerCode = "ADV-CUSTOMER" } };
        var project = new Project { Code = "ADV-PROJECT", Name = "Advance Project", Status = ProjectStatus.Active,
            Customer = customer, OwningCompanyEntity = company, Currency = "CNY", ManagerId = _pm.Id };
        var supplier = new Supplier { Code = "ADV-SUP", LegalName = "Supplier", BankName = "Bank",
            BankAccount = "123456", BankAccountName = "Supplier" };
        _contract = new PurchaseContract { ContractNo = "ADV-CONTRACT", Name = "Contract", Project = project,
            BuyerCompanyEntity = company, Supplier = supplier, Currency = "CNY", ContractAmount = 100m,
            SignedAt = DateTime.UtcNow.Date, Status = PurchaseContractStatus.Active };
        _order = new PurchaseOrder { OrderNo = "ADV-ORDER", PurchaseContract = _contract, BuyerCompanyEntity = company,
            Supplier = supplier, Currency = "CNY", TotalAmount = 100m, BusinessStatus = PurchaseOrderBusinessStatus.Approved,
            ApprovalStatus = PurchaseOrderApprovalStatus.Approved, RequestedById = _ap.Id, RequestedByDisplayName = "AP" };
        _bank = new FinanceAccount { AccountName = "Bank", CompanyEntity = company, Currency = "CNY", AccountType = FinanceAccountType.Asset };
        _advance = new FinanceAccount { AccountName = "Supplier advances", CompanyEntity = company, Currency = "CNY", AccountType = FinanceAccountType.Asset, IsSupplierAdvanceAccount = true };
        _payableAccount = new FinanceAccount { AccountName = "AP", CompanyEntity = company, Currency = "CNY", AccountType = FinanceAccountType.Liability };
        _db.AddRange(_ap, _pm, _finance, _cashier, _order, _bank, _advance, _payableAccount,
            new CurrencyDefinition { Code = "CNY", Name = "Chinese Yuan", Symbol = "¥" });
        await _db.SaveChangesAsync();
        _storageRoot = Path.Combine(Environment.CurrentDirectory, "supplier-prepayment-test-storage", Guid.NewGuid().ToString("N"));
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            { ["Storage:Path"] = _storageRoot }).Build();
        _storage = new StorageService(new FeatureFoldersProvider(new StorageRootPathProvider(configuration)),
            new FileLockProvider(new MemoryCache(new MemoryCacheOptions())), new EphemeralDataProtectionProvider());
        _service = new SupplierPrepaymentService(_db, new CurrencyService(_db), _storage, new AuditService(_db), new OutboxService(_db));
    }

    [TestCleanup]
    public async Task Cleanup()
    {
        await _db.DisposeAsync();
        await _connection.DisposeAsync();
        if (Directory.Exists(_storageRoot)) Directory.Delete(_storageRoot, recursive: true);
    }

    private async Task<SupplierPrepayment> ApprovedRequestAsync(bool invoiceRequired = false)
    {
        var milestone = await _service.CreateMilestoneAsync(_contract.Id, _order.Id, 60m, "On signing", DateTime.UtcNow.AddDays(7), invoiceRequired, _ap);
        var request = await _service.CreateRequestAsync(milestone.Id, _ap, true);
        await _service.ApproveAsync(request.Id, SupplierPrepaymentApprovalStep.ProjectManager, _pm, false);
        return await _service.ApproveAsync(request.Id, SupplierPrepaymentApprovalStep.Finance, _finance, true);
    }

    [TestMethod]
    public async Task StagedTailCannotBecomeASecondAdvance()
    {
        _contract.PaymentTiming = ContractPaymentTiming.Staged;
        await _db.SaveChangesAsync();
        var deposit = await _service.CreateMilestoneAsync(_contract.Id, _order.Id, 30m, "Signing", null,
            false, _ap, paymentTiming: ContractPaymentTiming.BeforeDelivery, invoiceRequirementConfirmed: true);
        var tail = await _service.CreateMilestoneAsync(_contract.Id, _order.Id, 70m, "Acceptance and invoice", null,
            true, _ap, paymentTiming: ContractPaymentTiming.AfterAcceptance, invoiceRequirementConfirmed: true);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _service.CreateRequestAsync(tail.Id, _ap, true));
        var request = await _service.CreateRequestAsync(deposit.Id, _ap, true);
        Assert.AreEqual(30m, request.Amount);
        Assert.AreEqual(1, await _db.SupplierPrepayments.CountAsync());
    }

    [TestMethod]
    public async Task MatchingApprovedOrderAndTermsControlRequest()
    {
        _order.Currency = "USD";
        await _db.SaveChangesAsync();
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _service.CreateMilestoneAsync(_contract.Id, _order.Id, 10m, "sign", DateTime.UtcNow, false, _ap));
        _order.Currency = "CNY";
        await _db.SaveChangesAsync();
        var milestone = await _service.CreateMilestoneAsync(_contract.Id, _order.Id, 10m, "sign", DateTime.UtcNow, true, _ap);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _service.CreateRequestAsync(milestone.Id, _ap, true));
        _db.SupplierInvoices.Add(new SupplierInvoice { PurchaseOrderId = _order.Id, SupplierId = _contract.SupplierId,
            InvoiceNumber = "SIM-1", GrossAmount = 10m, Currency = "CNY", RegisteredById = _ap.Id,
            ReviewNote = "Simulation", IssueDate = DateTime.UtcNow, IsUatSimulation = true,
            Attachment = new Attachment { StoragePath = "supplier-invoices/sim.pdf", OriginalFileName = "sim.pdf", Sha256 = new string('b', 64) } });
        await _db.SaveChangesAsync();
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _service.CreateRequestAsync(milestone.Id, _ap, true));
        _db.SupplierInvoices.Add(new SupplierInvoice { PurchaseOrderId = _order.Id, SupplierId = _contract.SupplierId,
            InvoiceNumber = "REGISTERED-1", GrossAmount = 6m, Currency = "CNY", RegisteredById = _finance.Id,
            ReviewNote = "Inspected", IssueDate = DateTime.UtcNow,
            Attachment = new Attachment { StoragePath = "supplier-invoices/registered.pdf", OriginalFileName = "registered.pdf", Sha256 = new string('a', 64),
                Links = { new AttachmentLink { OwnerType = AttachmentOwnerType.PurchaseOrder, OwnerId = _order.Id.ToString(), Category = AttachmentCategory.Invoice } } } });
        _db.SupplierInvoices.Add(new SupplierInvoice { PurchaseOrderId = _order.Id, SupplierId = _contract.SupplierId,
            InvoiceNumber = "REGISTERED-2", GrossAmount = 4m, Currency = "CNY", RegisteredById = _finance.Id,
            ReviewNote = "Inspected", IssueDate = DateTime.UtcNow,
            Attachment = new Attachment { StoragePath = "supplier-invoices/registered2.pdf", OriginalFileName = "registered2.pdf", Sha256 = new string('c', 64),
                Links = { new AttachmentLink { OwnerType = AttachmentOwnerType.PurchaseOrder, OwnerId = _order.Id.ToString(), Category = AttachmentCategory.Invoice } } } });
        await _db.SaveChangesAsync();
        var approvedInvoiceRequest = await _service.CreateRequestAsync(milestone.Id, _ap, true);
        Assert.AreEqual(SupplierPrepaymentStatus.PendingProjectApproval, approvedInvoiceRequest.Status);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _service.CreateRequestAsync(milestone.Id, _ap, true));
    }

    [TestMethod]
    public async Task InvoiceRequiredMilestonesShareCumulativeRealInvoiceCoverage()
    {
        var first = await _service.CreateMilestoneAsync(_contract.Id, _order.Id, 6m, "deposit", DateTime.UtcNow, true, _ap);
        var second = await _service.CreateMilestoneAsync(_contract.Id, _order.Id, 5m, "shipment", DateTime.UtcNow.AddDays(1), true, _ap);
        _db.SupplierInvoices.Add(new SupplierInvoice { PurchaseOrderId = _order.Id, SupplierId = _contract.SupplierId,
            InvoiceNumber = "PARTIAL-1", GrossAmount = 6m, Currency = "CNY", RegisteredById = _finance.Id,
            ReviewNote = "Synthetic registered invoice", IssueDate = DateTime.UtcNow,
            Attachment = new Attachment { StoragePath = "synthetic/part1.pdf", OriginalFileName = "part1.pdf", Sha256 = new string('d', 64),
                Links = { new AttachmentLink { OwnerType = AttachmentOwnerType.PurchaseOrder, OwnerId = _order.Id.ToString(), Category = AttachmentCategory.Invoice } } } });
        await _db.SaveChangesAsync();
        await _service.CreateRequestAsync(first.Id, _ap, true);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _service.CreateRequestAsync(second.Id, _ap, true));
        _db.SupplierInvoices.Add(new SupplierInvoice { PurchaseOrderId = _order.Id, SupplierId = _contract.SupplierId,
            InvoiceNumber = "PARTIAL-2", GrossAmount = 5m, Currency = "CNY", RegisteredById = _finance.Id,
            ReviewNote = "Synthetic registered invoice", IssueDate = DateTime.UtcNow,
            Attachment = new Attachment { StoragePath = "synthetic/part2.pdf", OriginalFileName = "part2.pdf", Sha256 = new string('e', 64),
                Links = { new AttachmentLink { OwnerType = AttachmentOwnerType.PurchaseOrder, OwnerId = _order.Id.ToString(), Category = AttachmentCategory.Invoice } } } });
        await _db.SaveChangesAsync();
        await _service.CreateRequestAsync(second.Id, _ap, true);
    }

    [TestMethod]
    public async Task SubmittedOrderCanConfigureMilestonesButCannotRequestBeforeApproval()
    {
        _contract.PaymentTiming = ContractPaymentTiming.BeforeDelivery;
        _order.BusinessStatus = PurchaseOrderBusinessStatus.FinanceReview;
        _order.ApprovalStatus = PurchaseOrderApprovalStatus.Pending;
        _order.SubmittedAt = DateTime.UtcNow;
        _order.Lines.Add(new PurchaseOrderLine { Description = "Goods", Quantity = 1, UnitPrice = 100m,
            GrossAmount = 100m, Sequence = 1 });
        await _db.SaveChangesAsync();
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _service.CreateMilestoneAsync(
            _contract.Id, _order.Id, 141m, "before delivery", DateTime.UtcNow, false, _ap,
            paymentTiming: ContractPaymentTiming.BeforeDelivery, invoiceRequirementConfirmed: true));
        _db.ChangeTracker.Clear();
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _service.CreateMilestoneAsync(
            _contract.Id, _order.Id, 100m, "Goods received", DateTime.UtcNow, false, _ap,
            paymentTiming: ContractPaymentTiming.AfterAcceptance, invoiceRequirementConfirmed: true));
        var milestone = await _service.CreateMilestoneAsync(_contract.Id, _order.Id, 100m,
            "Before delivery", DateTime.UtcNow, false, _ap, paymentTiming: ContractPaymentTiming.BeforeDelivery,
            invoiceRequirementConfirmed: true);
        Assert.AreEqual(ContractPaymentTiming.BeforeDelivery, milestone.PaymentTiming);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _service.CreateRequestAsync(milestone.Id, _ap, true));
        var returnedOrder = await _db.PurchaseOrders.SingleAsync(item => item.Id == _order.Id);
        returnedOrder.BusinessStatus = PurchaseOrderBusinessStatus.Returned;
        returnedOrder.ApprovalStatus = PurchaseOrderApprovalStatus.Returned;
        await _db.SaveChangesAsync();
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _service.CreateMilestoneAsync(
            _contract.Id, _order.Id, 1m, "Rejected", DateTime.UtcNow, false, _ap));
    }

    [TestMethod]
    public async Task BeforeDeliveryMilestoneAllowsMissingContractDueDateWithoutInventingOne()
    {
        _contract.PaymentTiming = ContractPaymentTiming.BeforeDelivery;
        await _db.SaveChangesAsync();
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _service.CreateMilestoneAsync(
            _contract.Id, _order.Id, 100m, "On signing", null, false, _ap,
            paymentTiming: ContractPaymentTiming.AfterAcceptance, invoiceRequirementConfirmed: true));
        var milestone = await _service.CreateMilestoneAsync(
            _contract.Id, _order.Id, 100m, "On signing", null, false, _ap,
            paymentTiming: ContractPaymentTiming.BeforeDelivery, invoiceRequirementConfirmed: true);
        Assert.IsNull(milestone.DueDate);
        Assert.IsTrue(milestone.InvoiceRequirementConfirmed);
        _db.ChangeTracker.Clear();
        var persisted = await _db.PurchaseContractPaymentMilestones.SingleAsync(item => item.Id == milestone.Id);
        Assert.IsNull(persisted.DueDate);
        Assert.AreEqual("On signing", persisted.Trigger);
        Assert.AreEqual(ContractPaymentTiming.BeforeDelivery, persisted.PaymentTiming);
        var request = await _service.CreateRequestAsync(milestone.Id, _ap, true);
        Assert.AreEqual(SupplierPrepaymentStatus.PendingProjectApproval, request.Status);
    }

    [TestMethod]
    public async Task CorrectDueDateToNullRecordsAuditAndOutboxWithoutChangingTerms()
    {
        var mistaken = new DateTime(2026, 10, 27, 0, 0, 0, DateTimeKind.Utc);
        var milestone = await _service.CreateMilestoneAsync(_contract.Id, _order.Id, 60m,
            "Before delivery", mistaken, false, _ap, paymentTiming: ContractPaymentTiming.BeforeDelivery,
            invoiceRequirementConfirmed: true);
        var originalVersion = milestone.Version;
        var corrected = await _service.CorrectMilestoneDueDateAsync(milestone.Id, originalVersion, null,
            "Signed contract specifies no calendar due date", _ap);
        Assert.AreEqual(originalVersion + 1, corrected.Version);
        Assert.IsNull(corrected.DueDate);
        _db.ChangeTracker.Clear();
        var persisted = await _db.PurchaseContractPaymentMilestones.SingleAsync(item => item.Id == milestone.Id);
        Assert.IsNull(persisted.DueDate);
        Assert.AreEqual(60m, persisted.Amount);
        Assert.AreEqual("Before delivery", persisted.Trigger);
        Assert.AreEqual(ContractPaymentTiming.BeforeDelivery, persisted.PaymentTiming);
        Assert.IsFalse(persisted.RequiresInvoiceBeforePayment);
        Assert.IsTrue(persisted.InvoiceRequirementConfirmed);
        var audit = await _db.AuditEntries.SingleAsync();
        Assert.AreEqual("DueDateCorrected", audit.Action);
        Assert.AreEqual(_ap.Id, audit.ActorId);
        StringAssert.Contains(audit.BeforeJson!, "2026-10-27");
        StringAssert.Contains(audit.AfterJson!, "null");
        StringAssert.Contains(audit.MetadataJson!, "Signed contract specifies no calendar due date");
        var message = await _db.OutboxMessages.SingleAsync();
        StringAssert.Contains(message.PayloadJson, "2026-10-27");
        StringAssert.Contains(message.PayloadJson, "Signed contract specifies no calendar due date");
        StringAssert.Contains(message.PayloadJson, _ap.Id);
    }

    [TestMethod]
    public async Task CorrectionRejectsRequestStaleVersionAndInvalidReason()
    {
        var milestone = await _service.CreateMilestoneAsync(_contract.Id, _order.Id, 60m,
            "deposit", DateTime.UtcNow.Date, false, _ap);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _service.CorrectMilestoneDueDateAsync(
            milestone.Id, milestone.Version, null, "  ", _ap));
        await Assert.ThrowsExactlyAsync<DbUpdateConcurrencyException>(() => _service.CorrectMilestoneDueDateAsync(
            milestone.Id, milestone.Version + 1, null, "Documented correction", _ap));
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _service.CorrectMilestoneDueDateAsync(
            milestone.Id, milestone.Version, DateTime.MinValue, "Documented correction", _ap));
        await _service.CreateRequestAsync(milestone.Id, _ap, true);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _service.CorrectMilestoneDueDateAsync(
            milestone.Id, milestone.Version, null, "Documented correction", _ap));
        Assert.AreEqual(0, await _db.AuditEntries.CountAsync());
        Assert.AreEqual(0, await _db.OutboxMessages.CountAsync());
    }

    [TestMethod]
    public async Task CorrectionToDocumentedDateRequiresActiveContractAndSubmittedOrder()
    {
        var milestone = await _service.CreateMilestoneAsync(_contract.Id, _order.Id, 60m,
            "deposit", null, false, _ap);
        var documented = new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc);
        await _service.CorrectMilestoneDueDateAsync(milestone.Id, milestone.Version, documented,
            "Signed addendum gives November first", _ap);
        Assert.AreEqual(documented, milestone.DueDate);
        _order.BusinessStatus = PurchaseOrderBusinessStatus.Returned;
        _order.ApprovalStatus = PurchaseOrderApprovalStatus.Returned;
        await _db.SaveChangesAsync();
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _service.CorrectMilestoneDueDateAsync(
            milestone.Id, milestone.Version, null, "Signed correction", _ap));
    }

    [TestMethod]
    public async Task ContractStatedDueDateIsPersisted()
    {
        var dueDate = new DateTime(2026, 10, 15, 0, 0, 0, DateTimeKind.Utc);
        var milestone = await _service.CreateMilestoneAsync(_contract.Id, _order.Id, 100m,
            "On signing", dueDate, false, _ap, paymentTiming: ContractPaymentTiming.BeforeDelivery,
            invoiceRequirementConfirmed: true);
        _db.ChangeTracker.Clear();
        Assert.AreEqual(dueDate, (await _db.PurchaseContractPaymentMilestones.SingleAsync(item => item.Id == milestone.Id)).DueDate);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _service.CreateMilestoneAsync(
            _contract.Id, _order.Id, 1m, "On signing", DateTime.MinValue, false, _ap));
    }

    [TestMethod]
    public async Task BeforeDeliveryInvoiceRequirementNeedsExplicitConfirmationWithoutDueDate()
    {
        _contract.PaymentTiming = ContractPaymentTiming.BeforeDelivery;
        await _db.SaveChangesAsync();
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _service.CreateMilestoneAsync(
            _contract.Id, _order.Id, 100m, "On signing", null, false, _ap,
            paymentTiming: ContractPaymentTiming.BeforeDelivery));
        Assert.AreEqual(0, await _db.PurchaseContractPaymentMilestones.CountAsync());
        var milestone = await _service.CreateMilestoneAsync(_contract.Id, _order.Id, 100m,
            "On signing", null, true, _ap, paymentTiming: ContractPaymentTiming.BeforeDelivery,
            invoiceRequirementConfirmed: true);
        Assert.IsTrue(milestone.RequiresInvoiceBeforePayment);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _service.CreateRequestAsync(milestone.Id, _ap, true));
    }

    [TestMethod]
    public async Task StaleMilestoneWriterCannotExceedContractOrOrderCap()
    {
        var first = await _service.CreateMilestoneAsync(_contract.Id, _order.Id, 60m, "first", DateTime.UtcNow, false, _ap);
        Assert.AreEqual(60m, first.Amount);
        var contractVersion = _contract.FinancialVersion;
        var orderVersion = _order.Version;
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _service.CreateMilestoneAsync(_contract.Id, _order.Id, 41m, "excess", DateTime.UtcNow, false, _ap));
        Assert.AreEqual(1, await _db.PurchaseContractPaymentMilestones.CountAsync());
        _db.ChangeTracker.Clear();
        var staleContract = await _db.PurchaseContracts.SingleAsync(item => item.Id == _contract.Id);
        var staleOrder = await _db.PurchaseOrders.SingleAsync(item => item.Id == _order.Id);
        _db.Entry(staleContract).Property(item => item.FinancialVersion).CurrentValue = contractVersion - 1;
        _db.Entry(staleOrder).Property(item => item.Version).CurrentValue = orderVersion - 1;
        await Assert.ThrowsExactlyAsync<DbUpdateConcurrencyException>(() => _service.CreateMilestoneAsync(_contract.Id, _order.Id, 10m, "stale", DateTime.UtcNow, false, _ap));
        Assert.AreEqual(1, await _db.PurchaseContractPaymentMilestones.CountAsync());
    }

    [TestMethod]
    public async Task RequestAndApprovalRejectSelfApprovalAndMissingFinancePermission()
    {
        var milestone = await _service.CreateMilestoneAsync(_contract.Id, _order.Id, 10m, "deposit", DateTime.UtcNow, false, _ap);
        await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => _service.CreateRequestAsync(milestone.Id, _ap, false));
        var request = await _service.CreateRequestAsync(milestone.Id, _ap, true);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _service.ApproveAsync(request.Id, SupplierPrepaymentApprovalStep.ProjectManager, _ap, false));
        await _service.ApproveAsync(request.Id, SupplierPrepaymentApprovalStep.ProjectManager, _pm, false);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _service.ApproveAsync(request.Id, SupplierPrepaymentApprovalStep.Finance, _pm, true));
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _service.ApproveAsync(request.Id, SupplierPrepaymentApprovalStep.Finance, _finance, false));
        await _service.ApproveAsync(request.Id, SupplierPrepaymentApprovalStep.Finance, _finance, true);
        Assert.AreEqual(SupplierPrepaymentStatus.Approved, request.Status);
    }

    [TestMethod]
    [DataRow(true, false)]
    [DataRow(false, false)]
    [DataRow(false, true)]
    public async Task ProjectApprovalAndBadgeRequireCurrentUnlockedAssignee(bool replaceManager, bool returnWhenRestored)
    {
        var milestone = await _service.CreateMilestoneAsync(_contract.Id, _order.Id, 60m, "Signing", null, false, _ap);
        var request = await _service.CreateRequestAsync(milestone.Id, _ap, true);
        _contract.UsesDutyWorkflow = true;
        await _db.SaveChangesAsync();
        var counts = new ApprovalCountService(_db, new ApprovalInboxService(_db));
        var access = new ApprovalAccess(false, false, false, false, false, false, false, false, false);
        Task<int> Actionable(User user) => counts.GetActionableAdvanceApprovals(user.Id, false, false).CountAsync(p => p.Id == request.Id);
        async Task<int> Badge(User user) => (await counts.GetSnapshotAsync(user.Id, access)).SupplierPrepayments;
        Assert.AreEqual(1, await Actionable(_pm));
        Assert.AreEqual(1, await Badge(_pm));

        var users = _db.Users.Where(u => u.Id == _pm.Id);
        var projects = _db.Projects.Where(p => p.Id == _contract.ProjectId);
        // Write directly so that the DbContext and actor still hold the old manager/lock data.
        if (replaceManager)
            await projects.ExecuteUpdateAsync(p => p.SetProperty(x => x.ManagerId, _finance.Id));
        else
            await users.ExecuteUpdateAsync(u => u.SetProperty(x => x.LockoutEnabled, true)
                .SetProperty(x => x.LockoutEnd, DateTimeOffset.UtcNow.AddHours(1)));
        Assert.AreEqual(0, await Actionable(_pm));
        Assert.AreEqual(0, await Badge(_pm));
        Assert.AreEqual(0, await Actionable(_finance));
        Assert.AreEqual(0, await Badge(_finance));
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _service.ApproveAsync(request.Id, SupplierPrepaymentApprovalStep.ProjectManager, _pm, false));
        await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => _service.ReturnRequestAsync(request.Id, request.Version, "Review needed", _pm));
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _service.ApproveAsync(request.Id, SupplierPrepaymentApprovalStep.ProjectManager, _finance, false));
        await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => _service.ReturnRequestAsync(request.Id, request.Version, "Review needed", _finance));
        var task = await _db.SupplierPrepaymentApprovalTasks.AsNoTracking().SingleAsync(t => t.PrepaymentId == request.Id);
        Assert.IsNull(task.Approved);
        Assert.AreEqual(_pm.Id, task.AssigneeId);
        Assert.AreEqual(SupplierPrepaymentStatus.PendingProjectApproval,
            await _db.SupplierPrepayments.Where(p => p.Id == request.Id).Select(p => p.Status).SingleAsync());

        if (replaceManager)
            await projects.ExecuteUpdateAsync(p => p.SetProperty(x => x.ManagerId, _pm.Id));
        else
            await users.ExecuteUpdateAsync(u => u.SetProperty(x => x.LockoutEnd, DateTimeOffset.UtcNow.AddHours(-1)));
        Assert.AreEqual(1, await Actionable(_pm));
        if (returnWhenRestored)
            await _service.ReturnRequestAsync(request.Id, request.Version, "Review needed", _pm);
        else
            await _service.ApproveAsync(request.Id, SupplierPrepaymentApprovalStep.ProjectManager, _pm, false);
        Assert.AreEqual(returnWhenRestored ? SupplierPrepaymentStatus.Rejected : SupplierPrepaymentStatus.PendingFinanceApproval, request.Status);
        Assert.AreEqual(0, await Badge(_pm));
    }

    [TestMethod]
    public async Task ExecutionRequiresDesignatedAccountAndCashierOwnedVoucher()
    {
        var request = await ApprovedRequestAsync();
        var expectedPath = $"business-attachments/{_cashier.Id}/supplier-prepayments/{request.Id:D}/synthetic.pdf";
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _service.ExecuteAsync(request.Id, _bank.Id, _advance.Id,
            "synthetic-bank-reference", expectedPath, _cashier, true));
        _db.Attachments.Add(new Attachment { StoragePath = expectedPath, OriginalFileName = "synthetic.pdf",
            StorageArea = AttachmentStorageArea.Vault, UploadedById = _pm.Id, Size = 10, Sha256 = new string('a', 64) });
        await _db.SaveChangesAsync();
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _service.ExecuteAsync(request.Id, _bank.Id, _advance.Id,
            "synthetic-bank-reference", expectedPath, _cashier, true));
        var attachment = await _db.Attachments.SingleAsync(item => item.StoragePath == expectedPath);
        attachment.UploadedById = _cashier.Id;
        await _db.SaveChangesAsync();
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _service.ExecuteAsync(request.Id, _bank.Id, _advance.Id,
            "synthetic-bank-reference", expectedPath, _cashier, true));
        var physicalPath = _storage.GetVaultSubfolderFilePhysicalPath(expectedPath,
            $"business-attachments/{_cashier.Id}/supplier-prepayments/{request.Id:D}");
        Directory.CreateDirectory(Path.GetDirectoryName(physicalPath)!);
        await File.WriteAllBytesAsync(physicalPath, "%PDF-registered-voucher"u8.ToArray());
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _service.ExecuteAsync(request.Id, _bank.Id, _advance.Id,
            "synthetic-bank-reference", expectedPath, _cashier, true));
        attachment.Size = new FileInfo(physicalPath).Length;
        attachment.Sha256 = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(physicalPath))).ToLowerInvariant();
        await _db.SaveChangesAsync();
        _advance.IsSupplierAdvanceAccount = false;
        await _db.SaveChangesAsync();
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _service.ExecuteAsync(request.Id, _bank.Id, _advance.Id,
            "synthetic-bank-reference", expectedPath, _cashier, true));
        Assert.AreEqual(0, await _db.Transactions.CountAsync());
        Assert.AreEqual(SupplierPrepaymentStatus.Approved, request.Status);
    }

    [TestMethod]
    public async Task DutyQueuesAutoAssignUniqueActorsPreserveBothApprovalsAndLockCashier()
    {
        var procurement = new User { Id = "duty-procurement", UserName = "duty-procurement", DisplayName = "Procurement", AvatarRelativePath = "avatar.jpg" };
        _db.Users.Add(procurement);
        foreach (var (user, permission) in new[] {
            (_ap, "CanCreatePayments"), (_ap, "CanViewPayables"), (_finance, "CanApprovePayments"),
            (_cashier, "CanExecutePayments"), (procurement, "CanManagePurchaseContracts") })
            _db.UserClaims.Add(new IdentityUserClaim<string> { UserId = user.Id,
                ClaimType = Aiursoft.EmployeeCenter.Authorization.AppPermissions.Type, ClaimValue = permission });
        _contract.UsesDutyWorkflow = true;
        _contract.CreatedById = _pm.Id;
        _contract.DutyStage = ProcurementDutyStage.AccountsPayable;
        _contract.ProcurementReviewedById = procurement.Id;
        _contract.FinanceReviewedById = _finance.Id;
        await _db.SaveChangesAsync();
        var milestones = await _service.CreateMilestoneAsync(_contract.Id, _order.Id, 60m, "Signing", null, false, _ap);
        await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => _service.CreateRequestAsync(milestones.Id, _ap, true));
        var audit = new AuditService(_db); var outbox = new OutboxService(_db); var currencies = new CurrencyService(_db);
        var procurementService = new ProcurementService(_db, new DocumentSequenceService(_db),
            new ProjectFinanceService(_db, audit, outbox, currencies), audit, outbox, currencies);
        Assert.IsTrue(await PurchaseContractAccess.DutyQueue(_db, _ap.Id).AnyAsync());
        Assert.IsFalse(await PurchaseContractAccess.DutyQueue(_db, _pm.Id).AnyAsync());
        await procurementService.ClaimContractDutyAsync(_contract.Id, _contract.Version, _ap);
        await _db.Entry(_contract).ReloadAsync();
        await Assert.ThrowsExactlyAsync<DbUpdateConcurrencyException>(() => procurementService.ClaimContractDutyAsync(_contract.Id, _contract.Version, _ap));
        var request = await _service.CreateRequestAsync(milestones.Id, _ap, true);
        Assert.AreEqual(SupplierPrepaymentStatus.PendingProjectApproval, request.Status);
        await _service.ApproveAsync(request.Id, SupplierPrepaymentApprovalStep.ProjectManager, _pm, false);
        Assert.AreEqual(SupplierPrepaymentStatus.PendingFinanceApproval, request.Status);
        Assert.AreEqual(_finance.Id, request.FinanceOwnerId);
        await _service.ApproveAsync(request.Id, SupplierPrepaymentApprovalStep.Finance, _finance, true);
        Assert.AreEqual(_cashier.Id, request.CashierOwnerId);
        await _service.ReturnRequestAsync(request.Id, request.Version, "Bank evidence needs correction", _cashier);
        Assert.AreEqual(SupplierPrepaymentStatus.Rejected, request.Status);
        await _service.ResubmitRequestAsync(request.Id, request.Version, "Evidence corrected; recheck both approvals", _ap);
        Assert.AreEqual(SupplierPrepaymentStatus.PendingProjectApproval, request.Status);
        Assert.IsNull(request.ProjectApprovedById);
        Assert.IsNull(request.FinanceApprovedById);
        Assert.AreEqual(0, await _db.SupplierPrepaymentApprovalTasks.CountAsync(t => t.PrepaymentId == request.Id && t.Approved == true));
        await _service.ApproveAsync(request.Id, SupplierPrepaymentApprovalStep.ProjectManager, _pm, false);
        Assert.AreEqual(_finance.Id, request.FinanceOwnerId);
        await _service.ApproveAsync(request.Id, SupplierPrepaymentApprovalStep.Finance, _finance, true);
        var voucher = await RegisterCashierVoucherAsync(request.Id);
        _cashier.LockoutEnabled = true;
        _cashier.LockoutEnd = DateTimeOffset.UtcNow.AddHours(1);
        await _db.SaveChangesAsync();
        await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => _service.ExecuteAsync(request.Id, _bank.Id, _advance.Id, "bank-reference", voucher, _cashier, true));
        _cashier.LockoutEnd = null;
        await _db.SaveChangesAsync();
        Assert.IsTrue(await _service.CashierQueue(_cashier.Id).AnyAsync());
        Assert.IsFalse(await _service.CashierQueue(_finance.Id).AnyAsync());
        var before = request.Version;
        Assert.AreEqual(_cashier.Id, request.CashierOwnerId);
        await Assert.ThrowsExactlyAsync<DbUpdateConcurrencyException>(() => _service.ClaimCashierAsync(request.Id, before, _cashier));
        await _db.Entry(request).ReloadAsync();
        await _service.ExecuteAsync(request.Id, _bank.Id, _advance.Id, "bank-reference", voucher, _cashier, true);
        Assert.AreEqual(SupplierPrepaymentStatus.Paid, request.Status);
        Assert.AreEqual(2, await _db.SupplierPrepaymentApprovalTasks.CountAsync(t => t.PrepaymentId == request.Id && t.Approved == true));
    }

    [TestMethod]
    public async Task CompetingContextsCannotStealClaimWithSameVersion()
    {
        _contract.UsesDutyWorkflow = true;
        _contract.CreatedById = _pm.Id;
        _contract.DutyStage = ProcurementDutyStage.AccountsPayable;
        foreach (var user in new[] { _ap, _cashier })
            foreach (var permission in new[] { "CanCreatePayments", "CanViewPayables" })
                _db.UserClaims.Add(new IdentityUserClaim<string> { UserId = user.Id, ClaimType = "Permission", ClaimValue = permission });
        await _db.SaveChangesAsync();
        await using var first = new SqliteContext(new DbContextOptionsBuilder<SqliteContext>().UseSqlite(_connection).Options);
        await using var second = new SqliteContext(new DbContextOptionsBuilder<SqliteContext>().UseSqlite(_connection).Options);
        var firstVersion = await first.PurchaseContracts.Where(c => c.Id == _contract.Id).Select(c => c.Version).SingleAsync();
        var secondVersion = await second.PurchaseContracts.Where(c => c.Id == _contract.Id).Select(c => c.Version).SingleAsync();
        static ProcurementService Service(SqliteContext db)
        {
            var audit = new AuditService(db); var outbox = new OutboxService(db); var currencies = new CurrencyService(db);
            return new ProcurementService(db, new DocumentSequenceService(db), new ProjectFinanceService(db, audit, outbox, currencies), audit, outbox, currencies);
        }
        await Service(first).ClaimContractDutyAsync(_contract.Id, firstVersion, _ap);
        await Assert.ThrowsExactlyAsync<DbUpdateConcurrencyException>(() => Service(second).ClaimContractDutyAsync(_contract.Id, secondVersion, _cashier));
        Assert.AreEqual(_ap.Id, await second.PurchaseContracts.Where(c => c.Id == _contract.Id).Select(c => c.AccountsPayableOwnerId).SingleAsync());
        Assert.IsFalse(await PurchaseContractAccess.DutyQueue(second, _cashier.Id).AnyAsync(c => c.Id == _contract.Id));
        Assert.AreEqual(1, await second.AuditEntries.CountAsync(a => a.TargetId == _contract.Id.ToString() && a.Action == "DutyClaimed"));
    }

    [TestMethod]
    public async Task DutyReviewIsIndependentAndReturnReleasesBudgetWithoutChangingLegacy()
    {
        var procurement = new User { Id = "review-procurement", UserName = "review-procurement", DisplayName = "Procurement", AvatarRelativePath = "avatar.jpg" };
        _db.Users.Add(procurement);
        foreach (var (user, permission) in new[] { (procurement, "CanManagePurchaseContracts"), (_finance, "CanApprovePayments"), (_ap, "CanCreatePayments"), (_ap, "CanViewPayables") })
            _db.UserClaims.Add(new IdentityUserClaim<string> { UserId = user.Id,
                ClaimType = Aiursoft.EmployeeCenter.Authorization.AppPermissions.Type, ClaimValue = permission });
        var contract = new PurchaseContract { ContractNo = "DUTY-REVIEW", Name = "Review", Currency = "CNY",
            ProjectId = _contract.ProjectId, SupplierId = _contract.SupplierId, BuyerCompanyEntityId = _contract.BuyerCompanyEntityId,
            ContractAmount = 100m, CreatedById = _pm.Id, UsesDutyWorkflow = true, DutyStage = ProcurementDutyStage.Procurement,
            ConfirmationSubmittedAt = DateTime.UtcNow };
        _db.PurchaseContracts.Add(contract);
        _db.ProjectBudgets.Add(new ProjectBudget { ProjectId = contract.ProjectId, Amount = 200m, Currency = "CNY", Status = ProjectBudgetStatus.Active });
        await _db.SaveChangesAsync();
        var audit = new AuditService(_db); var outbox = new OutboxService(_db); var currencies = new CurrencyService(_db);
        var budget = new ProjectFinanceService(_db, audit, outbox, currencies);
        var service = new ProcurementService(_db, new DocumentSequenceService(_db), budget, audit, outbox, currencies);
        await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => service.ConfirmContractAsync(contract.Id, contract.Version, true, "Review", procurement));
        await service.ClaimContractDutyAsync(contract.Id, contract.Version, procurement);
        await _db.Entry(contract).ReloadAsync();
        await service.ConfirmContractAsync(contract.Id, contract.Version, true, "Original checked", procurement);
        Assert.AreEqual(ProcurementDutyStage.Finance, contract.DutyStage);
        Assert.AreEqual(PurchaseContractStatus.Draft, contract.Status);
        Assert.IsNull(contract.OwnerConfirmedAt);
        Assert.AreEqual(100m, (await budget.GetContractReservationAsync(contract.Id))!.Amount);
        Assert.IsFalse(await PurchaseContractAccess.DutyQueue(_db, procurement.Id).AnyAsync(c => c.Id == contract.Id));
        Assert.AreEqual(_finance.Id, contract.ConfirmationAssigneeId);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => service.ConfirmContractAsync(contract.Id, contract.Version, false, "", _finance));
        await service.ConfirmContractAsync(contract.Id, contract.Version, false, "Correct bank evidence", _finance);
        Assert.AreEqual(ProcurementDutyStage.Returned, contract.DutyStage);
        Assert.AreEqual(BudgetCommitmentStatus.Released, (await budget.GetContractReservationAsync(contract.Id))!.Status);
        _db.UserClaims.Add(new IdentityUserClaim<string> { UserId = _pm.Id,
            ClaimType = Aiursoft.EmployeeCenter.Authorization.AppPermissions.Type, ClaimValue = "CanCreatePurchaseContracts" });
        contract.PaymentTiming = ContractPaymentTiming.BeforeDelivery;
        contract.PaymentTerms = "Pay before delivery";
        contract.PaymentPlanJson = System.Text.Json.JsonSerializer.Serialize(new[] { new ContractPaymentPlanStage(ContractPaymentTiming.BeforeDelivery, 100m, "Signing", false) });
        _db.AttachmentLinks.Add(new AttachmentLink { OwnerType = AttachmentOwnerType.PurchaseContract, OwnerId = contract.Id.ToString(),
            Category = AttachmentCategory.Contract, Attachment = new Attachment { StoragePath = "duty-test-original.pdf", OriginalFileName = "original.pdf",
                StorageArea = AttachmentStorageArea.Vault, Size = 10, Sha256 = new string('a', 64), UploadedById = _pm.Id } });
        await _db.SaveChangesAsync();
        await service.SubmitContractConfirmationAsync(contract.Id, contract.Version, _pm);
        Assert.AreEqual(ProcurementDutyStage.Procurement, contract.DutyStage);
        Assert.AreEqual(BudgetCommitmentStatus.Active, (await budget.GetContractReservationAsync(contract.Id))!.Status);
        Assert.AreEqual(procurement.Id, contract.ConfirmationAssigneeId);
        await service.ConfirmContractAsync(contract.Id, contract.Version, true, "Corrected original", procurement);
        Assert.AreEqual(_finance.Id, contract.ConfirmationAssigneeId);
        await service.ConfirmContractAsync(contract.Id, contract.Version, true, "Budget and bank verified", _finance);
        Assert.AreEqual(PurchaseContractStatus.Active, contract.Status);
        Assert.AreEqual(ProcurementDutyStage.AccountsPayable, contract.DutyStage);
        Assert.AreEqual(_finance.Id, contract.FinanceReviewedById);
        Assert.AreEqual(_ap.Id, contract.AccountsPayableOwnerId);
        Assert.AreEqual(1, await _db.ProjectBudgetCommitments.CountAsync(c => c.SourceId == contract.Id.ToString()));
        Assert.IsFalse(_contract.UsesDutyWorkflow);
        Assert.AreEqual(PurchaseContractStatus.Active, _contract.Status);
    }

    [TestMethod]
    public async Task AssignmentCandidatesDeduplicateExplicitRolesExcludeAdminLockedAndSelfWithoutWrites()
    {
        _contract.UsesDutyWorkflow = true;
        _contract.CreatedById = _pm.Id;
        _contract.Status = PurchaseContractStatus.Draft;
        _contract.DutyStage = ProcurementDutyStage.Procurement;
        var adminRole = new IdentityRole { Id = "auto-admin", Name = "Administrators", NormalizedName = "ADMINISTRATORS" };
        var dutyRole = new IdentityRole { Id = "auto-duty", Name = "Procurement", NormalizedName = "PROCUREMENT" };
        _db.Roles.AddRange(adminRole, dutyRole);
        foreach (var role in new[] { adminRole, dutyRole })
            _db.RoleClaims.Add(new IdentityRoleClaim<string> { RoleId = role.Id, ClaimType = "Permission", ClaimValue = "CanManagePurchaseContracts" });
        _db.UserRoles.Add(new IdentityUserRole<string> { UserId = _cashier.Id, RoleId = adminRole.Id });
        _db.UserClaims.Add(new IdentityUserClaim<string> { UserId = _pm.Id, ClaimType = "Permission", ClaimValue = "CanManagePurchaseContracts" });
        await _db.SaveChangesAsync();
        Assert.AreEqual(0, (await DutyAssignment.ContractActorsAsync(_db, _contract)).Count);
        _db.UserRoles.Add(new IdentityUserRole<string> { UserId = _ap.Id, RoleId = dutyRole.Id });
        _db.UserClaims.Add(new IdentityUserClaim<string> { UserId = _ap.Id, ClaimType = "Permission", ClaimValue = "CanManagePurchaseContracts" });
        await _db.SaveChangesAsync();
        CollectionAssert.AreEqual(new[] { _ap.Id }, await DutyAssignment.ContractActorsAsync(_db, _contract));
        _db.UserRoles.Add(new IdentityUserRole<string> { UserId = _cashier.Id, RoleId = dutyRole.Id });
        await _db.SaveChangesAsync();
        Assert.AreEqual(2, (await DutyAssignment.ContractActorsAsync(_db, _contract)).Count);
        _cashier.LockoutEnabled = true;
        _cashier.LockoutEnd = DateTimeOffset.UtcNow.AddHours(1);
        await _db.SaveChangesAsync();
        CollectionAssert.AreEqual(new[] { _ap.Id }, await DutyAssignment.ContractActorsAsync(_db, _contract));
        var version = _contract.Version;
        var auditCount = await _db.AuditEntries.CountAsync();
        await DutyAssignment.StatusAsync(_db, "PurchaseContract", _contract.Id.ToString(), null, await DutyAssignment.ContractActorsAsync(_db, _contract));
        Assert.IsNull(_contract.ConfirmationAssigneeId);
        Assert.AreEqual(version, _contract.Version);
        Assert.AreEqual(auditCount, await _db.AuditEntries.CountAsync());
        Assert.IsFalse(_db.ChangeTracker.HasChanges());
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(1)]
    [DataRow(2)]
    public async Task FinanceHandoffAssignsOnlyUniqueEligibleActor(int count)
    {
        var milestone = await _service.CreateMilestoneAsync(_contract.Id, _order.Id, 60m, "Signing", null, false, _ap);
        var request = await _service.CreateRequestAsync(milestone.Id, _ap, true);
        _contract.UsesDutyWorkflow = true;
        _contract.CreatedById = _pm.Id;
        foreach (var user in new[] { _finance, _cashier }.Take(count))
            _db.UserClaims.Add(new IdentityUserClaim<string> { UserId = user.Id, ClaimType = "Permission", ClaimValue = "CanApprovePayments" });
        await _db.SaveChangesAsync();
        await _service.ApproveAsync(request.Id, SupplierPrepaymentApprovalStep.ProjectManager, _pm, false);
        Assert.AreEqual(count == 1 ? _finance.Id : null, request.FinanceOwnerId);
        Assert.AreEqual(SupplierPrepaymentStatus.PendingFinanceApproval, request.Status);
        Assert.AreEqual(1, await _db.SupplierPrepaymentApprovalTasks.CountAsync(t => t.PrepaymentId == request.Id && t.Approved == true));
        Assert.AreEqual(1, await _db.AuditEntries.CountAsync(a => a.TargetId == request.Id.ToString() && a.Action == "DutyAssignmentEvaluated"));
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _service.ApproveAsync(request.Id, SupplierPrepaymentApprovalStep.ProjectManager, _pm, false));
        Assert.AreEqual(1, await _db.AuditEntries.CountAsync(a => a.TargetId == request.Id.ToString() && a.Action == "DutyAssignmentEvaluated"));
        if (count == 2)
        {
            var version = request.Version;
            await _service.ClaimFinanceAsync(request.Id, version, _finance);
            await Assert.ThrowsExactlyAsync<DbUpdateConcurrencyException>(() => _service.ClaimFinanceAsync(request.Id, version, _cashier));
        }
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(1)]
    [DataRow(2)]
    public async Task CashierHandoffAssignsOnlyUniqueIndependentActor(int count)
    {
        var alternate = new User { Id = "alternate-cashier", UserName = "alternate-cashier", DisplayName = "Alternate", AvatarRelativePath = "avatar.jpg" };
        _db.Users.Add(alternate);
        var milestone = await _service.CreateMilestoneAsync(_contract.Id, _order.Id, 60m, "Signing", null, false, _ap);
        var request = await _service.CreateRequestAsync(milestone.Id, _ap, true);
        await _service.ApproveAsync(request.Id, SupplierPrepaymentApprovalStep.ProjectManager, _pm, false);
        _contract.UsesDutyWorkflow = true;
        _contract.CreatedById = _pm.Id;
        request.FinanceOwnerId = _finance.Id;
        _db.UserClaims.Add(new IdentityUserClaim<string> { UserId = _finance.Id, ClaimType = "Permission", ClaimValue = "CanApprovePayments" });
        foreach (var user in new[] { _cashier, alternate }.Take(count).Concat(new[] { _pm, _ap, _finance }))
            _db.UserClaims.Add(new IdentityUserClaim<string> { UserId = user.Id, ClaimType = "Permission", ClaimValue = "CanExecutePayments" });
        await _db.SaveChangesAsync();
        _finance.LockoutEnabled = true;
        _finance.LockoutEnd = DateTimeOffset.UtcNow.AddHours(1);
        await _db.SaveChangesAsync();
        await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => _service.ApproveAsync(request.Id, SupplierPrepaymentApprovalStep.Finance, _finance, true));
        Assert.AreEqual(SupplierPrepaymentStatus.PendingFinanceApproval, request.Status);
        _finance.LockoutEnd = null;
        await _db.SaveChangesAsync();
        await _service.ApproveAsync(request.Id, SupplierPrepaymentApprovalStep.Finance, _finance, true);
        Assert.AreEqual(count == 1 ? _cashier.Id : null, request.CashierOwnerId);
        Assert.AreEqual(SupplierPrepaymentStatus.Approved, request.Status);
        Assert.IsNull(request.ExecutedById);
        Assert.AreEqual(2, await _db.SupplierPrepaymentApprovalTasks.CountAsync(t => t.PrepaymentId == request.Id && t.Approved == true));
        if (count == 2)
        {
            var version = request.Version;
            await _service.ClaimCashierAsync(request.Id, version, _cashier);
            await Assert.ThrowsExactlyAsync<DbUpdateConcurrencyException>(() => _service.ClaimCashierAsync(request.Id, version, alternate));
        }
    }

    private async Task<string> RegisterCashierVoucherAsync(Guid requestId)
    {
        var path = $"business-attachments/{_cashier.Id}/supplier-prepayments/{requestId:D}/synthetic.pdf";
        var physicalPath = _storage.GetVaultSubfolderFilePhysicalPath(path,
            $"business-attachments/{_cashier.Id}/supplier-prepayments/{requestId:D}");
        Directory.CreateDirectory(Path.GetDirectoryName(physicalPath)!);
        var content = "%PDF-synthetic-voucher"u8.ToArray();
        await File.WriteAllBytesAsync(physicalPath, content);
        _db.Attachments.Add(new Attachment { StoragePath = path, OriginalFileName = "synthetic.pdf",
            StorageArea = AttachmentStorageArea.Vault, UploadedById = _cashier.Id,
            Size = content.Length, Sha256 = Convert.ToHexString(SHA256.HashData(content)).ToLowerInvariant() });
        await _db.SaveChangesAsync();
        return path;
    }

    [TestMethod]
    public async Task OffsetCannotConsumeReservedCashPayableBalance()
    {
        var request = await ApprovedRequestAsync();
        var voucherPath = await RegisterCashierVoucherAsync(request.Id);
        await _service.ExecuteAsync(request.Id, _bank.Id, _advance.Id, "synthetic-ref", voucherPath, _cashier, true);
        var acceptance = new DeliveryAcceptance { AcceptanceNo = "ADV-RESERVED", PurchaseOrderId = _order.Id,
            Amount = 50m, Currency = "CNY", Status = DeliveryAcceptanceStatus.Approved, AcceptedAt = DateTime.UtcNow, DueDate = DateTime.UtcNow };
        var payable = new Payable { DeliveryAcceptance = acceptance, BuyerCompanyEntityId = _contract.BuyerCompanyEntityId,
            SupplierId = _contract.SupplierId, Currency = "CNY", OriginalAmount = 50m, DueDate = DateTime.UtcNow };
        var cash = new Payment { PaymentNo = "ADV-CASH-RESERVED", CompanyEntityId = _contract.BuyerCompanyEntityId,
            SupplierId = _contract.SupplierId, Purpose = PaymentPurpose.PayableSettlement, Amount = 40m, Currency = "CNY" };
        _db.Payables.Add(payable);
        _db.Payments.Add(cash);
        cash.Settlements.Add(new PaymentSettlement { Payable = payable, Amount = 40m, Status = PaymentSettlementStatus.Reserved });
        await _db.SaveChangesAsync();
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _service.ProposeOffsetAsync(request.Id, payable.Id, 11m, _ap, true));
        var offset = await _service.ProposeOffsetAsync(request.Id, payable.Id, 10m, _ap, true);
        await _service.ConfirmOffsetAsync(offset.Id, _advance.Id, _payableAccount.Id, _finance, true);
        Assert.AreEqual(10m, payable.SettledAmount);
        Assert.AreEqual(40m, await _db.PaymentSettlements.Where(item => item.PayableId == payable.Id && item.Status == PaymentSettlementStatus.Reserved).SumAsync(item => item.Amount));
    }

    [TestMethod]
    [DataRow(true, 40)]
    [DataRow(false, 40)]
    [DataRow(true, 50)]
    [DataRow(false, 50)]
    public async Task AdvancesAndPayableCashShareOrderLimitInEitherExecutionOrder(bool advanceFirst, int ordinaryAmount)
    {
        var request = await ApprovedRequestAsync();
        var voucher = await RegisterCashierVoucherAsync(request.Id);
        var (payment, payable) = await ApprovedOrdinaryPaymentAsync(ordinaryAmount, ordinaryAmount);
        var ordinaryVoucher = await StoreOrdinaryVoucherAsync(payment.Id);
        Task Advance() => _service.ExecuteAsync(request.Id, _bank.Id, _advance.Id, "synthetic-ref", voucher, _cashier, true);
        Task Ordinary() => OrdinaryService(_db).ExecuteAsync(payment.Id, _bank.Id, _payableAccount.Id, null, ordinaryVoucher, _cashier);
        await (advanceFirst ? Advance() : Ordinary());
        var auditCount = await _db.AuditEntries.CountAsync();
        var outboxCount = await _db.OutboxMessages.CountAsync();
        Func<Task> second = advanceFirst ? Ordinary : Advance;
        if (ordinaryAmount == 40)
            await second();
        else
        {
            var error = await Assert.ThrowsExactlyAsync<InvalidOperationException>(second);
            Assert.AreEqual("Payment would exceed the purchase order cash limit.", error.Message);
            Assert.AreEqual(auditCount, await _db.AuditEntries.CountAsync());
            Assert.AreEqual(outboxCount, await _db.OutboxMessages.CountAsync());
        }
        await AssertCashOutcomeAsync(_db, request.Id, payment.Id, payable.Id, ordinaryAmount,
            advanceFirst || ordinaryAmount == 40, !advanceFirst || ordinaryAmount == 40);
    }

    [TestMethod]
    public async Task CompetingAdvanceAndOrdinaryCashWritersCannotBothCommit()
    {
        var request = await ApprovedRequestAsync();
        var voucher = await RegisterCashierVoucherAsync(request.Id);
        var (payment, payable) = await ApprovedOrdinaryPaymentAsync(50m, 50m);
        var ordinaryVoucher = await StoreOrdinaryVoucherAsync(payment.Id);
        var databasePath = Path.Combine(_storageRoot, "cash-race.sqlite");
        var connectionString = new SqliteConnectionStringBuilder { DataSource = databasePath, Pooling = false, DefaultTimeout = 15 }.ToString();
        await using (var target = new SqliteConnection(connectionString))
        {
            await target.OpenAsync();
            _connection.BackupDatabase(target);
        }
        var orderLock = new PauseAfterOrderLock();
        var competingTransaction = new ObserveTransactionStart();
        await using var first = new SqliteContext(new DbContextOptionsBuilder<SqliteContext>()
            .UseSqlite(connectionString).AddInterceptors(orderLock).Options);
        await using var second = new SqliteContext(new DbContextOptionsBuilder<SqliteContext>()
            .UseSqlite(connectionString).AddInterceptors(competingTransaction).Options);
        var advances = new SupplierPrepaymentService(first, new CurrencyService(first), _storage, new AuditService(first), new OutboxService(first));
        var advance = Task.Run(() => advances.ExecuteAsync(request.Id, _bank.Id, _advance.Id, "synthetic-ref", voucher, _cashier, true));
        try
        {
            await orderLock.Held.Task.WaitAsync(TimeSpan.FromSeconds(15));
            var ordinary = Task.Run(() => OrdinaryService(second).ExecuteAsync(payment.Id, _bank.Id, _payableAccount.Id, null, ordinaryVoucher, _cashier));
            await competingTransaction.Started.Task.WaitAsync(TimeSpan.FromSeconds(15));
            orderLock.Release.TrySetResult();
            await advance;
            var error = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => ordinary);
            Assert.AreEqual("Payment would exceed the purchase order cash limit.", error.Message);
            await AssertCashOutcomeAsync(second, request.Id, payment.Id, payable.Id, 50m, advancePaid: true, ordinaryPaid: false);
        }
        finally
        {
            orderLock.Release.TrySetResult();
            await advance;
        }
    }

    [TestMethod]
    public async Task ConfirmedOffsetThenOrdinaryPaymentSettlesRemainingPayableWithoutNewProjectCost()
    {
        var request = await ApprovedRequestAsync();
        var voucher = await RegisterCashierVoucherAsync(request.Id);
        await _service.ExecuteAsync(request.Id, _bank.Id, _advance.Id, "synthetic-ref", voucher, _cashier, true);
        var (payment, payable) = await ApprovedOrdinaryPaymentAsync(40m, 60m, reserve: false);
        var ordinaryVoucher = await StoreOrdinaryVoucherAsync(payment.Id);
        var offset = await _service.ProposeOffsetAsync(request.Id, payable.Id, 20m, _ap, true);
        await _service.ConfirmOffsetAsync(offset.Id, _advance.Id, _payableAccount.Id, _finance, true);
        payment.Settlements.Single().Status = PaymentSettlementStatus.Reserved;
        var costCount = await _db.ProjectCosts.CountAsync();
        var ordinary = OrdinaryService(_db);
        _contract.RequiresOwnerConfirmation = true;
        await _db.SaveChangesAsync();
        var error = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => ordinary.ExecuteAsync(payment.Id, _bank.Id, _payableAccount.Id, null, ordinaryVoucher, _cashier));
        Assert.AreEqual("Confirm the available supplier advance offsets for this order before executing ordinary payable cash payment.", error.Message);
        Assert.IsNull(payment.LedgerTransactionId);
        // Explicit grandfathering preserves partial-settlement behavior on historical orders.
        _contract.RequiresOwnerConfirmation = false;
        await _db.SaveChangesAsync();
        await ordinary.ExecuteAsync(payment.Id, _bank.Id, _payableAccount.Id, null, ordinaryVoucher, _cashier);
        Assert.AreEqual(60m, payable.SettledAmount);
        Assert.AreEqual(PayableStatus.Settled, payable.Status);
        Assert.AreEqual(20m, request.OffsetAmount);
        Assert.AreEqual(PaymentSettlementStatus.Settled, await _db.PaymentSettlements.Where(item => item.PaymentId == payment.Id).Select(item => item.Status).SingleAsync());
        Assert.AreEqual(costCount, await _db.ProjectCosts.CountAsync());
        Assert.AreEqual(3, await _db.Transactions.CountAsync());
    }

    private async Task<(Payment, Payable)> ApprovedOrdinaryPaymentAsync(decimal amount, decimal payableAmount, bool reserve = true)
    {
        var acceptance = new DeliveryAcceptance { AcceptanceNo = "ADV-CASH-ACCEPTED", PurchaseOrderId = _order.Id,
            Amount = payableAmount, Currency = "CNY", Status = DeliveryAcceptanceStatus.Approved, AcceptedAt = DateTime.UtcNow, DueDate = DateTime.UtcNow };
        var payable = new Payable { DeliveryAcceptance = acceptance, BuyerCompanyEntityId = _contract.BuyerCompanyEntityId,
            SupplierId = _contract.SupplierId, Currency = "CNY", OriginalAmount = payableAmount, DueDate = DateTime.UtcNow };
        var payment = new Payment { PaymentNo = "ADV-ORDINARY-CASH", Purpose = PaymentPurpose.PayableSettlement,
            CompanyEntityId = _contract.BuyerCompanyEntityId, SupplierId = _contract.SupplierId,
            Currency = "CNY", Amount = amount, RequestedById = _ap.Id,
            RecipientBankNameSnapshot = "Bank", RecipientAccountNameSnapshot = "Supplier", RecipientBankAccountSnapshot = "123456",
            BusinessStatus = PaymentBusinessStatus.Approved, ApprovalStatus = PaymentApprovalStatus.Approved,
            ExecutionStatus = PaymentExecutionStatus.Pending,
            Settlements = { new PaymentSettlement { Payable = payable, Amount = amount,
                Status = reserve ? PaymentSettlementStatus.Reserved : PaymentSettlementStatus.Proposed } } };
        _db.Payments.Add(payment);
        _db.SupplierInvoices.Add(new SupplierInvoice { PurchaseOrderId = _order.Id, SupplierId = _contract.SupplierId,
            InvoiceNumber = "ORDINARY-CASH-EVIDENCE", GrossAmount = 100m, Currency = "CNY", RegisteredById = _finance.Id,
            ReviewNote = "Synthetic registered invoice", IssueDate = DateTime.UtcNow,
            Attachment = new Attachment { StoragePath = "synthetic/ordinary-cash.pdf", OriginalFileName = "ordinary-cash.pdf", Sha256 = new string('7', 64),
                Links = { new AttachmentLink { OwnerType = AttachmentOwnerType.PurchaseOrder, OwnerId = _order.Id.ToString(), Category = AttachmentCategory.Invoice } } } });
        await _db.SaveChangesAsync();
        return (payment, payable);
    }

    private async Task<string> StoreOrdinaryVoucherAsync(Guid id)
    {
        await using var receipt = new MemoryStream("%PDF-1.4 fixture payment receipt\n"u8.ToArray());
        return await _storage.SaveFromStream($"business-attachments/{_cashier.Id}/payable-payments/{id:D}/receipt.pdf", receipt, isVault: true);
    }

    private PaymentService OrdinaryService(EmployeeCenterDbContext db)
    {
        var audit = new AuditService(db);
        var outbox = new OutboxService(db);
        var currencies = new CurrencyService(db);
        return new PaymentService(db, new DocumentSequenceService(db),
            new ProjectFinanceService(db, audit, outbox, currencies), audit, outbox, currencies,
            new SupplierInvoiceService(db, _storage, audit), new PayablePaymentVoucherService(db, _storage));
    }

    private static async Task AssertCashOutcomeAsync(EmployeeCenterDbContext db, Guid advanceId, Guid paymentId, Guid payableId,
        decimal ordinaryAmount, bool advancePaid, bool ordinaryPaid)
    {
        var request = await db.SupplierPrepayments.AsNoTracking().SingleAsync(p => p.Id == advanceId);
        var payment = await db.Payments.AsNoTracking().SingleAsync(p => p.Id == paymentId);
        var settlement = await db.PaymentSettlements.AsNoTracking().SingleAsync(s => s.PaymentId == paymentId);
        var payable = await db.Payables.AsNoTracking().SingleAsync(p => p.Id == payableId);
        Assert.AreEqual(advancePaid ? SupplierPrepaymentStatus.Paid : SupplierPrepaymentStatus.Approved, request.Status);
        Assert.AreEqual(advancePaid, request.LedgerTransactionId.HasValue);
        Assert.AreEqual(ordinaryPaid ? PaymentExecutionStatus.Paid : PaymentExecutionStatus.Pending, payment.ExecutionStatus);
        Assert.AreEqual(ordinaryPaid, payment.LedgerTransactionId.HasValue);
        Assert.AreEqual(ordinaryPaid ? PaymentSettlementStatus.Settled : PaymentSettlementStatus.Reserved, settlement.Status);
        Assert.AreEqual(ordinaryPaid ? ordinaryAmount : 0m, payable.SettledAmount);
        var cash = await db.Transactions.Select(t => t.Amount).ToListAsync();
        Assert.AreEqual((advancePaid ? 1 : 0) + (ordinaryPaid ? 1 : 0), cash.Count);
        Assert.AreEqual((advancePaid ? 60m : 0m) + (ordinaryPaid ? ordinaryAmount : 0m), cash.Sum());
    }

    private sealed class PauseAfterOrderLock : DbCommandInterceptor
    {
        internal readonly TaskCompletionSource Held = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override async ValueTask<int> NonQueryExecutedAsync(DbCommand command, CommandExecutedEventData eventData,
            int result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.StartsWith("UPDATE \"PurchaseOrders\"", StringComparison.Ordinal))
            {
                Held.TrySetResult();
                await Release.Task.WaitAsync(TimeSpan.FromSeconds(15), cancellationToken);
            }
            return result;
        }
    }

    private sealed class ObserveTransactionStart : DbTransactionInterceptor
    {
        internal readonly TaskCompletionSource Started = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override ValueTask<InterceptionResult<DbTransaction>> TransactionStartingAsync(DbConnection connection,
            TransactionStartingEventData eventData, InterceptionResult<DbTransaction> result, CancellationToken cancellationToken = default)
        {
            Started.TrySetResult();
            return ValueTask.FromResult(result);
        }
    }

    [TestMethod]
    public async Task DedicatedAdvanceAccountIsUniquePerCompanyAndCurrency()
    {
        Assert.IsFalse(_bank.IsSupplierAdvanceAccount);
        Assert.IsTrue(_advance.IsSupplierAdvanceAccount);
        _bank.IsSupplierAdvanceAccount = true;
        await Assert.ThrowsExactlyAsync<DbUpdateException>(() => _db.SaveChangesAsync());
    }

    [TestMethod]
    public void ProviderMigrationSnapshotsMatchCurrentModel()
    {
        Assert.IsFalse(_db.Database.HasPendingModelChanges());
        using var mysql = new Aiursoft.EmployeeCenter.MySql.MySqlContext(new DbContextOptionsBuilder<Aiursoft.EmployeeCenter.MySql.MySqlContext>()
            .UseMySql("Server=localhost;Database=prepayment_model_only;User=root;", new MySqlServerVersion(new Version(8, 0, 0))).Options);
        Assert.IsFalse(mysql.Database.HasPendingModelChanges());
    }

    [TestMethod]
    public async Task ExecutionAndPartialOffsetPreserveCostAndAvoidSecondCashMovement()
    {
        var request = await ApprovedRequestAsync();
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _service.ExecuteAsync(request.Id, _bank.Id, _advance.Id, "bank-ref", "arbitrary.pdf", _cashier, true));
        var voucherPath = await RegisterCashierVoucherAsync(request.Id);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _service.ExecuteAsync(request.Id, _bank.Id, _bank.Id, "bank-ref", voucherPath, _cashier, true));
        await _service.ExecuteAsync(request.Id, _bank.Id, _advance.Id, "bank-ref", voucherPath, _cashier, true);
        Assert.AreEqual(1, await _db.Transactions.CountAsync());
        Assert.AreEqual(0, await _db.ProjectCosts.CountAsync());
        var acceptance = new DeliveryAcceptance { AcceptanceNo = "ADV-ACCEPT", PurchaseOrderId = _order.Id,
            Amount = 50m, Currency = "CNY", Status = DeliveryAcceptanceStatus.Approved, AcceptedAt = DateTime.UtcNow, DueDate = DateTime.UtcNow };
        var payable = new Payable { DeliveryAcceptance = acceptance, BuyerCompanyEntityId = _contract.BuyerCompanyEntityId,
            SupplierId = _contract.SupplierId, Currency = "CNY", OriginalAmount = 50m, DueDate = DateTime.UtcNow };
        _db.Payables.Add(payable);
        await _db.SaveChangesAsync();
        var offset = await _service.ProposeOffsetAsync(request.Id, payable.Id, 20m, _ap, true);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _service.ProposeOffsetAsync(request.Id, payable.Id, 31m, _ap, true));
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _service.ProposeOffsetAsync(request.Id, payable.Id, 50m, _ap, true));
        Assert.AreEqual(1, await _db.SupplierAdvanceOffsets.CountAsync());
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _service.ConfirmOffsetAsync(offset.Id, _advance.Id, _payableAccount.Id, _ap, true));
        await _service.ConfirmOffsetAsync(offset.Id, _advance.Id, _payableAccount.Id, _finance, true);
        Assert.AreEqual(2, await _db.Transactions.CountAsync());
        Assert.AreEqual(0, await _db.ProjectCosts.CountAsync());
        Assert.AreEqual(20m, payable.SettledAmount);
        Assert.AreEqual(20m, request.OffsetAmount);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _service.ConfirmOffsetAsync(offset.Id, _advance.Id, _payableAccount.Id, _finance, true));
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _service.ProposeOffsetAsync(request.Id, payable.Id, 31m, _ap, true));
        var second = await _service.ProposeOffsetAsync(request.Id, payable.Id, 30m, _ap, true);
        await _service.ConfirmOffsetAsync(second.Id, _advance.Id, _payableAccount.Id, _finance, true);
        Assert.AreEqual(PayableStatus.Settled, payable.Status);
        Assert.AreEqual(3, await _db.Transactions.CountAsync());
    }
}
