using Aiursoft.EmployeeCenter.Services.Auditing;
using Aiursoft.EmployeeCenter.Services.Messaging;
using Aiursoft.EmployeeCenter.Services.ProjectManagement;
using Aiursoft.EmployeeCenter.Services.Receipts;
using Aiursoft.EmployeeCenter.InMemory;
using Aiursoft.EmployeeCenter.Sqlite;
using Microsoft.Data.Sqlite;

namespace Aiursoft.EmployeeCenter.Tests;

[TestClass]
public class ReceiptServiceTests
{
    private SqliteConnection _connection = null!;
    private string _connectionString = null!;
    private SqliteContext _db = null!;
    private ReceiptService _service = null!;
    private User _finance = null!;
    private CompanyEntity _company = null!;
    private Customer _customer = null!;
    private FinanceAccount _bank = null!;
    private FinanceAccount _income = null!;
    private Project _project = null!;

    [TestInitialize]
    public async Task Initialize()
    {
        _connectionString = $"Data Source=receipt-service-{Guid.NewGuid():N};Mode=Memory;Cache=Shared;Default Timeout=5";
        _connection = new SqliteConnection(_connectionString);
        await _connection.OpenAsync();
        _db = new SqliteContext(new DbContextOptionsBuilder<SqliteContext>().UseSqlite(_connectionString).Options);
        await _db.Database.EnsureCreatedAsync();
        _finance = new User { Id = "receipt-finance", UserName = "receipt-finance", DisplayName = "Receipt Finance", AvatarRelativePath = User.DefaultAvatarPath };
        _company = new CompanyEntity { CompanyName = "Receipt Company", EntityCode = "RECEIPT-COMPANY", CreateLedger = true, CanOwnProjects = true };
        _customer = new Customer { Code = "RECEIPT-CUSTOMER", LegalName = "Receipt Customer", CompanyEntity = new CompanyEntity { CompanyName = "Test Customer Company", EntityCode = $"TEST-CUSTOMER-{Guid.NewGuid():N}", CustomerCode = $"TEST-CUSTOMER-{Guid.NewGuid():N}", CanBeCustomer = true, IsActive = true } };
        _bank = new FinanceAccount { AccountName = "Bank", AccountType = FinanceAccountType.Asset, CompanyEntity = _company, Currency = "CNY" };
        _income = new FinanceAccount { AccountName = "Sales Income", AccountType = FinanceAccountType.Income, CompanyEntity = _company, Currency = "CNY" };
        _project = new Project { Code = "PRJ-RECEIPT", Name = "Receipt Project", Type = ProjectType.SoftwareDevelopment, Status = ProjectStatus.Active, Customer = _customer, OwningCompanyEntity = _company, ManagerId = _finance.Id };
        _db.AddRange(_finance, _bank, _income, _project,
            new CurrencyDefinition { Code = "CNY", Name = "Chinese Yuan", Symbol = "¥", DecimalPlaces = 2 });
        await _db.SaveChangesAsync();
        _service = new ReceiptService(_db, new DocumentSequenceService(_db), new AuditService(_db), new OutboxService(_db), new Aiursoft.EmployeeCenter.Services.Currencies.CurrencyService(_db));
    }

    [TestCleanup]
    public async Task Cleanup() { await _db.DisposeAsync(); await _connection.DisposeAsync(); }

    [TestMethod]
    public async Task ReceiptRejectsOverPrecisionWhenClientValidationIsBypassed()
    {
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            _service.CreateDraftAsync(_company.Id, _customer.Id, _bank.Id, 1.234m, "CNY", DateTime.UtcNow, null, null, null, _finance));
        Assert.AreEqual(0, await _db.Receipts.CountAsync());
    }

    [TestMethod]
    public async Task MultipleReceiptsCanSettleOneReceivable()
    {
        var receivable = await CreateReceivableAsync(1000m);
        var first = await CreateConfirmedReceiptAsync(400m);
        var second = await CreateConfirmedReceiptAsync(600m);

        await _service.AllocateAsync(first.Id, receivable.Id, 400m, _finance);
        _db.ChangeTracker.Clear();
        await _service.AllocateAsync(second.Id, receivable.Id, 600m, _finance);
        _db.ChangeTracker.Clear();

        var settled = await _db.Receivables.FindAsync(receivable.Id);
        Assert.AreEqual(1000m, settled?.SettledAmount);
        Assert.AreEqual(ReceivableStatus.Settled, settled?.Status);
    }

    [TestMethod]
    public async Task OneReceiptCanSettleMultipleReceivablesAndCancellationReleasesBalance()
    {
        var firstReceivable = await CreateReceivableAsync(300m, "INV-R-1");
        var secondReceivable = await CreateReceivableAsync(200m, "INV-R-2");
        var receipt = await CreateConfirmedReceiptAsync(500m);
        await _service.AllocateAsync(receipt.Id, firstReceivable.Id, 300m, _finance);
        _db.ChangeTracker.Clear();
        await _service.AllocateAsync(receipt.Id, secondReceivable.Id, 200m, _finance);
        _db.ChangeTracker.Clear();
        var allocation = await _db.ReceiptAllocations.SingleAsync(item => item.ReceivableId == secondReceivable.Id);

        await _service.CancelAllocationAsync(receipt.Id, allocation.Id, _finance);
        _db.ChangeTracker.Clear();

        var reopened = await _db.Receivables.FindAsync(secondReceivable.Id);
        Assert.AreEqual(0m, reopened?.SettledAmount);
        Assert.AreEqual(ReceivableStatus.Open, reopened?.Status);
        Assert.IsTrue(await _db.OutboxMessages.AnyAsync(message => message.Type == "ReceiptAllocationCancelled"));

        await _service.AllocateAsync(receipt.Id, secondReceivable.Id, 200m, _finance);
        _db.ChangeTracker.Clear();
        var reactivated = await _db.ReceiptAllocations.SingleAsync(item =>
            item.ReceiptId == receipt.Id && item.ReceivableId == secondReceivable.Id);
        Assert.AreEqual(ReceiptAllocationStatus.Active, reactivated.Status);
        Assert.AreEqual(200m, reactivated.Amount);
    }

    [TestMethod]
    public async Task AllocationCannotCrossCompanyEntities()
    {
        var otherCompany = new CompanyEntity { CompanyName = "Other Receipt Company", EntityCode = "OTHER-RECEIPT", CanOwnProjects = true };
        var otherCustomer = new Customer { Code = "OTHER-CUSTOMER", LegalName = "Other Customer", CompanyEntity = new CompanyEntity { CompanyName = "Test Customer Company", EntityCode = $"TEST-CUSTOMER-{Guid.NewGuid():N}", CustomerCode = $"TEST-CUSTOMER-{Guid.NewGuid():N}", CanBeCustomer = true, IsActive = true } };
        var otherProject = new Project { Code = "PRJ-OTHER-RECEIPT", Name = "Other Project", Type = ProjectType.Internal, Status = ProjectStatus.Active, Customer = otherCustomer, OwningCompanyEntity = otherCompany, ManagerId = _finance.Id };
        _db.AddRange(otherCompany, otherProject);
        await _db.SaveChangesAsync();
        var receivable = await CreateReceivableAsync(100m);
        var invoice = await _db.SalesInvoices.Include(item => item.Receivable).SingleAsync(item => item.Receivable!.Id == receivable.Id);
        invoice.SellerCompanyEntityId = otherCompany.Id;
        await _db.SaveChangesAsync();
        var receipt = await CreateConfirmedReceiptAsync(100m);

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            _service.AllocateAsync(receipt.Id, receivable.Id, 100m, _finance));
    }

    [TestMethod]
    public async Task AllocationCannotBeCancelledThroughAnotherReceipt()
    {
        var receivable = await CreateReceivableAsync(100m);
        var first = await CreateConfirmedReceiptAsync(100m);
        var second = await CreateConfirmedReceiptAsync(100m);
        await _service.AllocateAsync(first.Id, receivable.Id, 100m, _finance);
        _db.ChangeTracker.Clear();
        var allocation = await _db.ReceiptAllocations.SingleAsync();

        await Assert.ThrowsExactlyAsync<KeyNotFoundException>(() =>
            _service.CancelAllocationAsync(second.Id, allocation.Id, _finance));
    }

    [TestMethod]
    public async Task UnidentifiedReceiptLocksToFirstAllocatedCustomer()
    {
        var receivable = await CreateReceivableAsync(100m);
        var receipt = await _service.CreateDraftAsync(_company.Id, null, _bank.Id, 100m, "CNY", DateTime.UtcNow, null, null, null, _finance);
        await _service.ConfirmAsync(receipt.Id, receipt.Version, _finance);
        _db.ChangeTracker.Clear();

        await _service.AllocateAsync(receipt.Id, receivable.Id, 50m, _finance);
        _db.ChangeTracker.Clear();

        Assert.AreEqual(_customer.Id, (await _db.Receipts.FindAsync(receipt.Id))?.CustomerId);
    }

    [TestMethod]
    public async Task AllocationCannotExceedEitherBalance()
    {
        var receivable = await CreateReceivableAsync(100m);
        var receipt = await CreateConfirmedReceiptAsync(80m);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            _service.AllocateAsync(receipt.Id, receivable.Id, 90m, _finance));
    }

    [TestMethod]
    public async Task LinkedLedgerTransactionIsUniqueAndValidated()
    {
        var transaction = new Transaction { Description = "Customer payment", SourceAccountId = _income.Id, DestinationAccountId = _bank.Id, Amount = 100m, ExchangeRate = 1m, TransactionTime = DateTime.UtcNow };
        _db.Transactions.Add(transaction);
        await _db.SaveChangesAsync();
        var first = await _service.CreateDraftAsync(_company.Id, _customer.Id, _bank.Id, 100m, "CNY", DateTime.UtcNow, "BANK-1", null, transaction.Id, _finance);
        await _service.ConfirmAsync(first.Id, first.Version, _finance);

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            _service.CreateDraftAsync(_company.Id, _customer.Id, _bank.Id, 100m, "CNY", DateTime.UtcNow, "BANK-2", null, transaction.Id, _finance));
    }

    [TestMethod]
    public async Task DraftReceiptCanCreateAndLinkLedgerTransaction()
    {
        var receivedAt = DateTime.UtcNow.Date.AddDays(-1);
        var receipt = await _service.CreateDraftAsync(
            _company.Id, _customer.Id, _bank.Id, 6000m, "CNY", receivedAt, "DRAFT-POST", "Draft posting", null, _finance);

        var transaction = await _service.CreateAndLinkLedgerTransactionAsync(receipt.Id, _income.Id, _finance);
        _db.ChangeTracker.Clear();

        var linked = await _db.Receipts.SingleAsync(item => item.Id == receipt.Id);
        Assert.AreEqual(transaction.Id, linked.LedgerTransactionId);
        Assert.IsTrue(transaction.Id > 0);
        Assert.AreEqual(_income.Id, transaction.SourceAccountId);
        Assert.AreEqual(_bank.Id, transaction.DestinationAccountId);
        Assert.AreEqual(6000m, transaction.Amount);
        Assert.AreEqual(1m, transaction.ExchangeRate);
        Assert.AreEqual(receivedAt, transaction.TransactionTime);
    }

    [TestMethod]
    public async Task ConfirmedFullyAllocatedReceiptCanLatePostWithoutChangingAllocationOrReceivable()
    {
        var receivable = await CreateReceivableAsync(6000m, "INV-LATE-POST");
        var receipt = await CreateConfirmedReceiptAsync(6000m);
        await _service.AllocateAsync(receipt.Id, receivable.Id, 6000m, _finance);
        _db.ChangeTracker.Clear();
        var allocationBefore = await _db.ReceiptAllocations.AsNoTracking().SingleAsync(item => item.ReceiptId == receipt.Id);
        var receivableBefore = await _db.Receivables.AsNoTracking().SingleAsync(item => item.Id == receivable.Id);

        var transaction = await _service.CreateAndLinkLedgerTransactionAsync(receipt.Id, _income.Id, _finance);
        _db.ChangeTracker.Clear();

        var allocationAfter = await _db.ReceiptAllocations.AsNoTracking().SingleAsync(item => item.ReceiptId == receipt.Id);
        var receivableAfter = await _db.Receivables.AsNoTracking().SingleAsync(item => item.Id == receivable.Id);
        Assert.AreEqual(allocationBefore.Id, allocationAfter.Id);
        Assert.AreEqual(allocationBefore.Amount, allocationAfter.Amount);
        Assert.AreEqual(allocationBefore.Status, allocationAfter.Status);
        Assert.AreEqual(receivableBefore.SettledAmount, receivableAfter.SettledAmount);
        Assert.AreEqual(ReceivableStatus.Settled, receivableAfter.Status);
        Assert.AreEqual(transaction.Id, (await _db.Receipts.FindAsync(receipt.Id))?.LedgerTransactionId);

        var audit = await _db.AuditEntries.SingleAsync(item =>
            item.TargetId == receipt.Id.ToString() && item.Action == "LedgerTransactionLinked");
        var outbox = await _db.OutboxMessages.SingleAsync(item => item.Type == "ReceiptLedgerTransactionLinked");
        StringAssert.Contains(audit.MetadataJson, $"\"TransactionId\":{transaction.Id}");
        StringAssert.Contains(audit.MetadataJson, "\"ReceiptStatus\":\"Confirmed\"");
        StringAssert.Contains(audit.MetadataJson, "\"IsLatePosting\":true");
        StringAssert.Contains(outbox.PayloadJson, $"\"TransactionId\":{transaction.Id}");
        StringAssert.Contains(outbox.PayloadJson, "\"ReceiptStatus\":\"Confirmed\"");
        StringAssert.Contains(outbox.PayloadJson, "\"IsLatePosting\":true");
    }

    [TestMethod]
    public async Task DuplicateLedgerPostingIsRejectedWithoutCreatingAnotherTransaction()
    {
        var receipt = await CreateConfirmedReceiptAsync(100m);
        await _service.CreateAndLinkLedgerTransactionAsync(receipt.Id, _income.Id, _finance);
        _db.ChangeTracker.Clear();
        var before = await _db.Transactions.CountAsync();

        var exception = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            _service.CreateAndLinkLedgerTransactionAsync(receipt.Id, _income.Id, _finance));

        StringAssert.Contains(exception.Message, "already has a ledger transaction");
        Assert.AreEqual(before, await _db.Transactions.CountAsync());
    }

    [TestMethod]
    public async Task LedgerPostingRejectsCancelledAndInvalidAccounts()
    {
        var cancelled = await _service.CreateDraftAsync(
            _company.Id, _customer.Id, _bank.Id, 100m, "CNY", DateTime.UtcNow, "CANCELLED-POST", null, null, _finance);
        cancelled.Status = ReceiptStatus.Cancelled;
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            _service.CreateAndLinkLedgerTransactionAsync(cancelled.Id, _income.Id, _finance));
        Assert.AreEqual(0, await _db.Transactions.CountAsync());

        var receipt = await CreateConfirmedReceiptAsync(100m);
        var otherCompany = new CompanyEntity { CompanyName = "Ledger Other Company", EntityCode = "LEDGER-OTHER", CanOwnProjects = true };
        var wrongSource = new FinanceAccount { AccountName = "Other Income", AccountType = FinanceAccountType.Income, CompanyEntity = otherCompany, Currency = "CNY" };
        _db.Add(wrongSource);
        await _db.SaveChangesAsync();
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            _service.CreateAndLinkLedgerTransactionAsync(receipt.Id, wrongSource.Id, _finance));

        _db.ChangeTracker.Clear();
        var persistedBank = await _db.FinanceAccounts.SingleAsync(item => item.Id == _bank.Id);
        persistedBank.IsArchived = true;
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            _service.CreateAndLinkLedgerTransactionAsync(receipt.Id, _income.Id, _finance));
        Assert.AreEqual(0, await _db.Transactions.CountAsync());
    }

    [TestMethod]
    public async Task InMemoryLedgerPostingFallbackLinksOnce()
    {
        await using var context = new InMemoryContext(
            new DbContextOptionsBuilder<InMemoryContext>()
                .UseInMemoryDatabase($"receipt-in-memory-{Guid.NewGuid():N}")
                .Options);
        var actor = new User { Id = "in-memory-finance", UserName = "in-memory-finance", DisplayName = "In-memory Finance", AvatarRelativePath = User.DefaultAvatarPath };
        var company = new CompanyEntity { CompanyName = "In-memory Receipt Company", EntityCode = "IN-MEMORY-RECEIPT", CanOwnProjects = true };
        var bank = new FinanceAccount { AccountName = "In-memory Bank", AccountType = FinanceAccountType.Asset, CompanyEntity = company, Currency = "CNY" };
        var income = new FinanceAccount { AccountName = "In-memory Income", AccountType = FinanceAccountType.Income, CompanyEntity = company, Currency = "CNY" };
        var receipt = new Receipt { ReceiptNo = "RC-IN-MEMORY", CompanyEntity = company, FinanceAccount = bank, Amount = 100m, Currency = "CNY", ReceivedAt = DateTime.UtcNow, Status = ReceiptStatus.Confirmed, CreatedBy = actor };
        context.AddRange(actor, income, receipt, new CurrencyDefinition { Code = "CNY", Name = "Chinese Yuan", Symbol = "¥", DecimalPlaces = 2 });
        await context.SaveChangesAsync();
        var service = new ReceiptService(context, new DocumentSequenceService(context), new AuditService(context), new OutboxService(context), new Aiursoft.EmployeeCenter.Services.Currencies.CurrencyService(context));

        var transaction = await service.CreateAndLinkLedgerTransactionAsync(receipt.Id, income.Id, actor);
        Assert.AreEqual(transaction.Id, receipt.LedgerTransactionId);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            service.CreateAndLinkLedgerTransactionAsync(receipt.Id, income.Id, actor));
        Assert.AreEqual(1, await context.Transactions.CountAsync());
    }

    [TestMethod]
    public async Task StaleConcurrentLedgerPostingCreatesOnlyOneTransaction()
    {
        var receipt = await CreateConfirmedReceiptAsync(100m);
        _db.ChangeTracker.Clear();
        await using var firstContext = CreateContext();
        await using var secondContext = CreateContext();
        var first = CreateService(firstContext);
        var second = CreateService(secondContext);
        var firstActor = await firstContext.Users.SingleAsync(item => item.Id == _finance.Id);
        var secondActor = await secondContext.Users.SingleAsync(item => item.Id == _finance.Id);

        var attempts = await Task.WhenAll(
            TryPostAsync(first, receipt.Id, _income.Id, firstActor),
            TryPostAsync(second, receipt.Id, _income.Id, secondActor));

        Assert.AreEqual(1, attempts.Count(item => item == null));
        Assert.IsTrue(attempts.Single(item => item != null) is InvalidOperationException or DbUpdateConcurrencyException);
        _db.ChangeTracker.Clear();
        Assert.AreEqual(1, await _db.Transactions.CountAsync());
        Assert.IsNotNull((await _db.Receipts.FindAsync(receipt.Id))?.LedgerTransactionId);
        Assert.AreEqual(1, await _db.AuditEntries.CountAsync(item =>
            item.TargetId == receipt.Id.ToString() && item.Action == "LedgerTransactionLinked"));
        Assert.AreEqual(1, await _db.OutboxMessages.CountAsync(item => item.Type == "ReceiptLedgerTransactionLinked"));
    }

    private SqliteContext CreateContext() => new(
        new DbContextOptionsBuilder<SqliteContext>().UseSqlite(_connectionString).Options);

    private static ReceiptService CreateService(SqliteContext context) => new(
        context,
        new DocumentSequenceService(context),
        new AuditService(context),
        new OutboxService(context),
        new Aiursoft.EmployeeCenter.Services.Currencies.CurrencyService(context));

    private static async Task<Exception?> TryPostAsync(
        ReceiptService service,
        Guid receiptId,
        int sourceAccountId,
        User actor)
    {
        try
        {
            await service.CreateAndLinkLedgerTransactionAsync(receiptId, sourceAccountId, actor);
            return null;
        }
        catch (Exception exception) when (exception is InvalidOperationException or DbUpdateConcurrencyException)
        {
            return exception;
        }
    }

    private async Task<Receipt> CreateConfirmedReceiptAsync(decimal amount)
    {
        var receipt = await _service.CreateDraftAsync(_company.Id, _customer.Id, _bank.Id, amount, "CNY", DateTime.UtcNow, Guid.NewGuid().ToString("N"), null, null, _finance);
        await _service.ConfirmAsync(receipt.Id, receipt.Version, _finance);
        _db.ChangeTracker.Clear();
        return await _db.Receipts.SingleAsync(item => item.Id == receipt.Id);
    }

    private async Task<Receivable> CreateReceivableAsync(decimal amount, string? invoiceNo = null)
    {
        var invoice = new SalesInvoice
        {
            InvoiceNo = invoiceNo ?? $"INV-{Guid.NewGuid():N}",
            SalesContractId = Guid.NewGuid(),
            InvoiceApplicationId = Guid.NewGuid(),
            SellerCompanyEntityId = _company.Id,
            CustomerId = _customer.Id,
            InvoiceDate = DateTime.UtcNow.Date,
            DueDate = DateTime.UtcNow.Date.AddDays(30),
            Currency = "CNY",
            NetAmount = amount,
            TaxAmount = 0,
            GrossAmount = amount
        };
        var contract = new SalesContract { Id = invoice.SalesContractId, ContractNo = $"SC-{Guid.NewGuid():N}", Name = "Receipt Contract", ProjectId = _project.Id, SellerCompanyEntityId = _company.Id, CustomerId = _customer.Id, Currency = "CNY", ContractAmount = amount, Status = SalesContractStatus.Active };
        var application = new InvoiceApplication { Id = invoice.InvoiceApplicationId, ApplicationNo = $"IA-{Guid.NewGuid():N}", SalesContract = contract, ApplicantId = _finance.Id, ApplicantDisplayName = _finance.DisplayName, RequestedAmount = amount, Currency = "CNY", RequestedInvoiceDate = DateTime.UtcNow.Date, BusinessStatus = InvoiceApplicationBusinessStatus.Issued };
        invoice.SalesContract = contract;
        invoice.InvoiceApplication = application;
        invoice.Receivable = new Receivable { ProjectId = _project.Id, CustomerId = _customer.Id, Currency = "CNY", OriginalAmount = amount, DueDate = invoice.DueDate };
        _db.SalesInvoices.Add(invoice);
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();
        return await _db.Receivables.SingleAsync(item => item.SalesInvoiceId == invoice.Id);
    }
}
