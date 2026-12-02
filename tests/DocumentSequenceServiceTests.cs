using Aiursoft.EmployeeCenter.Services.ProjectManagement;
using Aiursoft.EmployeeCenter.Sqlite;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace Aiursoft.EmployeeCenter.Tests;

[TestClass]
public class DocumentSequenceServiceTests
{
    [TestMethod]
    public async Task CountersAreIndependentAndRetainPreviousYear()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = new SqliteContext(new DbContextOptionsBuilder<SqliteContext>().UseSqlite(connection).Options);
        await db.Database.EnsureCreatedAsync();
        db.DocumentSequences.Add(new DocumentSequence
        {
            DocumentType = "Project",
            Year = DateTime.UtcNow.Year - 1,
            CurrentValue = 23
        });
        await db.SaveChangesAsync();
        var service = new DocumentSequenceService(db);

        Assert.AreEqual($"PRJ-{DateTime.UtcNow.Year}-0001", await service.NextProjectCodeAsync());
        Assert.AreEqual($"PM-{DateTime.UtcNow.Year}-0001", await service.NextPaymentNoAsync());
        Assert.AreEqual($"PRJ-{DateTime.UtcNow.Year}-0002", await service.NextProjectCodeAsync());
        Assert.AreEqual(23, await db.DocumentSequences.Where(s => s.Year == DateTime.UtcNow.Year - 1)
            .Select(s => s.CurrentValue).SingleAsync());
    }

    [TestMethod]
    public async Task SequenceCollisionRetryPreservesOtherPendingEntities()
    {
        var connectionString = $"Data Source=sequence-{Guid.NewGuid():N};Mode=Memory;Cache=Shared";
        await using var keeper = new SqliteConnection(connectionString);
        await keeper.OpenAsync();
        var options = new DbContextOptionsBuilder<SqliteContext>().UseSqlite(connectionString).Options;
        await using (var setup = new SqliteContext(options))
        {
            await setup.Database.EnsureCreatedAsync();
        }
        var interceptor = new SequenceCollisionInterceptor(connectionString);
        await using var db = new SqliteContext(new DbContextOptionsBuilder<SqliteContext>()
            .UseSqlite(connectionString).AddInterceptors(interceptor).Options);
        db.CompanyEntities.Add(new CompanyEntity { CompanyName = "Pending company", EntityCode = "SEQUENCE-TEST" });
        interceptor.Arm();

        var number = await new DocumentSequenceService(db).NextPaymentNoAsync();

        Assert.AreEqual($"PM-{DateTime.UtcNow.Year}-0002", number);
        await using var verify = new SqliteContext(options);
        Assert.AreEqual(1, await verify.CompanyEntities.CountAsync(c => c.EntityCode == "SEQUENCE-TEST"));
        Assert.AreEqual(2, (await verify.DocumentSequences.SingleAsync()).CurrentValue);
    }

    [TestMethod]
    public async Task StaleSequenceUpdateIsRejected()
    {
        var connectionString = $"Data Source=sequence-{Guid.NewGuid():N};Mode=Memory;Cache=Shared";
        await using var keeper = new SqliteConnection(connectionString);
        await keeper.OpenAsync();
        var options = new DbContextOptionsBuilder<SqliteContext>().UseSqlite(connectionString).Options;
        await using var first = new SqliteContext(options);
        await first.Database.EnsureCreatedAsync();
        await new DocumentSequenceService(first).NextProjectCodeAsync();
        await using var second = new SqliteContext(options);
        var stale = await second.DocumentSequences.SingleAsync();
        await new DocumentSequenceService(first).NextProjectCodeAsync();
        stale.CurrentValue++;

        await Assert.ThrowsExactlyAsync<DbUpdateConcurrencyException>(() => second.SaveChangesAsync());
        await using var verify = new SqliteContext(options);
        Assert.AreEqual(2, (await verify.DocumentSequences.SingleAsync()).CurrentValue);
    }

    [TestMethod]
    public async Task AllocationRollsBackWithTheCallerTransaction()
    {
        var connectionString = $"Data Source=sequence-{Guid.NewGuid():N};Mode=Memory;Cache=Shared";
        await using var keeper = new SqliteConnection(connectionString);
        await keeper.OpenAsync();
        var options = new DbContextOptionsBuilder<SqliteContext>().UseSqlite(connectionString).Options;
        await using (var db = new SqliteContext(options))
        {
            await db.Database.EnsureCreatedAsync();
            await new DocumentSequenceService(db).NextProjectCodeAsync();
            await using var transaction = await db.Database.BeginTransactionAsync();
            Assert.AreEqual($"PRJ-{DateTime.UtcNow.Year}-0002", await new DocumentSequenceService(db).NextProjectCodeAsync());
            await transaction.RollbackAsync();
        }
        await using var verify = new SqliteContext(options);
        Assert.AreEqual($"PRJ-{DateTime.UtcNow.Year}-0002", await new DocumentSequenceService(verify).NextProjectCodeAsync());
    }

    [TestMethod]
    public async Task MigrationUpgradesExistingSqliteWithoutChangingCompanyData()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = new SqliteContext(new DbContextOptionsBuilder<SqliteContext>().UseSqlite(connection).Options);
        var migrations = db.Database.GetMigrations().ToArray();
        var migrator = db.GetService<Microsoft.EntityFrameworkCore.Migrations.IMigrator>();
        await migrator.MigrateAsync(migrations[^2]);
        db.CompanyEntities.Add(new CompanyEntity { CompanyName = "Existing company", EntityCode = "UPGRADE-TEST" });
        await db.SaveChangesAsync();

        await db.Database.MigrateAsync();

        Assert.AreEqual(1, await db.CompanyEntities.CountAsync(c => c.EntityCode == "UPGRADE-TEST"));
        Assert.AreEqual($"PRJ-{DateTime.UtcNow.Year}-0001", await new DocumentSequenceService(db).NextProjectCodeAsync());
        Assert.IsFalse(db.Database.HasPendingModelChanges());
    }

    [TestMethod]
    public void MysqlMigrationIsAdditiveAndMatchesCurrentModel()
    {
        using var db = new MySql.MySqlContextFactory().CreateDbContext([]);
        var last = db.Database.GetMigrations().Last();
        var script = db.GetService<Microsoft.EntityFrameworkCore.Migrations.IMigrator>()
            .GenerateScript(db.Database.GetMigrations().Reverse().Skip(1).First(), last);

        StringAssert.Contains(script, "CREATE TABLE `DocumentSequences`");
        Assert.IsFalse(script.Contains("DROP TABLE", StringComparison.OrdinalIgnoreCase));
        Assert.IsFalse(script.Contains("ALTER TABLE", StringComparison.OrdinalIgnoreCase));
        Assert.IsFalse(db.Database.HasPendingModelChanges());
    }

    private sealed class SequenceCollisionInterceptor(string connectionString) : SaveChangesInterceptor
    {
        private bool _armed;
        public void Arm() => _armed = true;

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            if (!_armed) return result;
            _armed = false;
            await using var db = new SqliteContext(new DbContextOptionsBuilder<SqliteContext>()
                .UseSqlite(connectionString).Options);
            db.DocumentSequences.Add(new DocumentSequence
            {
                DocumentType = "Payment",
                Year = DateTime.UtcNow.Year,
                CurrentValue = 1
            });
            await db.SaveChangesAsync(cancellationToken);
            return result;
        }
    }
}
