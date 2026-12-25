using Aiursoft.EmployeeCenter.Services;
using Microsoft.Data.Sqlite;
using Aiursoft.EmployeeCenter.Sqlite;

namespace Aiursoft.EmployeeCenter.Tests;

[TestClass]
public class CompanyEntityCustomerSyncServiceTests
{
    private SqliteConnection _connection = null!;
    private SqliteContext _db = null!;
    private CompanyEntityCustomerSyncService _service = null!;

    [TestInitialize]
    public async Task Initialize()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        await _connection.OpenAsync();
        _db = new SqliteContext(new DbContextOptionsBuilder<SqliteContext>().UseSqlite(_connection).Options);
        await _db.Database.EnsureCreatedAsync();
        _service = new CompanyEntityCustomerSyncService(_db);
    }

    [TestCleanup]
    public async Task Cleanup()
    {
        await _db.DisposeAsync();
        await _connection.DisposeAsync();
    }

    [TestMethod]
    public async Task SynchronizeCreatesUpdatesDeactivatesAndReactivatesOneAdapter()
    {
        var company = new CompanyEntity
        {
            CompanyName = "Customer Master Ltd.",
            CompanyNameEnglish = "Customer Master",
            EntityCode = "TAX-MASTER-1",
            RegisteredAddress = "Original address",
            CustomerCode = "customer_master",
            CanBeCustomer = true,
            IsActive = true,
            BaseCurrency = "cny"
        };
        company.CustomerCode = CompanyEntityCustomerSyncService.NormalizeCustomerCode(company.CustomerCode);
        company.BaseCurrency = company.BaseCurrency.ToUpperInvariant();
        _db.CompanyEntities.Add(company);
        await _service.SynchronizeAsync(company);
        await _db.SaveChangesAsync();

        var adapterId = await _db.Customers.Where(value => value.CompanyEntityId == company.Id).Select(value => value.Id).SingleAsync();
        var adapter = await _db.Customers.SingleAsync(value => value.Id == adapterId);
        Assert.AreEqual("CUSTOMER_MASTER", adapter.Code);
        Assert.AreEqual(company.CompanyName, adapter.LegalName);
        Assert.AreEqual(company.CompanyNameEnglish, adapter.ShortName);
        Assert.AreEqual(company.EntityCode, adapter.TaxIdentifier);
        Assert.IsTrue(adapter.IsActive);

        company.CompanyName = "Updated Master Ltd.";
        company.CompanyNameEnglish = "Updated Master";
        company.EntityCode = "TAX-MASTER-2";
        company.RegisteredAddress = "Updated address";
        company.BaseCurrency = "USD";
        await _service.SynchronizeAsync(company);
        await _db.SaveChangesAsync();
        Assert.AreEqual("Updated Master Ltd.", adapter.LegalName);
        Assert.AreEqual("TAX-MASTER-2", adapter.TaxIdentifier);
        Assert.AreEqual("Updated address", adapter.RegisteredAddress);
        Assert.AreEqual("USD", adapter.BaseCurrency);

        company.CanBeCustomer = false;
        await _service.SynchronizeAsync(company);
        await _db.SaveChangesAsync();
        Assert.IsFalse(adapter.IsActive);

        company.CanBeCustomer = true;
        company.IsActive = true;
        await _service.SynchronizeAsync(company);
        await _db.SaveChangesAsync();
        Assert.IsTrue(adapter.IsActive);
        Assert.AreEqual(adapterId, adapter.Id);
        Assert.AreEqual(1, await _db.Customers.CountAsync(value => value.CompanyEntityId == company.Id));
    }

    [TestMethod]
    public async Task ValidateRejectsDuplicateAdapterCode()
    {
        var first = new CompanyEntity
        {
            CompanyName = "First",
            EntityCode = "FIRST-TAX",
            CustomerCode = "DUPLICATE",
            CanBeCustomer = true
        };
        _db.CompanyEntities.Add(first);
        await _service.SynchronizeAsync(first);
        await _db.SaveChangesAsync();

        var second = new CompanyEntity
        {
            CompanyName = "Second",
            EntityCode = "SECOND-TAX",
            CustomerCode = "duplicate",
            CanBeCustomer = true
        };
        Assert.IsFalse(await _service.ValidateCustomerCodeAsync(second));
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _service.SynchronizeAsync(second));
    }
}
