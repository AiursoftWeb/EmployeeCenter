using Aiursoft.EmployeeCenter.Services.ProjectManagement;
using Aiursoft.EmployeeCenter.Sqlite;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Aiursoft.EmployeeCenter.Tests;

[TestClass]
public class DocumentSequenceServiceTests
{
    [TestMethod]
    public async Task SequenceCollisionRetryPreservesOtherPendingEntities()
    {
        var databaseName = $"sequence-{Guid.NewGuid():N}";
        var connectionString = $"Data Source={databaseName};Mode=Memory;Cache=Shared";
        await using var keeper = new SqliteConnection(connectionString);
        await keeper.OpenAsync();
        var baseOptions = new DbContextOptionsBuilder<SqliteContext>().UseSqlite(connectionString).Options;
        await using (var setup = new SqliteContext(baseOptions))
        {
            await setup.Database.EnsureCreatedAsync();
        }

        var interceptor = new SequenceCollisionInterceptor(connectionString);
        var options = new DbContextOptionsBuilder<SqliteContext>()
            .UseSqlite(connectionString)
            .AddInterceptors(interceptor)
            .Options;
        await using var context = new SqliteContext(options);
        context.Customers.Add(new Customer { Code = "SEQUENCE-PENDING", LegalName = "Pending Customer", CompanyEntity = new CompanyEntity { CompanyName = "Test Customer Company", EntityCode = $"TEST-CUSTOMER-{Guid.NewGuid():N}", CustomerCode = $"TEST-CUSTOMER-{Guid.NewGuid():N}", CanBeCustomer = true, IsActive = true } });
        interceptor.Arm();

        var number = await new DocumentSequenceService(context).NextPaymentNoAsync();

        Assert.AreEqual($"PM-{DateTime.UtcNow.Year}-0002", number);
        Assert.AreEqual(EntityState.Unchanged, context.Entry(context.Customers.Local.Single()).State);
        await using var verify = new SqliteContext(baseOptions);
        Assert.IsTrue(await verify.Customers.AnyAsync(customer => customer.Code == "SEQUENCE-PENDING"));
        Assert.AreEqual(2, await verify.DocumentSequences
            .Where(sequence => sequence.DocumentType == "Payment" && sequence.Year == DateTime.UtcNow.Year)
            .Select(sequence => sequence.CurrentValue)
            .SingleAsync());
    }

    private sealed class SequenceCollisionInterceptor(string connectionString) : SaveChangesInterceptor
    {
        private bool _armed;

        public void Arm() => _armed = true;

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            if (!_armed) return result;
            _armed = false;
            var options = new DbContextOptionsBuilder<SqliteContext>().UseSqlite(connectionString).Options;
            await using var competingContext = new SqliteContext(options);
            competingContext.DocumentSequences.Add(new DocumentSequence
            {
                DocumentType = "Payment",
                Year = DateTime.UtcNow.Year,
                CurrentValue = 1
            });
            await competingContext.SaveChangesAsync(cancellationToken);
            return result;
        }
    }
}
