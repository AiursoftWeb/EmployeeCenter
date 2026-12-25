using Aiursoft.EmployeeCenter.MySql;
using Aiursoft.EmployeeCenter.Sqlite;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Aiursoft.EmployeeCenter.Tests.IntegrationTests;

/// <summary>
/// This test class ensures that the Entity Framework migrations are up-to-date for all supported database providers.
/// If you change the database model (entities), you must create a new migration for both SQLite and MySQL.
/// </summary>
[TestClass]
public class MigrationTests
{
    [TestMethod]
    public void TestSqliteMigrations()
    {
        var options = new DbContextOptionsBuilder<SqliteContext>()
            .UseSqlite("DataSource=:memory:")
            .Options;
        using var context = new SqliteContext(options);
        var hasPendingChanges = context.Database.HasPendingModelChanges();
        Assert.IsFalse(hasPendingChanges, "There are pending model changes for Sqlite. Please run 'dotnet ef migrations add' for Sqlite.");
    }

    [TestMethod]
    public void TestMySqlMigrations()
    {
        var options = new DbContextOptionsBuilder<MySqlContext>()
            .UseMySql("Server=localhost;Database=test;Uid=root;Pwd=password;", new MySqlServerVersion(new Version(8, 0, 31)))
            .Options;
        using var context = new MySqlContext(options);
        var hasPendingChanges = context.Database.HasPendingModelChanges();
        Assert.IsFalse(hasPendingChanges, "There are pending model changes for MySql. Please run 'dotnet ef migrations add' for MySql.");
    }

    [TestMethod]
    public async Task DeliveryReceiptCompletionDeclarationMigrationIsDiscoveredAndApplied()
    {
        await using var connection = new SqliteConnection("DataSource=:memory:");
        await connection.OpenAsync();
        await using var context = new SqliteContext(new DbContextOptionsBuilder<SqliteContext>().UseSqlite(connection).Options);
        const string migration = "20260918101057_AddDeliveryReceiptCompletionDeclaration";
        var migrations = context.Database.GetMigrations().ToArray();
        CollectionAssert.Contains(migrations, migration);
        var baseline = migrations[Array.IndexOf(migrations, migration) - 1];
        var migrator = context.GetService<IMigrator>();

        await migrator.MigrateAsync(baseline);
        Assert.IsFalse(await ColumnExistsAsync(context, "DeliveryAcceptances", "IsCompleteReceiptDeclared"));
        await migrator.MigrateAsync(migration);
        Assert.IsTrue(await ColumnExistsAsync(context, "DeliveryAcceptances", "IsCompleteReceiptDeclared"));
        await migrator.MigrateAsync(baseline);
        Assert.IsFalse(await ColumnExistsAsync(context, "DeliveryAcceptances", "IsCompleteReceiptDeclared"));
        await migrator.MigrateAsync();
        Assert.IsTrue(await ColumnExistsAsync(context, "DeliveryAcceptances", "IsCompleteReceiptDeclared"));
        var acceptances = await context.DeliveryAcceptances.ToListAsync();
        Assert.AreEqual(0, acceptances.Count);

        using var mysql = new MySqlContext(new DbContextOptionsBuilder<MySqlContext>()
            .UseMySql("Server=localhost;Database=receipt;User=root;", new MySqlServerVersion(new Version(8, 0, 0))).Options);
        const string mysqlMigration = "20260918101107_AddDeliveryReceiptCompletionDeclaration";
        var mysqlMigrations = mysql.Database.GetMigrations().ToArray();
        CollectionAssert.Contains(mysqlMigrations, mysqlMigration);
        var mysqlBaseline = mysqlMigrations[Array.IndexOf(mysqlMigrations, mysqlMigration) - 1];
        var script = mysql.GetService<IMigrator>().GenerateScript(mysqlBaseline, mysqlMigration);
        StringAssert.Contains(script, "ADD `IsCompleteReceiptDeclared`");
    }

    [TestMethod]
    public async Task ExpenseItemProjectOwnershipMigrationBackfillsOnlySingleHistoricalRecordAndRollsBack()
    {
        await using var connection = new SqliteConnection("DataSource=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<SqliteContext>().UseSqlite(connection).Options;
        await using var context = new SqliteContext(options);
        var migrator = context.Database.GetService<IMigrator>();
        const string baseline = "20260909124452_AddExpenseTransportDetails";
        const string migration = "20260910033206_AddExpenseItemProjectOwnership";
        await migrator.MigrateAsync(baseline);

        var user = new User { Id = "ownership-migration-user", UserName = "ownership-migration-user", DisplayName = "Ownership migration user", AvatarRelativePath = User.DefaultAvatarPath };
        var company = new CompanyEntity { CompanyName = "Ownership migration company", EntityCode = "OWNERSHIP-MIGRATION", CanOwnProjects = true };
        context.AddRange(user, company);
        await context.SaveChangesAsync();
        var claimId = Guid.NewGuid();
        await context.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO ExpenseClaims (Id, ClaimNo, SubmitterId, SubmitterDisplayName, CompanyEntityId, Title, ClaimCurrency, BusinessStatus, ApprovalStatus, InvoiceComplianceStatus, PaymentStatus, CreationTime, UpdateTime, Version)
            VALUES ({claimId}, 'EXP-OWNERSHIP-MIGRATION', {user.Id}, {user.DisplayName}, {company.Id}, 'Ownership migration', 'CNY', 0, 0, 0, 0, {DateTime.UtcNow}, {DateTime.UtcNow}, 0)
            """);
        await context.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO CostObjects (Code, Name, Kind, CompanyEntityId, Currency, IsActive, Version, CreationTime, UpdateTime)
            VALUES ('OWNERSHIP-A', 'Ownership A', 0, {company.Id}, 'CNY', 1, 0, CURRENT_TIMESTAMP, CURRENT_TIMESTAMP),
                   ('OWNERSHIP-B', 'Ownership B', 0, {company.Id}, 'CNY', 1, 0, CURRENT_TIMESTAMP, CURRENT_TIMESTAMP)
            """);
        var firstCostObjectId = await context.Database.SqlQuery<int>($"SELECT Id AS Value FROM CostObjects WHERE Code = 'OWNERSHIP-A'").SingleAsync();
        var secondCostObjectId = await context.Database.SqlQuery<int>($"SELECT Id AS Value FROM CostObjects WHERE Code = 'OWNERSHIP-B'").SingleAsync();
        await context.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO ExpenseItems (ExpenseClaimId, Sequence, ExpenseDate, CategoryCode, Description, OriginalAmount, OriginalCurrency, ExchangeRate, ReimbursableAmount, CreationTime, UpdateTime, Version)
            VALUES ({claimId}, 1, {DateTime.UtcNow.Date}, 'Other', 'Single historic owner', 100, 'CNY', 1, 100, {DateTime.UtcNow}, {DateTime.UtcNow}, 0),
                   ({claimId}, 2, {DateTime.UtcNow.Date}, 'Other', 'Multiple historic owners', 100, 'CNY', 1, 100, {DateTime.UtcNow}, {DateTime.UtcNow}, 0)
            """);
        var items = await context.ExpenseItems.OrderBy(item => item.Sequence).Select(item => item.Id).ToListAsync();
        await context.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO ExpenseCostAllocations (ExpenseItemId, CostObjectId, Amount, CreationTime, Version)
            VALUES ({items[0]}, {firstCostObjectId}, 100, {DateTime.UtcNow}, 0),
                   ({items[1]}, {firstCostObjectId}, 40, {DateTime.UtcNow}, 0),
                   ({items[1]}, {secondCostObjectId}, 60, {DateTime.UtcNow}, 0)
            """);

        await migrator.MigrateAsync(migration);
        context.ChangeTracker.Clear();
        Assert.IsTrue(await ColumnExistsAsync(context, "ExpenseItems", "CostObjectId"));
        var migratedItems = await context.ExpenseItems.OrderBy(item => item.Sequence).ToListAsync();
        Assert.AreEqual(firstCostObjectId, migratedItems[0].CostObjectId);
        Assert.IsNull(migratedItems[1].CostObjectId);
        Assert.AreEqual(3, await context.ExpenseCostAllocations.CountAsync());
        Assert.AreEqual(100m, await context.ExpenseCostAllocations.Where(value => value.ExpenseItemId == items[0]).Select(value => value.Amount).SingleAsync());
        Assert.AreEqual(100m, await context.ExpenseCostAllocations.Where(value => value.ExpenseItemId == items[1]).SumAsync(value => value.Amount));

        await migrator.MigrateAsync(baseline);
        Assert.IsFalse(await ColumnExistsAsync(context, "ExpenseItems", "CostObjectId"));
        Assert.AreEqual(3, await context.ExpenseCostAllocations.CountAsync());
        await migrator.MigrateAsync(migration);
        context.ChangeTracker.Clear();
        var remigrated = await context.ExpenseItems.OrderBy(item => item.Sequence).ToListAsync();
        Assert.AreEqual(firstCostObjectId, remigrated[0].CostObjectId);
        Assert.IsNull(remigrated[1].CostObjectId);

        using var mysql = new MySqlContext(new DbContextOptionsBuilder<MySqlContext>()
            .UseMySql("Server=localhost;Database=ownership;User=root;", new MySqlServerVersion(new Version(8, 0, 0))).Options);
        Assert.IsFalse(mysql.Database.HasPendingModelChanges());
        var mysqlMigrator = mysql.GetService<IMigrator>();
        var mysqlScript = mysqlMigrator.GenerateScript("20260909124534_AddExpenseTransportDetails", "20260910033249_AddExpenseItemProjectOwnership");
        StringAssert.Contains(mysqlScript, "UPDATE ExpenseItems AS item");
        StringAssert.Contains(mysqlScript, "HAVING COUNT(*) = 1");
        StringAssert.Contains(mysqlScript, "FOREIGN KEY (`CostObjectId`)");
    }

    [TestMethod]
    public async Task MealDiningLocationMigrationPreservesHistoricalRowsAndRollsBack()
    {
        await using var connection = new SqliteConnection("DataSource=:memory:");
        await connection.OpenAsync();
        await using var context = new SqliteContext(new DbContextOptionsBuilder<SqliteContext>().UseSqlite(connection).Options);
        var migrator = context.Database.GetService<IMigrator>();
        const string baseline = "20260910124310_CleanOrphanedExpenseEvidence";
        const string migration = "20260910141716_AddExpenseMealDiningLocation";

        await migrator.MigrateAsync(baseline);
        Assert.IsFalse(await ColumnExistsAsync(context, "ExpenseMealDetails", "DiningLocation"));
        await migrator.MigrateAsync(migration);
        Assert.IsTrue(await ColumnExistsAsync(context, "ExpenseMealDetails", "DiningLocation"));
        await migrator.MigrateAsync(baseline);
        Assert.IsFalse(await ColumnExistsAsync(context, "ExpenseMealDetails", "DiningLocation"));
        await migrator.MigrateAsync(migration);
        Assert.IsTrue(await ColumnExistsAsync(context, "ExpenseMealDetails", "DiningLocation"));

        using var mysql = new MySqlContext(new DbContextOptionsBuilder<MySqlContext>()
            .UseMySql("Server=localhost;Database=meal;User=root;", new MySqlServerVersion(new Version(8, 0, 0))).Options);
        Assert.IsFalse(mysql.Database.HasPendingModelChanges());
        var mysqlMigrator = mysql.GetService<IMigrator>();
        var up = mysqlMigrator.GenerateScript("20260910124319_CleanOrphanedExpenseEvidence", "20260910141808_AddExpenseMealDiningLocation");
        StringAssert.Contains(up, "ADD `DiningLocation`");
        StringAssert.Contains(up, "varchar(200)");
        StringAssert.Contains(mysqlMigrator.GenerateScript("20260910141808_AddExpenseMealDiningLocation", "20260910124319_CleanOrphanedExpenseEvidence"), "DROP COLUMN `DiningLocation`");
    }

    [TestMethod]
    public void CleanupOrphanedExpenseEvidenceMigrationTargetsOnlyClaimsWithoutActiveItems()
    {
        using var sqlite = new SqliteContext(new DbContextOptionsBuilder<SqliteContext>()
            .UseSqlite("DataSource=:memory:").Options);
        var sqliteScript = sqlite.GetService<IMigrator>().GenerateScript(
            "20260910033206_AddExpenseItemProjectOwnership",
            "20260910124310_CleanOrphanedExpenseEvidence");
        StringAssert.Contains(sqliteScript, "LOWER(item.ExpenseClaimId) = LOWER(AttachmentLinks.OwnerId)");
        StringAssert.Contains(sqliteScript, "evidence.AttachmentLinkId = AttachmentLinks.Id");
        StringAssert.Contains(sqliteScript, "item.IsDeleted = 1");
        StringAssert.Contains(sqliteScript, "Status = 5");
        StringAssert.Contains(sqliteScript, "AttachmentRemoved");

        using var mysql = new MySqlContext(new DbContextOptionsBuilder<MySqlContext>()
            .UseMySql("Server=localhost;Database=cleanup;User=root;", new MySqlServerVersion(new Version(8, 0, 0))).Options);
        var mysqlScript = mysql.GetService<IMigrator>().GenerateScript(
            "20260910033249_AddExpenseItemProjectOwnership",
            "20260910124319_CleanOrphanedExpenseEvidence");
        StringAssert.Contains(mysqlScript, "LOWER(item.ExpenseClaimId) = LOWER(link.OwnerId)");
        StringAssert.Contains(mysqlScript, "evidence.AttachmentLinkId = link.Id");
        StringAssert.Contains(mysqlScript, "item.IsDeleted = 1");
        StringAssert.Contains(mysqlScript, "UTC_TIMESTAMP(6)");
        StringAssert.Contains(mysqlScript, "AttachmentRemoved");
    }

    [TestMethod]
    public async Task OcrInvoiceOwnershipMigrationBackfillsOnlySingleSameClaimAllocationAndRollsBack()
    {
        await using var connection = new SqliteConnection("DataSource=:memory:");
        await connection.OpenAsync();
        await using var context = new SqliteContext(new DbContextOptionsBuilder<SqliteContext>().UseSqlite(connection).Options);
        var migrator = context.Database.GetService<IMigrator>();
        const string baseline = "20260910141716_AddExpenseMealDiningLocation";
        const string migration = "20260912105701_AddOcrInvoiceOwnership";
        await migrator.MigrateAsync(baseline);

        var now = DateTime.UtcNow;
        var user = new User { Id = "ocr-ownership-user", UserName = "ocr-ownership-user", DisplayName = "OCR ownership user", AvatarRelativePath = User.DefaultAvatarPath };
        var company = new CompanyEntity { CompanyName = "OCR ownership company", EntityCode = "OCR-OWNERSHIP", CanOwnProjects = true };
        context.AddRange(user, company); await context.SaveChangesAsync();
        var claimId = Guid.NewGuid();
        var otherClaimId = Guid.NewGuid();
        await context.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO ExpenseClaims (Id, ClaimNo, SubmitterId, SubmitterDisplayName, CompanyEntityId, Title, ClaimCurrency, BusinessStatus, ApprovalStatus, InvoiceComplianceStatus, PaymentStatus, CreationTime, UpdateTime, Version)
            VALUES ({claimId}, 'EXP-OCR-OWNER', {user.Id}, {user.DisplayName}, {company.Id}, 'OCR ownership', 'CNY', 0, 0, 0, 0, {now}, {now}, 0),
                   ({otherClaimId}, 'EXP-OCR-OTHER', {user.Id}, {user.DisplayName}, {company.Id}, 'Other claim', 'CNY', 0, 0, 0, 0, {now}, {now}, 0)
            """);
        await context.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO ExpenseItems (ExpenseClaimId, Sequence, ExpenseDate, CategoryCode, Description, OriginalAmount, OriginalCurrency, ExchangeRate, ReimbursableAmount, IsDeleted, CreationTime, UpdateTime, Version)
            VALUES ({claimId}, 1, {now.Date}, 'Other', 'Single owner', 10, 'CNY', 1, 10, 0, {now}, {now}, 0),
                   ({claimId}, 2, {now.Date}, 'Other', 'Second owner', 20, 'CNY', 1, 20, 0, {now}, {now}, 0),
                   ({otherClaimId}, 1, {now.Date}, 'Other', 'Foreign owner', 30, 'CNY', 1, 30, 0, {now}, {now}, 0)
            """);
        var claimItemIds = await context.ExpenseItems.Where(item => item.ExpenseClaimId == claimId)
            .OrderBy(item => item.Sequence).Select(item => item.Id).ToListAsync();
        var otherItemId = await context.ExpenseItems.Where(item => item.ExpenseClaimId == otherClaimId)
            .Select(item => item.Id).SingleAsync();
        var singleAttachment = Guid.NewGuid(); var multiAttachment = Guid.NewGuid(); var foreignAttachment = Guid.NewGuid();
        foreach (var attachmentId in new[] { singleAttachment, multiAttachment, foreignAttachment })
            await context.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO Attachments (Id, StorageArea, StoragePath, OriginalFileName, ContentType, Size, Sha256, ScanStatus, CreatedAt, Version)
                VALUES ({attachmentId}, 1, {"business-attachments/ocr-ownership/" + attachmentId + ".pdf"}, 'invoice.pdf', 'application/pdf', 1, {attachmentId.ToString("N") + attachmentId.ToString("N")}, 0, {now}, 0)
                """);
        var singleDocument = Guid.NewGuid(); var multiDocument = Guid.NewGuid(); var foreignDocument = Guid.NewGuid();
        foreach (var (documentId, documentClaimId, attachmentId) in new[] { (singleDocument, claimId, singleAttachment), (multiDocument, claimId, multiAttachment), (foreignDocument, claimId, foreignAttachment) })
            await context.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO InvoiceDocuments (Id, ExpenseClaimId, PrimaryAttachmentId, FileSha256, Direction, DocumentType, ProcessingStatus, VerificationStatus, DuplicateStatus, NormalizationVersion, Currency, CreationTime, UpdateTime, Version, AllocationVersion)
                VALUES ({documentId}, {documentClaimId}, {attachmentId}, {attachmentId.ToString("N") + attachmentId.ToString("N")}, 0, 0, 0, 0, 0, 1, 'CNY', {now}, {now}, 0, 0)
                """);
        await context.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO InvoiceAllocations (InvoiceDocumentId, ExpenseItemId, Amount, Status, ReservedAt, Version)
            VALUES ({singleDocument}, {claimItemIds[0]}, 10, 0, {now}, 0),
                   ({multiDocument}, {claimItemIds[0]}, 10, 0, {now}, 0),
                   ({multiDocument}, {claimItemIds[1]}, 10, 0, {now}, 0),
                   ({foreignDocument}, {otherItemId}, 30, 0, {now}, 0)
            """);

        await migrator.MigrateAsync(migration);
        context.ChangeTracker.Clear();
        Assert.IsTrue(await ColumnExistsAsync(context, "InvoiceDocuments", "ExpenseItemId"));
        Assert.AreEqual(claimItemIds[0], await context.InvoiceDocuments.Where(value => value.Id == singleDocument).Select(value => value.ExpenseItemId).SingleAsync());
        Assert.IsNull(await context.InvoiceDocuments.Where(value => value.Id == multiDocument).Select(value => value.ExpenseItemId).SingleAsync());
        Assert.IsNull(await context.InvoiceDocuments.Where(value => value.Id == foreignDocument).Select(value => value.ExpenseItemId).SingleAsync());
        Assert.AreEqual(4, await context.InvoiceAllocations.CountAsync());

        await migrator.MigrateAsync(baseline);
        Assert.IsFalse(await ColumnExistsAsync(context, "InvoiceDocuments", "ExpenseItemId"));
        Assert.AreEqual(4, await context.InvoiceAllocations.CountAsync());
    }

    [TestMethod]
    public async Task LodgingCityMigrationPreservesLegacyRowsAndRollsBack()
    {
        await using var connection = new SqliteConnection("DataSource=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<SqliteContext>().UseSqlite(connection).Options;
        await using var context = new SqliteContext(options);
        var migrator = context.Database.GetService<IMigrator>();
        const string baseline = "20260907061516_SplitVehicleExpenseCategories";
        const string migration = "20260907133056_StandardizeLodgingCity";

        await migrator.MigrateAsync(baseline);
        Assert.IsFalse(await ColumnExistsAsync(context, "ExpenseLodgingDetails", "CityCode"));
        await migrator.MigrateAsync(migration);
        Assert.IsTrue(await ColumnExistsAsync(context, "ExpenseLodgingDetails", "CityCode"));
        Assert.IsTrue(await ColumnExistsAsync(context, "ExpenseLodgingDetails", "CityProvince"));
        Assert.IsTrue(await ColumnExistsAsync(context, "ExpenseLodgingDetails", "CityNeedsNormalization"));
        await migrator.MigrateAsync(baseline);
        Assert.IsFalse(await ColumnExistsAsync(context, "ExpenseLodgingDetails", "CityCode"));
        Assert.IsTrue(await ColumnExistsAsync(context, "ExpenseLodgingDetails", "City"));
    }

    [TestMethod]
    public async Task SplitVehicleExpenseMigrationUpgradesAndRollsBack()
    {
        await using var connection = new SqliteConnection("DataSource=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<SqliteContext>().UseSqlite(connection).Options;
        await using var context = new SqliteContext(options);
        var migrator = context.Database.GetService<IMigrator>();
        const string baseline = "20260905105422_AddControlledCurrencyMaster";
        const string migration = "20260907061516_SplitVehicleExpenseCategories";

        await migrator.MigrateAsync(baseline);
        foreach (var table in new[] { "ExpenseFuelDetails", "ExpenseTollDetails", "ExpenseParkingDetails" })
            Assert.IsFalse(await TableExistsAsync(context, table), $"Did not expect {table} before upgrade.");

        await migrator.MigrateAsync(migration);
        foreach (var table in new[] { "ExpenseFuelDetails", "ExpenseTollDetails", "ExpenseParkingDetails" })
            Assert.IsTrue(await TableExistsAsync(context, table), $"Expected {table} after upgrade.");

        await migrator.MigrateAsync(baseline);
        foreach (var table in new[] { "ExpenseFuelDetails", "ExpenseTollDetails", "ExpenseParkingDetails" })
            Assert.IsFalse(await TableExistsAsync(context, table), $"Did not expect {table} after rollback.");
        Assert.IsTrue(await TableExistsAsync(context, "ExpensePrivateCarDetails"));
        Assert.IsTrue(await TableExistsAsync(context, "ExpenseItems"));
    }

    [TestMethod]
    public async Task UnifiedCompanyMigrationBackfillsAndRollsBack()
    {
        await using var connection = new SqliteConnection("DataSource=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<SqliteContext>().UseSqlite(connection).Options;
        await using var context = new SqliteContext(options);
        var migrator = context.Database.GetService<IMigrator>();
        const string baseline = "20260904122318_HardenLegacyFinanceCutoverP7";
        const string migration = "20260905040540_UnifiedCompanyCustomerMaster";
        await migrator.MigrateAsync(baseline);

        var now = DateTime.UtcNow;
        await context.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO CompanyEntities (CompanyName, EntityCode, BaseCurrency, CreateLedger, CreationTime, UpdateTime)
            VALUES ('Matched Company', 'MATCH-TAX', 'CNY', 0, {now}, {now}),
                   ('Referenced Owner', 'OWNER-TAX', 'CNY', 0, {now}, {now}),
                   ('Unreferenced Existing', 'UNREFERENCED-TAX', 'CNY', 0, {now}, {now})
            """);
        var matchedCompanyId = await context.Database.SqlQuery<int>($"SELECT Id AS Value FROM CompanyEntities WHERE EntityCode = 'MATCH-TAX'").SingleAsync();
        var ownerCompanyId = await context.Database.SqlQuery<int>($"SELECT Id AS Value FROM CompanyEntities WHERE EntityCode = 'OWNER-TAX'").SingleAsync();
        await context.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO Customers (Code, LegalName, TaxIdentifier, BaseCurrency, IsInternal, IsActive, Version, CreationTime, UpdateTime)
            VALUES ('MATCHED-CUSTOMER', 'Legacy Matched Name', 'MATCH-TAX', 'CNY', 0, 1, 0, {now}, {now}),
                   ('UNMATCHED-CUSTOMER', 'Unmatched Customer', NULL, 'USD', 0, 0, 0, {now}, {now})
            """);
        var matchedCustomerId = await context.Database.SqlQuery<int>($"SELECT Id AS Value FROM Customers WHERE Code = 'MATCHED-CUSTOMER'").SingleAsync();
        var unmatchedCustomerId = await context.Database.SqlQuery<int>($"SELECT Id AS Value FROM Customers WHERE Code = 'UNMATCHED-CUSTOMER'").SingleAsync();
        await context.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO Projects (Code, Name, Type, Status, CustomerId, OwningCompanyEntityId, Currency, BudgetAmount, Version, CreationTime, UpdateTime)
            VALUES ('PRJ-MIGRATION-OWNER', 'Migration owner project', 0, 0, {matchedCustomerId}, {ownerCompanyId}, 'CNY', 0, 0, {now}, {now})
            """);

        await migrator.MigrateAsync(migration);
        context.ChangeTracker.Clear();
        var matchedCustomer = await context.Customers.Include(value => value.CompanyEntity).SingleAsync(value => value.Code == "MATCHED-CUSTOMER");
        Assert.AreEqual(matchedCompanyId, matchedCustomer.CompanyEntityId);
        Assert.IsTrue(matchedCustomer.CompanyEntity!.CanBeCustomer);
        Assert.AreEqual("Matched Company", matchedCustomer.LegalName);
        var unmatchedCustomer = await context.Customers.Include(value => value.CompanyEntity).SingleAsync(value => value.Id == unmatchedCustomerId);
        Assert.IsNotNull(unmatchedCustomer.CompanyEntity);
        Assert.AreEqual($"CUSTOMER-{unmatchedCustomerId}", unmatchedCustomer.CompanyEntity.EntityCode);
        Assert.AreEqual("UNMATCHED-CUSTOMER", unmatchedCustomer.CompanyEntity.CustomerCode);
        Assert.IsFalse(unmatchedCustomer.CompanyEntity.CanOwnProjects);
        Assert.IsFalse(unmatchedCustomer.CompanyEntity.IsActive);
        var owner = await context.CompanyEntities.Include(value => value.Customer).SingleAsync(value => value.Id == ownerCompanyId);
        Assert.IsTrue(owner.CanOwnProjects);
        Assert.IsTrue(owner.CanBeCustomer);
        Assert.IsNotNull(owner.Customer);
        var unreferenced = await context.CompanyEntities.Include(value => value.Customer).SingleAsync(value => value.EntityCode == "UNREFERENCED-TAX");
        Assert.IsFalse(unreferenced.CanOwnProjects);
        Assert.IsTrue(unreferenced.CanBeCustomer);
        Assert.IsNotNull(unreferenced.Customer);

        await migrator.MigrateAsync(baseline);
        Assert.IsFalse(await ColumnExistsAsync(context, "Customers", "CompanyEntityId"));
        Assert.IsFalse(await ColumnExistsAsync(context, "CompanyEntities", "CustomerCode"));
        Assert.AreEqual(4, await context.Database.SqlQuery<int>($"SELECT COUNT(*) AS Value FROM Customers").SingleAsync());
    }

    [TestMethod]
    public async Task AdvancedExpenseInvoiceRulesMigrationUpgradesAndRollsBack()
    {
        await using var connection = new SqliteConnection("DataSource=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<SqliteContext>().UseSqlite(connection).Options;
        await using var context = new SqliteContext(options);
        var migrator = context.Database.GetService<IMigrator>();
        const string baseline = "20260903105346_AddProjectFinanceDashboardIndexes";
        const string p6Migration = "20260903195053_AddAdvancedExpenseInvoiceRules";
        await migrator.MigrateAsync(baseline);
        Assert.IsFalse(await TableExistsAsync(context, "ExpenseStandards"));
        await AddLegacyCompanyRoleColumnsAsync(context);
        var user = new User { Id = "p6-migration-user", UserName = "p6-migration-user", DisplayName = "P6 Migration User", AvatarRelativePath = User.DefaultAvatarPath };
        var company = new CompanyEntity { CompanyName = "P6 Migration Company", EntityCode = "P6-MIGRATION", CanOwnProjects = true };
        var claim = new ExpenseClaim { ClaimNo = "EXP-P6-MIGRATION", SubmitterId = user.Id, SubmitterDisplayName = user.DisplayName, CompanyEntity = company, Title = "P6 migration" };
        var pdf = new Attachment { StoragePath = "business-attachments/p6/pdf.pdf", OriginalFileName = "pdf.pdf", Sha256 = new string('a', 64), UploadedById = user.Id };
        var ofd = new Attachment { StoragePath = "business-attachments/p6/invoice.ofd", OriginalFileName = "invoice.ofd", Sha256 = new string('b', 64), UploadedById = user.Id };
        var other = new Attachment { StoragePath = "business-attachments/p6/notes.txt", OriginalFileName = "notes.txt", Sha256 = new string('c', 64), UploadedById = user.Id };
        context.AddRange(user, company, pdf, ofd, other);
        await context.SaveChangesAsync();
        await InsertLegacyExpenseClaimAsync(context, claim);
        foreach (var attachment in new[] { pdf, ofd, other })
        {
            await context.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO InvoiceDocuments
                    (Id, ExpenseClaimId, PrimaryAttachmentId, FileSha256, Direction, DocumentType, ProcessingStatus,
                     VerificationStatus, DuplicateStatus, NormalizationVersion, Currency, CreationTime, UpdateTime, Version, AllocationVersion)
                VALUES
                    ({Guid.NewGuid()}, {claim.Id}, {attachment.Id}, {attachment.Sha256}, 0, 0, 0, 0, 0, 1, 'CNY', {DateTime.UtcNow}, {DateTime.UtcNow}, 0, 0)
                """);
        }
        await migrator.MigrateAsync(p6Migration);
        foreach (var table in new[] { "ExpenseLodgingDetails", "ExpenseMealDetails", "ExpensePrivateCarDetails", "ExpenseRideHailingDetails", "ExpenseDetailDefinitions", "ExpenseDetailValues", "ExpenseStandards", "ExpenseStandardEvaluations", "ExpenseNoInvoiceExceptions", "InvoiceExtractionCandidates", "InvoiceConfirmationRecords", "InvoiceDuplicateCandidates" })
            Assert.IsTrue(await TableExistsAsync(context, table), $"Expected P6 table {table} after upgrade.");
        Assert.IsTrue(await ColumnExistsAsync(context, "InvoiceDocuments", "DocumentFormat"));
        var formats = await context.InvoiceDocuments.OrderBy(document => document.PrimaryAttachment!.OriginalFileName)
            .Select(document => new { document.PrimaryAttachment!.OriginalFileName, document.DocumentFormat }).ToListAsync();
        Assert.AreEqual(InvoiceDocumentFormat.Ofd, formats.Single(value => value.OriginalFileName == "invoice.ofd").DocumentFormat);
        Assert.AreEqual(InvoiceDocumentFormat.Other, formats.Single(value => value.OriginalFileName == "notes.txt").DocumentFormat);
        Assert.AreEqual(InvoiceDocumentFormat.Pdf, formats.Single(value => value.OriginalFileName == "pdf.pdf").DocumentFormat);
        await migrator.MigrateAsync(baseline);
        Assert.IsFalse(await TableExistsAsync(context, "ExpenseStandards"));
        Assert.IsFalse(await ColumnExistsAsync(context, "InvoiceDocuments", "DocumentFormat"));
    }

    [TestMethod]
    public async Task ProcurementMigrationUpgradesBackfillsPaymentsAndRollsBack()
    {
        await using var connection = new SqliteConnection("DataSource=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<SqliteContext>().UseSqlite(connection).Options;
        await using var context = new SqliteContext(options);
        var migrator = context.Database.GetService<IMigrator>();
        const string dashboardMigration = "20260903105346_AddProjectFinanceDashboardIndexes";
        const string procurementMigration = "20260903134810_AddProcurementDelivery";

        await migrator.MigrateAsync(dashboardMigration);
        await AddLegacyCompanyRoleColumnsAsync(context);
        var user = new User { Id = "migration-procurement-user", UserName = "migration-procurement-user", DisplayName = "Migration Procurement User", AvatarRelativePath = User.DefaultAvatarPath };
        var company = new CompanyEntity { CompanyName = "Migration Procurement Company", EntityCode = "MIGRATION-PROCUREMENT", CanOwnProjects = true };
        var claim = new ExpenseClaim { ClaimNo = "EXP-MIGRATION-PROCUREMENT", SubmitterId = user.Id, SubmitterDisplayName = user.DisplayName, CompanyEntity = company, Title = "Migration claim", ClaimCurrency = "CNY" };
        context.AddRange(user, company);
        await context.SaveChangesAsync();
        await InsertLegacyExpenseClaimAsync(context, claim);
        var paymentId = Guid.NewGuid();
        await context.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO Payments
                (Id, PaymentNo, CompanyEntityId, ExpenseClaimId, Amount, Currency, Description,
                 BusinessStatus, ApprovalStatus, ExecutionStatus, RequestedById,
                 CreationTime, UpdateTime, Version)
            VALUES
                ({paymentId}, 'PM-MIGRATION-PROC', {company.Id}, {claim.Id}, 10, 'CNY', 'Legacy expense payment',
                 2, 2, 1, {user.Id}, {DateTime.UtcNow}, {DateTime.UtcNow}, 0)
            """);

        await migrator.MigrateAsync(procurementMigration);
        foreach (var table in new[]
                 {
                     "Suppliers", "PurchaseContracts", "PurchaseOrders", "PurchaseOrderLines",
                     "PurchaseOrderAllocations", "PurchaseOrderApprovalTasks", "DeliveryAcceptances",
                     "DeliveryAcceptanceLines", "Payables", "PaymentSettlements"
                 })
            Assert.IsTrue(await TableExistsAsync(context, table), $"Expected table {table} after procurement upgrade.");
        Assert.AreEqual((int)PaymentPurpose.ExpenseClaim,
            await context.Database.SqlQuery<int>($"SELECT Purpose AS Value FROM Payments WHERE Id = {paymentId}").SingleAsync());

        context.ChangeTracker.Clear();
        await migrator.MigrateAsync(dashboardMigration);
        Assert.IsTrue(await TableExistsAsync(context, "Payments"));
        Assert.IsTrue(await TableExistsAsync(context, "InvoiceDocuments"));
        Assert.IsFalse(await TableExistsAsync(context, "Suppliers"));
        Assert.IsFalse(await ColumnExistsAsync(context, "Payments", "Purpose"));
    }

    [TestMethod]
    public async Task ProjectFinanceDashboardIndexMigrationUpgradesAndRollsBack()
    {
        await using var connection = new SqliteConnection("DataSource=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<SqliteContext>().UseSqlite(connection).Options;
        await using var context = new SqliteContext(options);
        var migrator = context.Database.GetService<IMigrator>();
        const string invoiceMigration = "20260903082717_AddInvoiceIntelligence";
        const string dashboardMigration = "20260903105346_AddProjectFinanceDashboardIndexes";

        await migrator.MigrateAsync(invoiceMigration);
        Assert.IsTrue(await IndexExistsAsync(context, "IX_SalesInvoices_SalesContractId"));
        Assert.IsTrue(await IndexExistsAsync(context, "IX_PaymentAllocations_CostObjectId"));
        Assert.IsFalse(await IndexExistsAsync(context, "IX_SalesInvoices_SalesContractId_Status"));

        await migrator.MigrateAsync(dashboardMigration);
        Assert.IsTrue(await IndexExistsAsync(context, "IX_SalesInvoices_SalesContractId_Status"));
        Assert.IsTrue(await IndexExistsAsync(context, "IX_PaymentAllocations_CostObjectId_PaymentId"));
        Assert.IsFalse(await IndexExistsAsync(context, "IX_SalesInvoices_SalesContractId"));
        Assert.IsFalse(await IndexExistsAsync(context, "IX_PaymentAllocations_CostObjectId"));

        await migrator.MigrateAsync(invoiceMigration);
        Assert.IsTrue(await IndexExistsAsync(context, "IX_SalesInvoices_SalesContractId"));
        Assert.IsTrue(await IndexExistsAsync(context, "IX_PaymentAllocations_CostObjectId"));
        Assert.IsFalse(await IndexExistsAsync(context, "IX_SalesInvoices_SalesContractId_Status"));
    }

    [TestMethod]
    public async Task InvoiceIntelligenceMigrationUpgradesProtectsRawDataAndRollsBack()
    {
        await using var connection = new SqliteConnection("DataSource=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<SqliteContext>().UseSqlite(connection).Options;
        await using var context = new SqliteContext(options);
        var migrator = context.Database.GetService<IMigrator>();
        const string paymentMigration = "20260903011558_AddProjectBudgetPayments";
        const string invoiceMigration = "20260903082717_AddInvoiceIntelligence";

        await migrator.MigrateAsync(paymentMigration);
        Assert.IsTrue(await TableExistsAsync(context, "Payments"));
        Assert.IsFalse(await TableExistsAsync(context, "InvoiceDocuments"));
        await AddLegacyCompanyRoleColumnsAsync(context);
        await migrator.MigrateAsync(invoiceMigration);
        foreach (var table in new[] { "InvoiceDocuments", "DocumentProcessingJobs", "DocumentExtractions", "InvoiceAllocations" })
            Assert.IsTrue(await TableExistsAsync(context, table), $"Expected table {table} after upgrade.");

        var user = new User { Id = "migration-invoice-user", UserName = "migration-invoice-user", DisplayName = "Migration Invoice User", AvatarRelativePath = User.DefaultAvatarPath };
        var company = new CompanyEntity { CompanyName = "Migration Invoice Company", EntityCode = "MIGRATION-INVOICE", CanOwnProjects = true };
        var claim = new ExpenseClaim { ClaimNo = "EXP-MIGRATION-INVOICE", SubmitterId = user.Id, SubmitterDisplayName = user.DisplayName, CompanyEntity = company, Title = "Migration invoice", ClaimCurrency = "CNY" };
        var attachment = new Attachment { StoragePath = "business-attachments/migration-invoice-user/invoice.pdf", OriginalFileName = "invoice.pdf", Sha256 = new string('a', 64), UploadedById = user.Id };
        context.AddRange(user, company, attachment);
        await context.SaveChangesAsync();
        await InsertLegacyExpenseClaimAsync(context, claim);
        var documentId = Guid.NewGuid();
        var extractionId = Guid.NewGuid();
        await context.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO InvoiceDocuments
                (Id, ExpenseClaimId, PrimaryAttachmentId, FileSha256, Direction, DocumentType, ProcessingStatus,
                 VerificationStatus, DuplicateStatus, NormalizationVersion, Currency, CreationTime, UpdateTime, Version, AllocationVersion)
            VALUES
                ({documentId}, {claim.Id}, {attachment.Id}, {attachment.Sha256}, 0, 0, 0, 0, 0, 1, 'CNY', {DateTime.UtcNow}, {DateTime.UtcNow}, 0, 0)
            """);
        await context.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO DocumentExtractions (Id, InvoiceDocumentId, Revision, RawResponseJson, PlainText, CreationTime)
            VALUES ({extractionId}, {documentId}, 1, 'raw-json', 'raw', {DateTime.UtcNow})
            """);
        var extraction = new DocumentExtraction { Id = extractionId, InvoiceDocumentId = documentId, Revision = 1, RawResponseJson = "{}", PlainText = "raw" };
        await Assert.ThrowsExactlyAsync<SqliteException>(() =>
            context.Database.ExecuteSqlRawAsync("UPDATE DocumentExtractions SET PlainText = 'tampered' WHERE Id = {0}", extraction.Id));
        await Assert.ThrowsExactlyAsync<SqliteException>(() =>
            context.Database.ExecuteSqlRawAsync("DELETE FROM DocumentExtractions WHERE Id = {0}", extraction.Id));

        context.ChangeTracker.Clear();
        var trackedExtraction = new DocumentExtraction { Id = extraction.Id, InvoiceDocumentId = documentId, Revision = 1, RawResponseJson = "raw-json", PlainText = "raw" };
        context.Attach(trackedExtraction);
        context.DocumentExtractions.Remove(trackedExtraction);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => context.SaveChangesAsync());
        context.ChangeTracker.Clear();
        var trackedDocument = new InvoiceDocument { Id = documentId, ExpenseClaimId = claim.Id, PrimaryAttachmentId = attachment.Id, FileSha256 = attachment.Sha256, Currency = "CNY" };
        context.Attach(trackedDocument);
        context.InvoiceDocuments.Remove(trackedDocument);
        await Assert.ThrowsExactlyAsync<DbUpdateException>(() => context.SaveChangesAsync());
        context.ChangeTracker.Clear();
        await migrator.MigrateAsync(paymentMigration);
        Assert.IsTrue(await TableExistsAsync(context, "Payments"));
        Assert.IsTrue(await TableExistsAsync(context, "Receipts"));
        Assert.IsFalse(await TableExistsAsync(context, "InvoiceDocuments"));
    }

    [TestMethod]
    public async Task ProjectBudgetPaymentMigrationUpgradesAndRollsBackFromReceiptBaseline()
    {
        await using var connection = new SqliteConnection("DataSource=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<SqliteContext>().UseSqlite(connection).Options;
        await using var context = new SqliteContext(options);
        var migrator = context.Database.GetService<IMigrator>();
        const string receiptMigration = "20260902123140_AddReceiptAllocation";
        const string paymentMigration = "20260903011558_AddProjectBudgetPayments";

        await migrator.MigrateAsync(receiptMigration);
        Assert.IsTrue(await TableExistsAsync(context, "Receipts"));
        Assert.IsFalse(await TableExistsAsync(context, "Payments"));

        await migrator.MigrateAsync(paymentMigration);
        foreach (var table in new[]
                 {
                     "ProjectBudgets", "ProjectBudgetCommitments", "ProjectCosts",
                     "Payments", "PaymentAllocations", "PaymentApprovalTasks"
                 })
        {
            Assert.IsTrue(await TableExistsAsync(context, table), $"Expected table {table} after upgrade.");
        }

        await migrator.MigrateAsync(receiptMigration);
        Assert.IsTrue(await TableExistsAsync(context, "Receipts"));
        Assert.IsTrue(await TableExistsAsync(context, "ReceiptAllocations"));
        Assert.IsFalse(await TableExistsAsync(context, "Payments"));
        Assert.IsFalse(await TableExistsAsync(context, "ProjectBudgets"));
    }

    [TestMethod]
    public async Task DeletingLegacyContractArchiveClearsSalesContractLink()
    {
        await using var connection = new SqliteConnection("DataSource=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<SqliteContext>().UseSqlite(connection).Options;
        await using var context = new SqliteContext(options);
        await context.Database.MigrateAsync();

        var user = new User { Id = "billing-archive-user", UserName = "billing-archive-user", DisplayName = "Archive User", AvatarRelativePath = User.DefaultAvatarPath };
        var company = new CompanyEntity { CompanyName = "Archive Seller", EntityCode = "ARCHIVE-SELLER", CanOwnProjects = true };
        var customer = new Customer { Code = "ARCHIVE-CUSTOMER", LegalName = "Archive Customer", CompanyEntity = new CompanyEntity { CompanyName = "Test Customer Company", EntityCode = $"TEST-CUSTOMER-{Guid.NewGuid():N}", CustomerCode = $"TEST-CUSTOMER-{Guid.NewGuid():N}", CanBeCustomer = true, IsActive = true } };
        var project = new Project { Code = "PRJ-ARCHIVE", Name = "Archive Project", Type = ProjectType.Internal, Status = ProjectStatus.Active, Customer = customer, OwningCompanyEntity = company, ManagerId = user.Id };
        var archive = new Contract { Name = "Legacy Archive", FilePath = "legacy.pdf", Status = ContractStatus.Active };
        var salesContract = new SalesContract { ContractNo = "SC-ARCHIVE", Name = "Sales Contract", Project = project, SellerCompanyEntity = company, Customer = customer, ArchiveContract = archive, Currency = "CNY", ContractAmount = 100m };
        context.AddRange(user, salesContract);
        await context.SaveChangesAsync();

        context.Contracts.Remove(archive);
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();

        Assert.IsNull((await context.SalesContracts.FindAsync(salesContract.Id))?.ArchiveContractId);
    }

    [TestMethod]
    public async Task ExpenseClaimMigrationPreservesNumericAttachmentOwnerIds()
    {
        await using var connection = new SqliteConnection("DataSource=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<SqliteContext>().UseSqlite(connection).Options;
        await using var context = new SqliteContext(options);
        var migrator = context.Database.GetService<IMigrator>();
        await migrator.MigrateAsync("20260902041134_AddDocumentAuditFoundation");

        var attachmentId = Guid.NewGuid();
        await context.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO Attachments
                (Id, StorageArea, StoragePath, OriginalFileName, ContentType, Size, Sha256, ScanStatus, CreatedAt, Version)
            VALUES
                ({attachmentId}, 1, 'business-attachments/legacy/file.pdf', 'file.pdf', 'application/pdf', 1, {new string('a', 64)}, 0, {DateTime.UtcNow}, 0)
            """);
        await context.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO AttachmentLinks
                (AttachmentId, OwnerType, OwnerId, Category, CreatedAt)
            VALUES
                ({attachmentId}, 0, 42, 0, {DateTime.UtcNow})
            """);

        await migrator.MigrateAsync();
        context.ChangeTracker.Clear();

        var ownerId = await context.AttachmentLinks.Select(link => link.OwnerId).SingleAsync();
        Assert.AreEqual("42", ownerId);
    }

    [TestMethod]
    public async Task AuditEntryMigrationCreatesAppendOnlyDatabaseTriggers()
    {
        await using var connection = new SqliteConnection("DataSource=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<SqliteContext>()
            .UseSqlite(connection)
            .Options;
        await using var context = new SqliteContext(options);
        await context.Database.MigrateAsync();

        var audit = new AuditEntry
        {
            TargetType = "Project",
            TargetId = "PRJ-TRIGGER",
            Action = "Created"
        };
        context.AuditEntries.Add(audit);
        await context.SaveChangesAsync();

        await Assert.ThrowsExactlyAsync<SqliteException>(() =>
            context.Database.ExecuteSqlRawAsync("UPDATE AuditEntries SET Action = 'Tampered' WHERE Id = {0}", audit.Id));
        await Assert.ThrowsExactlyAsync<SqliteException>(() =>
            context.Database.ExecuteSqlRawAsync("DELETE FROM AuditEntries WHERE Id = {0}", audit.Id));
    }

    [TestMethod]
    public async Task ProjectFoundationMigrationPreservesExistingRequirements()
    {
        await using var connection = new SqliteConnection("DataSource=:memory:");
        await connection.OpenAsync();

        var options = new DbContextOptionsBuilder<SqliteContext>()
            .UseSqlite(connection)
            .Options;
        await using var context = new SqliteContext(options);
        var migrator = context.Database.GetService<IMigrator>();
        await migrator.MigrateAsync("20260831174737_AddCnameDomainAliases");

        var submitter = new User
        {
            Id = "legacy-requirement-owner",
            UserName = "legacy-requirement-owner",
            DisplayName = "Legacy Requirement Owner",
            AvatarRelativePath = User.DefaultAvatarPath
        };
        context.Users.Add(submitter);
        await context.SaveChangesAsync();

        var now = DateTime.UtcNow;
        await context.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO Requirements (Title, Content, Status, CreationTime, UpdateTime, SubmitterId)
            VALUES ('Legacy project requirement', '# Existing content', 1, {now}, {now}, {submitter.Id})
            """);

        await migrator.MigrateAsync();
        context.ChangeTracker.Clear();

        var requirement = await context.Requirements.SingleAsync(item => item.Title == "Legacy project requirement");
        Assert.AreEqual("# Existing content", requirement.Content);
        Assert.AreEqual(submitter.Id, requirement.SubmitterId);
        Assert.IsNull(requirement.ProjectId);
        Assert.IsNull(requirement.ConvertedAt);
        Assert.IsNull(requirement.ConvertedById);
    }

    [TestMethod]
    public async Task RemovingAudioViewScopesPreservesAudioDataAndExplicitShares()
    {
        await using var connection = new SqliteConnection("DataSource=:memory:");
        await connection.OpenAsync();

        var options = new DbContextOptionsBuilder<SqliteContext>()
            .UseSqlite(connection)
            .Options;
        await using var context = new SqliteContext(options);
        var migrator = context.Database.GetService<IMigrator>();
        await migrator.MigrateAsync("20260728071918_DropRenderedHtml");

        var owner = new User
        {
            Id = "audio-owner",
            UserName = "audio-owner",
            DisplayName = "Audio Owner",
            AvatarRelativePath = User.DefaultAvatarPath
        };
        var sharedUser = new User
        {
            Id = "shared-user",
            UserName = "shared-user",
            DisplayName = "Shared User",
            AvatarRelativePath = User.DefaultAvatarPath
        };
        context.Users.AddRange(owner, sharedUser);
        await context.SaveChangesAsync();

        var createTime = DateTime.UtcNow;
        await context.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO Audios
                (Id, Name, FilePath, AsrAttemptCount, EmptyResultCount, LastAsrAttemptTime, CreateTime, OwnerId, AudienceDepartment, ViewScope)
            VALUES
                (1001, 'Legacy public audio', 'audio/public.mp3', 0, 0, NULL, {createTime}, {owner.Id}, NULL, 2),
                (1002, 'Legacy department audio', 'audio/department.mp3', 0, 0, NULL, {createTime}, {owner.Id}, 'Engineering', 1)
            """);

        await context.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO AudioAsrResults (AudioId, PlainText, CreateTime)
            VALUES
                (1001, 'Public transcript', {createTime}),
                (1002, 'Department transcript', {createTime})
            """);
        context.AudioShares.Add(new AudioShare
        {
            AudioId = 1002,
            SharedWithUserId = sharedUser.Id,
            Permission = SharePermission.ReadOnly
        });
        await context.SaveChangesAsync();

        context.ChangeTracker.Clear();
        await migrator.MigrateAsync();
        context.ChangeTracker.Clear();

        var audios = await context.Audios
            .Where(audio => audio.Id == 1001 || audio.Id == 1002)
            .Include(audio => audio.AsrResult)
            .Include(audio => audio.AudioShares)
            .OrderBy(audio => audio.Id)
            .ToListAsync();

        Assert.HasCount(2, audios);
        Assert.AreEqual("Public transcript", audios[0].AsrResult?.PlainText);
        Assert.IsNull(audios[0].AsrResult?.MeetingMinutesMarkdown);
        Assert.AreEqual(0, audios[0].AsrResult?.MeetingMinutesAttemptCount);
        Assert.IsEmpty(audios[0].AudioShares);
        Assert.AreEqual("Department transcript", audios[1].AsrResult?.PlainText);
        Assert.IsNull(audios[1].AsrResult?.MeetingMinutesMarkdown);
        Assert.AreEqual(0, audios[1].AsrResult?.MeetingMinutesAttemptCount);
        Assert.HasCount(1, audios[1].AudioShares);
        Assert.AreEqual(sharedUser.Id, audios[1].AudioShares[0].SharedWithUserId);
        Assert.AreEqual(SharePermission.ReadOnly, audios[1].AudioShares[0].Permission);
    }

    [TestMethod]
    public async Task AudioMediaProcessingMigrationPreservesSharedLegacyFilePaths()
    {
        await using var connection = new SqliteConnection("DataSource=:memory:");
        await connection.OpenAsync();

        var options = new DbContextOptionsBuilder<SqliteContext>()
            .UseSqlite(connection)
            .Options;
        await using var context = new SqliteContext(options);
        var migrator = context.Database.GetService<IMigrator>();
        await migrator.MigrateAsync("20260804114043_AddTrademarkImageToIntangibleAssets");

        var createTime = DateTime.UtcNow;
        await context.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO Audios
                (Id, Name, FilePath, AsrAttemptCount, EmptyResultCount, CreateTime)
            VALUES
                (2001, 'Shared legacy audio one', 'audio/shared-legacy.mp3', 0, 0, {createTime}),
                (2002, 'Shared legacy audio two', 'audio/shared-legacy.mp3', 0, 0, {createTime})
            """);

        await migrator.MigrateAsync();
        context.ChangeTracker.Clear();

        var sharedPaths = await context.Audios
            .Where(audio => audio.Id == 2001 || audio.Id == 2002)
            .Select(audio => audio.FilePath)
            .ToListAsync();
        Assert.HasCount(2, sharedPaths);
        Assert.IsTrue(sharedPaths.All(path => path == "audio/shared-legacy.mp3"));
    }

    [TestMethod]
    public async Task LegacyFinanceMigrationUpgradesFromP6PreservesLegacyRowsAndRollsBack()
    {
        await using var connection = new SqliteConnection("DataSource=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<SqliteContext>().UseSqlite(connection).Options;
        await using var context = new SqliteContext(options);
        var migrator = context.Database.GetService<IMigrator>();
        const string p6Migration = "20260903195053_AddAdvancedExpenseInvoiceRules";
        const string p7Migration = "20260904023327_AddLegacyFinanceMigrationCutover";
        const string p7HardeningMigration = "20260904122318_HardenLegacyFinanceCutoverP7";
        await migrator.MigrateAsync(p6Migration);
        await context.Database.ExecuteSqlRawAsync("""
            INSERT INTO AspNetUsers
                (Id, UserName, NormalizedUserName, DisplayName, AvatarRelativePath, EmailConfirmed, PhoneNumberConfirmed,
                 TwoFactorEnabled, LockoutEnabled, AccessFailedCount, BaseSalary, CreationTime)
            VALUES
                ('p7-user', 'p7-user', 'P7-USER', 'P7 User', 'avatars/default-avatar.jpg', 0, 0, 0, 0, 0, 0, '2026-09-01')
            """);
        await context.Database.ExecuteSqlRawAsync("""
            INSERT INTO Reimbursements
                (SubmitterId, ExpenseTime, SubmittedAt, Purpose, Amount, Currency, Category, Status)
            VALUES
                ('p7-user', '2026-09-01', '2026-09-01', 'P7 legacy reimbursement', 12.34, 'CNY', 'Travel', 1)
            """);
        await context.Database.ExecuteSqlRawAsync("""
            INSERT INTO CompanyEntities
                (CompanyName, EntityCode, BaseCurrency, CreateLedger, CreationTime, UpdateTime)
            VALUES
                ('P7 Company', 'P7-COMPANY', 'CNY', 0, '2026-09-01', '2026-09-01')
            """);
        await context.Database.ExecuteSqlRawAsync("""
            INSERT INTO CollectionChannels
                (PayerId, PayeeId, ReferenceAmount, Currency, PaymentMethod, StartBillingDate, FirstPaymentDate,
                 IsRecurring, RecurringPeriod, Status, CreateTime)
            VALUES
                ((SELECT Id FROM CompanyEntities WHERE EntityCode='P7-COMPANY'),
                 (SELECT Id FROM CompanyEntities WHERE EntityCode='P7-COMPANY'), 1000, 'CNY', 'Bank',
                 '2026-09-01', '2026-09-01', 1, 0, 0, '2026-09-01')
            """);
        await context.Database.ExecuteSqlRawAsync("""
            INSERT INTO CollectionRecords
                (ChannelId, ExpectedAmount, ActualAmount, DueDate, Status, CreateTime)
            VALUES
                ((SELECT Id FROM CollectionChannels ORDER BY Id DESC LIMIT 1), 1000, 0, '2026-09-30', 0, '2026-09-01')
            """);

        await migrator.MigrateAsync(p7Migration);
        foreach (var table in new[] { "LegacyMigrationBatches", "LegacyMigrationRecords", "LegacyMigrationFailures", "LegacyAttachmentRegistrations" })
            Assert.IsTrue(await TableExistsAsync(context, table), $"Expected P7 table {table}.");
        var safeSummaryType = await context.Database.SqlQueryRaw<string>("SELECT type AS Value FROM pragma_table_info('LegacyMigrationBatches') WHERE name='SafeConfigSummaryJson'").SingleAsync();
        Assert.AreEqual("TEXT", safeSummaryType);
        var largeSummary = new string('x', 100_000);
        await context.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO LegacyMigrationBatches
                (Id, SourceKind, Mode, Status, ProcessedCount, SucceededCount, SkippedCount, FailedCount, WarningCount,
                 OperatorId, OperatorDisplayName, MappingVersion, ConfigHash, EvidenceConfigHash, SafeConfigSummaryJson,
                 CreationTime, UpdateTime, Version)
            VALUES
                ({Guid.NewGuid()}, 0, 0, 0, 0, 0, 0, 0, 0, 'p7-user', 'P7 User', 'p7-large',
                 {new string('a', 64)}, {new string('b', 64)}, {largeSummary}, '2026-09-01', '2026-09-01', 0)
            """);
        Assert.AreEqual(100_000L, await context.Database.SqlQueryRaw<long>("SELECT length(SafeConfigSummaryJson) AS Value FROM LegacyMigrationBatches WHERE MappingVersion='p7-large'").SingleAsync());
        foreach (var table in new[] { "ExpenseClaims", "Receivables", "Receipts" })
        {
            Assert.IsTrue(await ColumnExistsAsync(context, table, "LegacySource"));
            Assert.IsTrue(await ColumnExistsAsync(context, table, "LegacyId"));
        }
        Assert.AreEqual(1L, await context.Database.SqlQueryRaw<long>("SELECT COUNT(*) AS Value FROM Reimbursements WHERE Purpose='P7 legacy reimbursement'").SingleAsync());
        Assert.AreEqual(1L, await context.Database.SqlQueryRaw<long>("SELECT COUNT(*) AS Value FROM CollectionRecords").SingleAsync());

        await migrator.MigrateAsync(p7HardeningMigration);
        Assert.IsTrue(await TableExistsAsync(context, "LegacyCutoverMarkers"));
        Assert.IsTrue(await ColumnExistsAsync(context, "LegacyMigrationBatches", "ExecutionLease"));
        Assert.IsTrue(await ColumnExistsAsync(context, "LegacyMigrationRecords", "SupersededByRecordId"));
        Assert.IsTrue(await ColumnExistsAsync(context, "LegacyMigrationFailures", "ResolvedAt"));

        await migrator.MigrateAsync(p6Migration);
        Assert.IsFalse(await TableExistsAsync(context, "LegacyMigrationBatches"));
        Assert.IsFalse(await ColumnExistsAsync(context, "ExpenseClaims", "LegacySource"));
        Assert.IsFalse(await ColumnExistsAsync(context, "Receivables", "LegacyId"));
        Assert.AreEqual(1L, await context.Database.SqlQueryRaw<long>("SELECT COUNT(*) AS Value FROM Reimbursements WHERE Purpose='P7 legacy reimbursement'").SingleAsync());
        Assert.AreEqual(1L, await context.Database.SqlQueryRaw<long>("SELECT COUNT(*) AS Value FROM CollectionRecords").SingleAsync());
    }

    [TestMethod]
    public async Task ControlledCurrencyMigrationSeedsBackfillsAndRollsBack()
    {
        await using var connection = new SqliteConnection("DataSource=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<SqliteContext>().UseSqlite(connection).Options;
        await using var context = new SqliteContext(options);
        var migrator = context.Database.GetService<IMigrator>();
        const string baseline = "20260905040540_UnifiedCompanyCustomerMaster";
        const string currencyMigration = "20260905105422_AddControlledCurrencyMaster";
        await migrator.MigrateAsync(baseline);
        var now = DateTime.UtcNow;
        await context.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO CompanyEntities (CompanyName, EntityCode, BaseCurrency, CreateLedger, CreationTime, UpdateTime, CanBeCustomer, CanOwnProjects, IsActive)
            VALUES ('Currency migration', 'FX-MIGRATION', 'AUD', 0, {now}, {now}, 0, 1, 1),
                   ('Invalid dollar migration', 'FX-INVALID-DOLLAR', ' US$ ', 0, {now}, {now}, 0, 1, 1),
                   ('Invalid Unicode migration', 'FX-INVALID-UNICODE', 'RMB 元', 0, {now}, {now}, 0, 1, 1)
            """);

        await migrator.MigrateAsync(currencyMigration);
        Assert.IsTrue(await TableExistsAsync(context, "CurrencyDefinitions"));
        Assert.IsTrue(await TableExistsAsync(context, "ExchangeRateDefinitions"));
        var codes = await context.CurrencyDefinitions.OrderBy(currency => currency.Code).Select(currency => currency.Code).ToListAsync();
        CollectionAssert.IsSubsetOf(new[] { "CNY", "USD", "HKD", "EUR", "GBP", "JPY", "AUD" }, codes);
        Assert.IsTrue((await context.CurrencyDefinitions.SingleAsync(currency => currency.Code == "AUD")).IsActive);
        Assert.IsFalse(codes.Contains("US$") || codes.Contains("RMB 元"));
        Assert.AreEqual(" US$ ", await context.CompanyEntities
            .Where(company => company.EntityCode == "FX-INVALID-DOLLAR")
            .Select(company => company.BaseCurrency).SingleAsync());
        Assert.AreEqual("RMB 元", await context.CompanyEntities
            .Where(company => company.EntityCode == "FX-INVALID-UNICODE")
            .Select(company => company.BaseCurrency).SingleAsync());

        await migrator.MigrateAsync(baseline);
        Assert.IsFalse(await TableExistsAsync(context, "ExchangeRateDefinitions"));
        Assert.IsFalse(await TableExistsAsync(context, "CurrencyDefinitions"));
    }

    private static async Task AddLegacyCompanyRoleColumnsAsync(SqliteContext context)
    {
        if (!await ColumnExistsAsync(context, "CompanyEntities", "CanBeCustomer"))
        {
            await context.Database.ExecuteSqlRawAsync("ALTER TABLE CompanyEntities ADD COLUMN CanBeCustomer INTEGER NOT NULL DEFAULT 0");
            await context.Database.ExecuteSqlRawAsync("ALTER TABLE CompanyEntities ADD COLUMN CanOwnProjects INTEGER NOT NULL DEFAULT 0");
            await context.Database.ExecuteSqlRawAsync("ALTER TABLE CompanyEntities ADD COLUMN CustomerCode TEXT NULL");
            await context.Database.ExecuteSqlRawAsync("ALTER TABLE CompanyEntities ADD COLUMN IsActive INTEGER NOT NULL DEFAULT 1");
        }
    }

    private static Task InsertLegacyExpenseClaimAsync(SqliteContext context, ExpenseClaim claim) =>
        context.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO ExpenseClaims
                (Id, ClaimNo, SubmitterId, SubmitterDisplayName, CompanyEntityId, Title, ClaimCurrency,
                 BusinessStatus, ApprovalStatus, InvoiceComplianceStatus, PaymentStatus,
                 CreationTime, UpdateTime, Version)
            VALUES
                ({claim.Id}, {claim.ClaimNo}, {claim.SubmitterId}, {claim.SubmitterDisplayName}, {claim.CompanyEntity!.Id},
                 {claim.Title}, {claim.ClaimCurrency}, 0, 0, 0, 0, {DateTime.UtcNow}, {DateTime.UtcNow}, 0)
            """);

    private static async Task<bool> ColumnExistsAsync(SqliteContext context, string tableName, string columnName)
    {
        await using var command = context.Database.GetDbConnection().CreateCommand();
        command.CommandText = $"PRAGMA table_info(\"{tableName.Replace("\"", "\"\"")}\")";
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
            if (string.Equals(reader.GetString(1), columnName, StringComparison.Ordinal)) return true;
        return false;
    }

    private static async Task<bool> IndexExistsAsync(SqliteContext context, string indexName)
    {
        await using var command = context.Database.GetDbConnection().CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type = 'index' AND name = $name";
        var parameter = command.CreateParameter();
        parameter.ParameterName = "$name";
        parameter.Value = indexName;
        command.Parameters.Add(parameter);
        return Convert.ToInt64(await command.ExecuteScalarAsync()) == 1;
    }

    private static async Task<bool> TableExistsAsync(SqliteContext context, string tableName)
    {
        await using var command = context.Database.GetDbConnection().CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = $name";
        var parameter = command.CreateParameter();
        parameter.ParameterName = "$name";
        parameter.Value = tableName;
        command.Parameters.Add(parameter);
        return Convert.ToInt64(await command.ExecuteScalarAsync()) == 1;
    }
}
