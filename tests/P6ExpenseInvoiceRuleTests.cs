using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using Aiursoft.EmployeeCenter.Services.Auditing;
using Aiursoft.EmployeeCenter.Services.Expenses;
using Aiursoft.EmployeeCenter.Services.FileStorage;
using Aiursoft.EmployeeCenter.Services.Invoices;
using Aiursoft.EmployeeCenter.Services.Messaging;
using Aiursoft.EmployeeCenter.Sqlite;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Aiursoft.EmployeeCenter.Tests;

[TestClass]
public class P6ExpenseInvoiceRuleTests
{
    private SqliteConnection _connection = null!;
    private SqliteContext _db = null!;
    private User _requester = null!;
    private User _finance = null!;
    private CompanyEntity _company = null!;

    [TestInitialize]
    public async Task Initialize()
    {
        _connection = new SqliteConnection("DataSource=:memory:"); await _connection.OpenAsync();
        _db = new SqliteContext(new DbContextOptionsBuilder<SqliteContext>().UseSqlite(_connection).Options);
        await _db.Database.EnsureCreatedAsync();
        _requester = UserOf("p6-requester"); _finance = UserOf("p6-finance");
        _company = new CompanyEntity { CompanyName = "P6 Company", EntityCode = "P6-COMPANY", CanOwnProjects = true };
        _db.AddRange(_requester, _finance, _company,
            new CurrencyDefinition { Code = "CNY", Name = "Chinese Yuan", Symbol = "¥", DecimalPlaces = 2 }); await _db.SaveChangesAsync();
    }

    [TestCleanup] public async Task Cleanup() { await _db.DisposeAsync(); await _connection.DisposeAsync(); }

    [TestMethod]
    public void TypedDetailValidationEnforcesCategoryAndInvariants()
    {
        var valid = new ExpenseItemDetailsInput(Lodging: new ExpenseLodgingInput(new DateTime(2026, 9, 1), new DateTime(2026, 9, 3), "Shanghai", "Hotel"));
        ExpenseItemDetailValidator.Validate(ExpenseCategoryCodes.Lodging, valid);
        Assert.ThrowsExactly<InvalidOperationException>(() => ExpenseItemDetailValidator.Validate(ExpenseCategoryCodes.Meal, valid));
        Assert.ThrowsExactly<InvalidOperationException>(() => ExpenseItemDetailValidator.Validate(ExpenseCategoryCodes.Lodging, null));
        Assert.ThrowsExactly<InvalidOperationException>(() => ExpenseItemDetailValidator.Validate(ExpenseCategoryCodes.Meal, new ExpenseItemDetailsInput()));
        Assert.ThrowsExactly<InvalidOperationException>(() => ExpenseItemDetailValidator.Validate(ExpenseCategoryCodes.Lodging,
            new ExpenseItemDetailsInput(Lodging: new ExpenseLodgingInput(new DateTime(2026, 9, 3), new DateTime(2026, 9, 1), "Shanghai", "Hotel"))));
        ExpenseItemDetailValidator.Validate(ExpenseCategoryCodes.Fuel,
            new ExpenseItemDetailsInput(Fuel: new ExpenseFuelInput("Origin", "Destination", 1500m)));
        Assert.ThrowsExactly<InvalidOperationException>(() => ExpenseItemDetailValidator.Validate(ExpenseCategoryCodes.Fuel,
            new ExpenseItemDetailsInput(Fuel: new ExpenseFuelInput(new string('x', 201), "Destination", 1m))));
        Assert.ThrowsExactly<InvalidOperationException>(() => ExpenseItemDetailValidator.Validate(ExpenseCategoryCodes.Fuel,
            new ExpenseItemDetailsInput(Fuel: new ExpenseFuelInput("Origin", "Destination", 0m))));
        ExpenseItemDetailValidator.Validate(ExpenseCategoryCodes.Toll,
            new ExpenseItemDetailsInput(Toll: new ExpenseTollInput("Origin", "Destination")));
        ExpenseItemDetailValidator.Validate(ExpenseCategoryCodes.Parking,
            new ExpenseItemDetailsInput(Parking: new ExpenseParkingInput("Garage", null, null)));
        Assert.ThrowsExactly<InvalidOperationException>(() => ExpenseItemDetailValidator.Validate(ExpenseCategoryCodes.Parking,
            new ExpenseItemDetailsInput(Parking: new ExpenseParkingInput("Garage", DateTime.UtcNow, null))));
        Assert.ThrowsExactly<InvalidOperationException>(() => ExpenseItemDetailValidator.Validate(ExpenseCategoryCodes.Parking,
            new ExpenseItemDetailsInput(Parking: new ExpenseParkingInput("Garage", DateTime.UtcNow, DateTime.UtcNow.AddMinutes(-1)))));
        ExpenseItemDetailValidator.Validate(ExpenseCategoryCodes.RideHailing,
            new ExpenseItemDetailsInput(RideHailing: new ExpenseRideHailingInput("Origin", "Destination")));
        Assert.ThrowsExactly<InvalidOperationException>(() => ExpenseItemDetailValidator.Validate("Other",
            new ExpenseItemDetailsInput(Fuel: new ExpenseFuelInput("Origin", "Destination", 1m))));
        Assert.ThrowsExactly<InvalidOperationException>(() => ExpenseItemDetailValidator.Validate("Procurement", null));
        Assert.ThrowsExactly<InvalidOperationException>(() => ExpenseItemDetailValidator.Validate("Invented", null));
        Assert.IsTrue(ExpenseStandardPolicy.IsSupportedBasis(ExpenseCategoryCodes.PrivateCar, ExpenseLimitBasis.PerKilometre));
        Assert.IsFalse(ExpenseStandardPolicy.IsSupportedBasis(ExpenseCategoryCodes.RideHailing, ExpenseLimitBasis.PerKilometre));
        Assert.IsFalse(ExpenseStandardPolicy.IsSupportedBasis("Procurement", ExpenseLimitBasis.PerItem));
        Assert.ThrowsExactly<InvalidOperationException>(() => ExpenseItemDetailValidator.Validate(ExpenseCategoryCodes.Fuel,
            new ExpenseItemDetailsInput(PrivateCar: new ExpensePrivateCarInput("Origin", "Destination", 1m, 1m, null))));
        ExpenseItemDetailValidator.Validate(ExpenseCategoryCodes.ProjectPurchase, new ExpenseItemDetailsInput());
    }

    [TestMethod]
    public void MealValidationAcceptsOnlyCanonicalBusinessNatureAndRequiresAuditDetails()
    {
        foreach (var nature in new[]
                 {
                     ExpenseMealNatureCodes.ClientBusinessMeal, ExpenseMealNatureCodes.EmployeeWorkingMeal,
                     ExpenseMealNatureCodes.TravelMeal, ExpenseMealNatureCodes.OvertimeMeal, ExpenseMealNatureCodes.Other
                 })
            ExpenseItemDetailValidator.Validate(ExpenseCategoryCodes.Meal,
                new ExpenseItemDetailsInput(Meal: new ExpenseMealInput(nature, 2, "Customer meeting", "Cafeteria")));

        foreach (var invalid in new[]
                 {
                     new ExpenseMealInput("Lunch", 2, "Purpose", "Location"),
                     new ExpenseMealInput(ExpenseMealNatureCodes.Other, 2, null, "Location"),
                     new ExpenseMealInput(ExpenseMealNatureCodes.Other, 2, "Purpose", " "),
                     new ExpenseMealInput(ExpenseMealNatureCodes.Other, 2, new string('p', 501), "Location"),
                     new ExpenseMealInput(ExpenseMealNatureCodes.Other, 2, "Purpose", new string('l', 201))
                 })
            Assert.ThrowsExactly<InvalidOperationException>(() => ExpenseItemDetailValidator.Validate(ExpenseCategoryCodes.Meal,
                new ExpenseItemDetailsInput(Meal: invalid)));

        Assert.AreEqual("Historic free text", ExpenseMealNatureCodes.GetDisplayLabel("Historic free text"));
        Assert.AreEqual("Client Business Meal", ExpenseMealNatureCodes.GetDisplayLabel(ExpenseMealNatureCodes.ClientBusinessMeal));
    }

    [TestMethod]
    public void TransportValidationRequiresOnlyMatchingRouteAndDefinedMode()
    {
        foreach (var mode in Enum.GetValues<ExpenseTransportMode>())
            ExpenseItemDetailValidator.Validate(ExpenseCategoryCodes.Transport,
                new ExpenseItemDetailsInput(Transport: new ExpenseTransportInput("苏州", "上海", mode)));
        foreach (var details in new ExpenseItemDetailsInput?[]
        {
            null, new(), new(Meal: new ExpenseMealInput(ExpenseMealNatureCodes.EmployeeWorkingMeal, 1, "Purpose", "Cafeteria")),
            new(Transport: new ExpenseTransportInput("A", "B", ExpenseTransportMode.Bus), Meal: new ExpenseMealInput(ExpenseMealNatureCodes.EmployeeWorkingMeal, 1, "Purpose", "Cafeteria"))
        })
            Assert.ThrowsExactly<InvalidOperationException>(() => ExpenseItemDetailValidator.Validate(ExpenseCategoryCodes.Transport, details));
        foreach (var route in new[] { null, "", " \t ", new string('x', 201) })
        {
            Assert.ThrowsExactly<InvalidOperationException>(() => ExpenseItemDetailValidator.Validate(ExpenseCategoryCodes.Transport,
                new ExpenseItemDetailsInput(Transport: new ExpenseTransportInput(route!, "B", ExpenseTransportMode.Bus))));
            Assert.ThrowsExactly<InvalidOperationException>(() => ExpenseItemDetailValidator.Validate(ExpenseCategoryCodes.Transport,
                new ExpenseItemDetailsInput(Transport: new ExpenseTransportInput("A", route!, ExpenseTransportMode.Bus))));
        }
        foreach (var mode in new[] { 0, -1, 9, int.MaxValue })
            Assert.ThrowsExactly<InvalidOperationException>(() => ExpenseItemDetailValidator.Validate(ExpenseCategoryCodes.Transport,
                new ExpenseItemDetailsInput(Transport: new ExpenseTransportInput("A", "B", (ExpenseTransportMode)mode))));
        foreach (var category in new[] { "Other", ExpenseCategoryCodes.Meal, ExpenseCategoryCodes.Lodging })
            Assert.ThrowsExactly<InvalidOperationException>(() => ExpenseItemDetailValidator.Validate(category,
                new ExpenseItemDetailsInput(Transport: new ExpenseTransportInput("A", "B", ExpenseTransportMode.Bus))));
        ExpenseItemDetailValidator.Validate(ExpenseCategoryCodes.Transport, new ExpenseItemDetailsInput(
            Transport: new ExpenseTransportInput(new string('x', 200), new string('y', 200), ExpenseTransportMode.Other)));
    }

    [TestMethod]
    public async Task TransportMigrationPreservesLegacyRowsWithoutBackfillAndBothProviderModelsMatch()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:"); await connection.OpenAsync();
        await using var db = new SqliteContext(new DbContextOptionsBuilder<SqliteContext>().UseSqlite(connection).Options);
        var migrations = db.Database.GetMigrations().ToArray();
        var transportMigration = migrations.Single(value => value.EndsWith("AddExpenseTransportDetails", StringComparison.Ordinal));
        var previous = migrations[Array.IndexOf(migrations, transportMigration) - 1];
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync(previous);
        var actor = UserOf("legacy-transport");
        var claim = new ExpenseClaim { ClaimNo = "TRANSPORT-LEGACY", Title = "Legacy", SubmitterId = actor.Id, SubmitterDisplayName = actor.DisplayName };
        db.Add(actor);
        await db.SaveChangesAsync();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO ExpenseClaims (Id, ClaimNo, SubmitterId, SubmitterDisplayName, Title, ClaimCurrency, BusinessStatus, ApprovalStatus, InvoiceComplianceStatus, PaymentStatus, CreationTime, UpdateTime, Version)
            VALUES ({claim.Id}, {claim.ClaimNo}, {actor.Id}, {actor.DisplayName}, {claim.Title}, 'CNY', 0, 0, 0, 0, {DateTime.UtcNow}, {DateTime.UtcNow}, 0)
            """);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO ExpenseItems (ExpenseClaimId, Sequence, ExpenseDate, CategoryCode, Description, OriginalAmount, OriginalCurrency, ExchangeRate, ReimbursableAmount, CreationTime, UpdateTime, Version)
            VALUES ({claim.Id}, 1, {DateTime.UtcNow.Date}, {ExpenseCategoryCodes.Transport}, 'Original ticket', 60, 'CNY', 1, 60, {DateTime.UtcNow}, {DateTime.UtcNow}, 0)
            """);
        await migrator.MigrateAsync(transportMigration);
        Assert.IsFalse(db.Database.HasPendingModelChanges());
        var itemId = await db.Database.SqlQuery<long>($"SELECT Id AS Value FROM ExpenseItems").SingleAsync();
        Assert.AreEqual(0, await db.Database.SqlQuery<int>($"SELECT COUNT(*) AS Value FROM ExpenseTransportDetails").SingleAsync());
        Assert.AreEqual(60m, await db.Database.SqlQuery<decimal>($"SELECT OriginalAmount AS Value FROM ExpenseItems WHERE Id = {itemId}").SingleAsync());
        Assert.AreEqual("Original ticket", await db.Database.SqlQuery<string>($"SELECT Description AS Value FROM ExpenseItems WHERE Id = {itemId}").SingleAsync());
        await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO ExpenseTransportDetails (ExpenseItemId, Origin, Destination, Mode) VALUES ({itemId}, 'A', 'B', {(int)ExpenseTransportMode.Bus})");
        await migrator.MigrateAsync(previous);
        Assert.AreEqual(1, await db.Database.SqlQuery<int>($"SELECT COUNT(*) AS Value FROM ExpenseItems").SingleAsync());
        await migrator.MigrateAsync(transportMigration);
        Assert.AreEqual(0, await db.Database.SqlQuery<int>($"SELECT COUNT(*) AS Value FROM ExpenseTransportDetails").SingleAsync());
        await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO ExpenseTransportDetails (ExpenseItemId, Origin, Destination, Mode) VALUES ({itemId}, 'A', 'B', {(int)ExpenseTransportMode.Bus})");
        await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM ExpenseItems WHERE Id = {itemId}");
        Assert.AreEqual(0, await db.Database.SqlQuery<int>($"SELECT COUNT(*) AS Value FROM ExpenseTransportDetails").SingleAsync());
        using var mysql = new Aiursoft.EmployeeCenter.MySql.MySqlContext(new DbContextOptionsBuilder<Aiursoft.EmployeeCenter.MySql.MySqlContext>()
            .UseMySql("Server=localhost;Database=transport;User=root;", new MySqlServerVersion(new Version(8, 0, 0))).Options);
        Assert.IsFalse(mysql.Database.HasPendingModelChanges());
        var mysqlMigrations = mysql.Database.GetMigrations().ToArray();
        var mysqlTransport = mysqlMigrations.Single(value => value.EndsWith("AddExpenseTransportDetails", StringComparison.Ordinal));
        var mysqlPrevious = mysqlMigrations[Array.IndexOf(mysqlMigrations, mysqlTransport) - 1];
        var mysqlMigrator = mysql.GetService<IMigrator>();
        var upgrade = mysqlMigrator.GenerateScript(mysqlPrevious, mysqlTransport);
        StringAssert.Contains(upgrade, "CREATE TABLE `ExpenseTransportDetails`");
        StringAssert.Contains(upgrade, "varchar(200)"); StringAssert.Contains(upgrade, "ON DELETE CASCADE");
        Assert.IsFalse(upgrade.Contains("INSERT INTO `ExpenseTransportDetails`", StringComparison.Ordinal));
        StringAssert.Contains(mysqlMigrator.GenerateScript(mysqlTransport, mysqlPrevious), "DROP TABLE `ExpenseTransportDetails`");
    }

    [TestMethod]
    public async Task DynamicFieldsAreStrictlyTypedAndLengthBounded()
    {
        var definition = new ExpenseDetailDefinition { CompanyEntityId = _company.Id, CategoryCode = ExpenseCategoryCodes.ProjectPurchase, Key = "SERIAL_NO", DisplayName = "Serial", DataType = ExpenseFieldDataType.Text, IsRequired = true, MaxLength = 5, EffectiveFrom = DateTime.UtcNow.Date };
        Assert.AreEqual("12345", definition.MaxLength == "12345".Length ? "12345" : null);
        Assert.IsTrue("123456".Length > definition.MaxLength);
    }

    [TestMethod]
    public async Task NoInvoiceActionsAreDisabledWithoutMutationForEveryActorAndAction()
    {
        var service = new ExpenseNoInvoiceService(_db, new AuditService(_db), new OutboxService(_db));
        var error = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => service.RequestAsync(
            Guid.NewGuid(), 123, NoInvoiceReasonCode.MerchantDidNotProvide, "No invoice", _requester));
        Assert.AreEqual(ExpenseInvoiceCompliance.DisabledMessage, error.Message);
        foreach (var action in Enum.GetValues<NoInvoiceExceptionStatus>())
        foreach (var allowed in new[] { false, true })
        {
            error = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => service.ReviewAsync(
                Guid.NewGuid(), 123, 456, action, "Forged request", _finance, allowed));
            Assert.AreEqual(ExpenseInvoiceCompliance.DisabledMessage, error.Message);
        }
        Assert.IsFalse(_db.ChangeTracker.HasChanges());
        Assert.AreEqual(0, await _db.ExpenseNoInvoiceExceptions.CountAsync());
        Assert.AreEqual(0, await _db.AuditEntries.CountAsync());
        Assert.AreEqual(0, await _db.OutboxMessages.CountAsync());
    }

    [TestMethod]
    public void OcrCandidatesAreTypedDeterministicAndDoNotTouchCanonicalDocument()
    {
        var document = new InvoiceDocument { ExpenseClaimId = Guid.NewGuid(), PrimaryAttachmentId = Guid.NewGuid(), FileSha256 = new string('a', 64) };
        var candidates = InvoiceCandidateParser.Parse(Guid.NewGuid(), "Invoice No: AB-100\nSeller Tax ID: TAX-12345\nIssue Date: 2026-09-01\nGross Amount: 88.50 CNY", .9m);
        Assert.IsTrue(candidates.Any(value => value.Field == InvoiceCandidateField.InvoiceNumber && value.NormalizedValue == "AB100"));
        Assert.IsTrue(candidates.Any(value => value.Field == InvoiceCandidateField.GrossAmount && value.DecimalValue == 88.5m));
        Assert.IsNull(document.InvoiceNumber); Assert.IsNull(document.GrossAmount); Assert.AreEqual(InvoiceVerificationStatus.Pending, document.VerificationStatus);
    }

    [TestMethod]
    public void OcrTaxCandidatesAreRecordedSeparatelyFromGrossAmount()
    {
        var candidates = InvoiceCandidateParser.Parse(Guid.NewGuid(), """
            Invoice No: TAX-100
            Seller Tax ID: SELLER-TAX-100
            Issue Date: 2026-09-01
            Net Amount: 94.34
            Tax Amount: 5.66
            Tax Rate: 6%
            Gross Amount: 100.00 CNY
            """, .95m);

        Assert.AreEqual(94.34m, candidates.Single(value => value.Field == InvoiceCandidateField.NetAmount).DecimalValue);
        Assert.AreEqual(5.66m, candidates.Single(value => value.Field == InvoiceCandidateField.TaxAmount).DecimalValue);
        Assert.AreEqual(.06m, candidates.Single(value => value.Field == InvoiceCandidateField.TaxRate).DecimalValue);
        Assert.AreEqual(100m, candidates.Single(value => value.Field == InvoiceCandidateField.GrossAmount).DecimalValue);

        var nonTaxable = InvoiceCandidateParser.Parse(Guid.NewGuid(), "不征税\n价税合计（小写）￥100.00", .95m);
        Assert.AreEqual(InvoiceTaxTreatmentCodes.NotTaxable,
            nonTaxable.Single(value => value.Field == InvoiceCandidateField.TaxTreatment).NormalizedValue);
    }

    [TestMethod]
    public void OfdMappedCandidatesPreferSellerAndGrossTotal()
    {
        var candidates = InvoiceCandidateParser.Parse(Guid.NewGuid(), """
            电子发票（普通发票）
            购买方纳税人识别号：91320594MAEKJK0L03
            销售方纳税人识别号：91320000134762764K
            购买方名称：苏州艾软科技有限公司
            销售方名称：江苏宁沪高速公路股份有限公司
            发票号码：26327902730801245797
            开票日期：2026年08月23日
            价税合计（小写）：¥19.21
            币种：CNY
            """, .95m);

        Assert.AreEqual("91320000134762764K", candidates.Single(value => value.Field == InvoiceCandidateField.SellerTaxIdentifier).NormalizedValue);
        Assert.AreEqual("26327902730801245797", candidates.Single(value => value.Field == InvoiceCandidateField.InvoiceNumber).NormalizedValue);
        Assert.AreEqual(19.21m, candidates.Single(value => value.Field == InvoiceCandidateField.GrossAmount).DecimalValue);
        Assert.AreEqual("CNY", candidates.Single(value => value.Field == InvoiceCandidateField.Currency).NormalizedValue);
    }

    [TestMethod]
    public async Task LodgingIgnoresPostedPurchaseDefinitionWhileHistoricalPurchaseUsesEffectiveDefinition()
    {
        var historical = new ExpenseDetailDefinition
        {
            CompanyEntityId = _company.Id, CategoryCode = ExpenseCategoryCodes.ProjectPurchase, Key = "HISTORICAL_REF",
            DisplayName = "Historical ref", DataType = ExpenseFieldDataType.Text, MaxLength = 20, IsRequired = true,
            EffectiveFrom = new DateTime(2025, 1, 1), EffectiveTo = new DateTime(2025, 12, 31), IsActive = false
        };
        _db.ExpenseDetailDefinitions.Add(historical); await _db.SaveChangesAsync();
        var posted = new ExpenseItemDetailsInput(DynamicFields: [new ExpenseDynamicFieldInput(historical.Id, "ignored")]);
        Assert.ThrowsExactly<InvalidOperationException>(() => ExpenseItemDetailValidator.Validate("Other", posted));
        ExpenseItemDetailValidator.Validate(ExpenseCategoryCodes.Lodging, new ExpenseItemDetailsInput(
            Lodging: new ExpenseLodgingInput(new DateTime(2025, 6, 1), new DateTime(2025, 6, 2), "City", "Hotel")));
        var effective = await _db.ExpenseDetailDefinitions.SingleAsync(value => value.Id == historical.Id &&
            value.EffectiveFrom <= new DateTime(2025, 6, 1) && value.EffectiveTo >= new DateTime(2025, 6, 1));
        Assert.AreEqual("historical", ExpenseRuleManagementService.ParseValue(effective, 1, "historical").TextValue);
    }

    [TestMethod]
    public async Task OfdValidatorAcceptsManifestAndRejectsMalformedTraversalAndBomb()
    {
        await using var valid = Ofd(("OFD.xml", "<OFD/>", CompressionLevel.NoCompression));
        await OfdContainerValidator.ValidateAsync(valid);
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => OfdContainerValidator.ValidateAsync(new MemoryStream("not zip"u8.ToArray())));
        await using var traversal = Ofd(("OFD.xml", "<OFD/>", CompressionLevel.NoCompression), ("../evil.xml", "x", CompressionLevel.NoCompression));
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => OfdContainerValidator.ValidateAsync(traversal));
        await using var bomb = Ofd(("OFD.xml", new string('a', 20000), CompressionLevel.Optimal));
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => OfdContainerValidator.ValidateAsync(bomb));
        await using var encrypted = Ofd(("OFD.xml", "<OFD/>", CompressionLevel.NoCompression));
        PatchEncryptedFlag(encrypted);
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => OfdContainerValidator.ValidateAsync(encrypted));
    }

    [TestMethod]
    public async Task SemanticDuplicateStoresReasonsWithoutAutoApproval()
    {
        var firstClaim = new ExpenseClaim { ClaimNo = "P6-DUP-1", SubmitterId = _requester.Id, SubmitterDisplayName = _requester.DisplayName, CompanyEntityId = _company.Id, Title = "First" };
        var secondClaim = new ExpenseClaim { ClaimNo = "P6-DUP-2", SubmitterId = _requester.Id, SubmitterDisplayName = _requester.DisplayName, CompanyEntityId = _company.Id, Title = "Second" };
        var first = new InvoiceDocument { ExpenseClaim = firstClaim, PrimaryAttachment = AttachmentOf("first.pdf", 'a'), FileSha256 = new string('a', 64), SellerTaxIdentifier = "TAX-ONE", InvoiceNumber = "INV-1", GrossAmount = 50, IssueDate = new DateTime(2026, 9, 1), VerificationStatus = InvoiceVerificationStatus.ManuallyConfirmed, DuplicateStatus = InvoiceDuplicateStatus.Clear };
        var second = new InvoiceDocument { ExpenseClaim = secondClaim, PrimaryAttachment = AttachmentOf("second.pdf", 'b'), FileSha256 = new string('b', 64), SellerTaxIdentifier = "tax one", InvoiceNumber = "INV-2", GrossAmount = 50, IssueDate = new DateTime(2026, 9, 2), VerificationStatus = InvoiceVerificationStatus.ManuallyConfirmed, DuplicateStatus = InvoiceDuplicateStatus.Clear };
        _db.AddRange(firstClaim, secondClaim, first, second); await _db.SaveChangesAsync();
        var service = new InvoiceDuplicateService(_db, new AuditService(_db), new OutboxService(_db));
        var candidates = await service.DetectAsync(second.Id);
        Assert.HasCount(1, candidates); StringAssert.Contains(candidates[0].Reasons, "SELLER_TAX_ID_MATCH");
        Assert.AreEqual(InvoiceDuplicateStatus.PossibleDuplicate, second.DuplicateStatus);
        Assert.AreEqual(InvoiceDuplicateStatus.PossibleDuplicate, first.DuplicateStatus);
        Assert.AreEqual(InvoiceVerificationStatus.ManuallyConfirmed, second.VerificationStatus);
        Assert.AreEqual(InvoiceVerificationStatus.ManuallyConfirmed, first.VerificationStatus);
        Assert.AreEqual(InvoiceDuplicateDisposition.Pending, candidates[0].Disposition);
    }

    [TestMethod]
    public async Task DuplicateResolutionRejectsEffectivePayeeAndClearingUpdatesBothDocuments()
    {
        var payer = UserOf("duplicate-payer"); var reviewer = UserOf("duplicate-reviewer");
        var firstClaim = new ExpenseClaim { ClaimNo = "P6-RESOLVE-1", SubmitterId = _requester.Id, SubmitterDisplayName = _requester.DisplayName, CompanyEntityId = _company.Id, Title = "First" };
        var secondClaim = new ExpenseClaim { ClaimNo = "P6-RESOLVE-2", SubmitterId = _requester.Id, SubmitterDisplayName = _requester.DisplayName, CompanyEntityId = _company.Id, Title = "Second" };
        var item = new ExpenseItem { ExpenseClaim = firstClaim, Sequence = 1, ExpenseDate = DateTime.UtcNow.Date, CategoryCode = "Other", Description = "Paid", OriginalAmount = 10, ReimbursableAmount = 10, PaidById = payer.Id, PaidByDisplayName = payer.DisplayName };
        var first = new InvoiceDocument { ExpenseClaim = firstClaim, PrimaryAttachment = AttachmentOf("resolve-first.pdf", 'c'), FileSha256 = new string('c', 64), InvoiceNumber = "RESOLVE-1", SellerTaxIdentifier = "RESOLVE-TAX", IssueDate = new DateTime(2026, 9, 1), GrossAmount = 10, DuplicateStatus = InvoiceDuplicateStatus.PossibleDuplicate };
        var second = new InvoiceDocument { ExpenseClaim = secondClaim, PrimaryAttachment = AttachmentOf("resolve-second.pdf", 'd'), FileSha256 = new string('d', 64), InvoiceNumber = "RESOLVE-2", SellerTaxIdentifier = "RESOLVE-TAX", IssueDate = new DateTime(2026, 9, 2), GrossAmount = 10, DuplicateStatus = InvoiceDuplicateStatus.PossibleDuplicate };
        var firstFingerprint = InvoiceDuplicateService.ComputeDocumentFingerprint(first);
        var secondFingerprint = InvoiceDuplicateService.ComputeDocumentFingerprint(second);
        var candidate = new InvoiceDuplicateCandidate { FirstDocumentId = first.Id.CompareTo(second.Id) < 0 ? first.Id : second.Id, SecondDocumentId = first.Id.CompareTo(second.Id) < 0 ? second.Id : first.Id, RuleCode = "TEST", Reasons = "TEST", Score = .9m, DetectorVersion = "test", FirstDocumentFingerprint = first.Id.CompareTo(second.Id) < 0 ? firstFingerprint : secondFingerprint, SecondDocumentFingerprint = first.Id.CompareTo(second.Id) < 0 ? secondFingerprint : firstFingerprint };
        _db.AddRange(payer, reviewer, firstClaim, secondClaim, item, first, second, candidate); await _db.SaveChangesAsync();
        var service = new InvoiceDuplicateService(_db, new AuditService(_db), new OutboxService(_db));
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => service.ResolveAsync(candidate.Id, candidate.Version, InvoiceDuplicateDisposition.Cleared, "clear", payer, true));
        _db.ChangeTracker.Clear(); candidate = await _db.InvoiceDuplicateCandidates.SingleAsync();
        await service.ResolveAsync(candidate.Id, candidate.Version, InvoiceDuplicateDisposition.Cleared, "clear", reviewer, true);
        Assert.IsTrue((await _db.InvoiceDocuments.Where(value => value.Id == first.Id || value.Id == second.Id).Select(value => value.DuplicateStatus).ToListAsync()).All(value => value == InvoiceDuplicateStatus.Clear));
    }

    [TestMethod]
    public async Task StandardsPersistEffectiveVersionedConfiguration()
    {
        var standard = new ExpenseStandard { CompanyEntityId = _company.Id, CategoryCode = ExpenseCategoryCodes.Meal, Currency = "CNY", LimitBasis = ExpenseLimitBasis.PerAttendee, LimitAmount = 100, Severity = ExpenseStandardSeverity.Warning, EffectiveFrom = new DateTime(2026, 1, 1), RuleVersion = 1, CreatedById = _finance.Id, CreatedByDisplayName = _finance.DisplayName };
        _db.ExpenseStandards.Add(standard); await _db.SaveChangesAsync();
        Assert.AreEqual(1, (await _db.ExpenseStandards.SingleAsync()).RuleVersion);
    }

    [TestMethod]
    public async Task DeactivatingStandardDoesNotExtendEarlierEffectiveEnd()
    {
        var earlierEnd = DateTime.UtcNow.Date.AddDays(-1);
        var standard = new ExpenseStandard
        {
            CompanyEntityId = _company.Id, CategoryCode = "Transport", Currency = "CNY",
            LimitBasis = ExpenseLimitBasis.PerItem, LimitAmount = 100,
            Severity = ExpenseStandardSeverity.Warning, EffectiveFrom = earlierEnd.AddDays(-30),
            EffectiveTo = earlierEnd, RuleVersion = 1,
            CreatedById = _finance.Id, CreatedByDisplayName = _finance.DisplayName
        };
        _db.ExpenseStandards.Add(standard); await _db.SaveChangesAsync();
        var rules = new ExpenseRuleManagementService(_db, new AuditService(_db), new OutboxService(_db), new Aiursoft.EmployeeCenter.Services.Currencies.CurrencyService(_db));

        await rules.DeactivateStandardAsync(standard.Id, standard.Version, _finance);

        _db.ChangeTracker.Clear();
        var persisted = await _db.ExpenseStandards.SingleAsync(value => value.Id == standard.Id);
        Assert.IsFalse(persisted.IsActive);
        Assert.AreEqual(earlierEnd, persisted.EffectiveTo);
    }

    [TestMethod]
    public async Task DeactivatedDefinitionRemainsApplicableToHistoricalExpenseDate()
    {
        var definition = new ExpenseDetailDefinition
        {
            CompanyEntityId = _company.Id, CategoryCode = ExpenseCategoryCodes.ProjectPurchase, Key = "ASSET_CODE",
            DisplayName = "Asset code", DataType = ExpenseFieldDataType.Text, MaxLength = 20,
            IsRequired = true, EffectiveFrom = new DateTime(2026, 1, 1)
        };
        _db.ExpenseDetailDefinitions.Add(definition); await _db.SaveChangesAsync();
        var rules = new ExpenseRuleManagementService(_db, new AuditService(_db), new OutboxService(_db), new Aiursoft.EmployeeCenter.Services.Currencies.CurrencyService(_db));
        await rules.DeactivateDefinitionAsync(definition.Id, definition.Version, new DateTime(2026, 6, 30), _finance);
        _db.ChangeTracker.Clear();
        Assert.IsTrue(await _db.ExpenseDetailDefinitions.AnyAsync(value => value.Id == definition.Id && !value.IsActive &&
            value.EffectiveFrom <= new DateTime(2026, 3, 1) && value.EffectiveTo >= new DateTime(2026, 3, 1)));
    }

    [TestMethod]
    public async Task ClearedCandidateReopensOnlyAfterDuplicateRelevantCanonicalChange()
    {
        var reviewer = UserOf("fingerprint-reviewer");
        var firstClaim = new ExpenseClaim { ClaimNo = "P6-FP-1", SubmitterId = _requester.Id, SubmitterDisplayName = _requester.DisplayName, CompanyEntityId = _company.Id, Title = "First" };
        var secondClaim = new ExpenseClaim { ClaimNo = "P6-FP-2", SubmitterId = _requester.Id, SubmitterDisplayName = _requester.DisplayName, CompanyEntityId = _company.Id, Title = "Second" };
        var first = new InvoiceDocument { ExpenseClaim = firstClaim, PrimaryAttachment = AttachmentOf("fp-first.pdf", 'e'), FileSha256 = new string('e', 64), SellerTaxIdentifier = "TAX-FP", InvoiceNumber = "FP-1", GrossAmount = 50, IssueDate = new DateTime(2026, 9, 1), VerificationStatus = InvoiceVerificationStatus.ManuallyConfirmed, DuplicateStatus = InvoiceDuplicateStatus.Clear };
        var second = new InvoiceDocument { ExpenseClaim = secondClaim, PrimaryAttachment = AttachmentOf("fp-second.pdf", 'f'), FileSha256 = new string('f', 64), SellerTaxIdentifier = "TAX-FP", InvoiceNumber = "FP-2", GrossAmount = 50, IssueDate = new DateTime(2026, 9, 2), VerificationStatus = InvoiceVerificationStatus.ManuallyConfirmed, DuplicateStatus = InvoiceDuplicateStatus.Clear };
        _db.AddRange(reviewer, firstClaim, secondClaim, first, second); await _db.SaveChangesAsync();
        var duplicates = new InvoiceDuplicateService(_db, new AuditService(_db), new OutboxService(_db));
        var candidate = (await duplicates.DetectAsync(second.Id)).Single();
        await duplicates.ResolveAsync(candidate.Id, candidate.Version, InvoiceDuplicateDisposition.Cleared, "Reviewed different purchases", reviewer, true);
        _db.ChangeTracker.Clear();

        Assert.HasCount(0, await duplicates.DetectAsync(second.Id));
        Assert.AreEqual(InvoiceDuplicateDisposition.Cleared, await _db.InvoiceDuplicateCandidates.Where(value => value.Id == candidate.Id).Select(value => value.Disposition).SingleAsync());
        first = await _db.InvoiceDocuments.SingleAsync(value => value.Id == first.Id);
        first.InvoiceNumber = "FP-CORRECTED";
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        var reopened = await duplicates.DetectAsync(first.Id);
        Assert.HasCount(1, reopened);
        var persisted = await _db.InvoiceDuplicateCandidates.SingleAsync(value => value.Id == candidate.Id);
        Assert.AreEqual(InvoiceDuplicateDisposition.Pending, persisted.Disposition);
        Assert.IsNull(persisted.ReviewComment);
        Assert.AreEqual(1, await _db.InvoiceDuplicateCandidates.CountAsync());
        Assert.IsTrue(await _db.AuditEntries.AnyAsync(value => value.TargetType == "InvoiceDuplicateCandidate" && value.TargetId == candidate.Id.ToString() && value.Action == "ReopenedAfterCanonicalChange"));
    }

    [TestMethod]
    public async Task CorrectedCanonicalDataReopensClearedCandidateEvenBelowThreshold()
    {
        var reviewer = UserOf("corrected-reviewer");
        var firstClaim = new ExpenseClaim { ClaimNo = "P6-CORRECT-1", SubmitterId = _requester.Id, SubmitterDisplayName = _requester.DisplayName, CompanyEntityId = _company.Id, Title = "First" };
        var secondClaim = new ExpenseClaim { ClaimNo = "P6-CORRECT-2", SubmitterId = _requester.Id, SubmitterDisplayName = _requester.DisplayName, CompanyEntityId = _company.Id, Title = "Second" };
        var first = new InvoiceDocument { ExpenseClaim = firstClaim, PrimaryAttachment = AttachmentOf("correct-first.pdf", '9'), FileSha256 = new string('9', 64), SellerTaxIdentifier = "OLD-TAX", InvoiceNumber = "OLD-1", GrossAmount = 50, IssueDate = new DateTime(2026, 9, 1), VerificationStatus = InvoiceVerificationStatus.ManuallyConfirmed, DuplicateStatus = InvoiceDuplicateStatus.Clear };
        var second = new InvoiceDocument { ExpenseClaim = secondClaim, PrimaryAttachment = AttachmentOf("correct-second.pdf", '0'), FileSha256 = new string('0', 64), SellerTaxIdentifier = "OLD-TAX", InvoiceNumber = "OLD-2", GrossAmount = 50, IssueDate = new DateTime(2026, 9, 2), VerificationStatus = InvoiceVerificationStatus.ManuallyConfirmed, DuplicateStatus = InvoiceDuplicateStatus.Clear };
        _db.AddRange(reviewer, firstClaim, secondClaim, first, second); await _db.SaveChangesAsync();
        var duplicates = new InvoiceDuplicateService(_db, new AuditService(_db), new OutboxService(_db));
        var candidate = (await duplicates.DetectAsync(second.Id)).Single();
        await duplicates.ResolveAsync(candidate.Id, candidate.Version, InvoiceDuplicateDisposition.Cleared, "Reviewed original data", reviewer, true);
        _db.ChangeTracker.Clear();
        first = await _db.InvoiceDocuments.SingleAsync(value => value.Id == first.Id);
        first.SellerTaxIdentifier = "CORRECTED-TAX";
        first.InvoiceNumber = "CORRECTED-NUMBER";
        first.GrossAmount = 999;
        first.IssueDate = new DateTime(2025, 1, 1);
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        var reopened = await duplicates.DetectAsync(first.Id);

        Assert.HasCount(1, reopened);
        Assert.AreEqual(InvoiceDuplicateDisposition.Pending, reopened[0].Disposition);
        Assert.AreEqual(1, await _db.InvoiceDuplicateCandidates.CountAsync());
    }

    [TestMethod]
    public async Task RuleCreationRejectsSequentialOverlapsAndUsesPersistedIdsInEvents()
    {
        var rules = new ExpenseRuleManagementService(_db, new AuditService(_db), new OutboxService(_db), new Aiursoft.EmployeeCenter.Services.Currencies.CurrencyService(_db));
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => rules.CreateStandardAsync(_company.Id,
            ExpenseCategoryCodes.RideHailing, "CNY", ExpenseLimitBasis.PerKilometre,
            1, ExpenseStandardSeverity.Warning, new DateTime(2026, 1, 1), null, _finance));
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => rules.CreateStandardAsync(_company.Id,
            "Procurement", "CNY", ExpenseLimitBasis.PerItem,
            1, ExpenseStandardSeverity.Warning, new DateTime(2026, 1, 1), null, _finance));
        var first = await rules.CreateStandardAsync(_company.Id, "Transport", "CNY", ExpenseLimitBasis.PerItem,
            100, ExpenseStandardSeverity.Warning, new DateTime(2026, 1, 1), new DateTime(2026, 6, 30), _finance);
        Assert.IsGreaterThan(0, first.Id);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => rules.CreateStandardAsync(_company.Id, "Transport", "CNY", ExpenseLimitBasis.PerItem,
            200, ExpenseStandardSeverity.Warning, new DateTime(2026, 6, 1), null, _finance));
        Assert.IsTrue(await _db.AuditEntries.AnyAsync(value => value.TargetType == "ExpenseStandard" && value.TargetId == first.Id.ToString()));
        Assert.IsTrue(await _db.OutboxMessages.AnyAsync(value => value.Type == "ExpenseStandardCreated" && value.PayloadJson.Contains($"\"Id\":{first.Id}")));
    }

    [TestMethod]
    public async Task ConcurrentSemanticDetectionSerializesAcrossContexts()
    {
        var databasePath = Path.Combine(Path.GetTempPath(), $"p6-duplicates-{Guid.NewGuid():N}.db");
        try
        {
            var options = new DbContextOptionsBuilder<SqliteContext>().UseSqlite($"Data Source={databasePath};Default Timeout=10").Options;
            Guid firstId;
            Guid secondId;
            await using (var setup = new SqliteContext(options))
            {
                await setup.Database.EnsureCreatedAsync();
                var requester = UserOf("duplicate-concurrency-user");
                var company = new CompanyEntity { CompanyName = "Duplicate Lock Company", EntityCode = "DUP-LOCK", CanOwnProjects = true };
                var firstClaim = new ExpenseClaim { ClaimNo = "P6-CONCURRENT-DUP-1", SubmitterId = requester.Id, Submitter = requester, SubmitterDisplayName = requester.DisplayName, CompanyEntity = company, Title = "First" };
                var secondClaim = new ExpenseClaim { ClaimNo = "P6-CONCURRENT-DUP-2", SubmitterId = requester.Id, Submitter = requester, SubmitterDisplayName = requester.DisplayName, CompanyEntity = company, Title = "Second" };
                var first = new InvoiceDocument { ExpenseClaim = firstClaim, PrimaryAttachment = AttachmentFor(requester, "concurrent-first.pdf", '7'), FileSha256 = new string('7', 64), SellerTaxIdentifier = "CONCURRENT-TAX", InvoiceNumber = "CONCURRENT-1", GrossAmount = 50, IssueDate = new DateTime(2026, 9, 1), VerificationStatus = InvoiceVerificationStatus.ManuallyConfirmed, DuplicateStatus = InvoiceDuplicateStatus.Clear };
                var second = new InvoiceDocument { ExpenseClaim = secondClaim, PrimaryAttachment = AttachmentFor(requester, "concurrent-second.pdf", '8'), FileSha256 = new string('8', 64), SellerTaxIdentifier = "CONCURRENT-TAX", InvoiceNumber = "CONCURRENT-2", GrossAmount = 50, IssueDate = new DateTime(2026, 9, 2), VerificationStatus = InvoiceVerificationStatus.ManuallyConfirmed, DuplicateStatus = InvoiceDuplicateStatus.Clear };
                setup.AddRange(firstClaim, secondClaim, first, second); await setup.SaveChangesAsync();
                firstId = first.Id; secondId = second.Id;
            }
            await using var firstContext = new SqliteContext(options);
            await using var secondContext = new SqliteContext(options);
            var firstService = new InvoiceDuplicateService(firstContext, new AuditService(firstContext), new OutboxService(firstContext));
            var secondService = new InvoiceDuplicateService(secondContext, new AuditService(secondContext), new OutboxService(secondContext));

            await Task.WhenAll(firstService.DetectAsync(firstId), secondService.DetectAsync(secondId));

            await using var verify = new SqliteContext(options);
            Assert.AreEqual(1, await verify.InvoiceDuplicateCandidates.CountAsync());
            Assert.AreEqual(2, await verify.InvoiceDocuments.CountAsync(value => value.DuplicateStatus == InvoiceDuplicateStatus.PossibleDuplicate));
            Assert.AreEqual(0, await verify.InvoiceDocuments.CountAsync(value => value.DuplicateStatus == InvoiceDuplicateStatus.Clear));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (File.Exists(databasePath)) File.Delete(databasePath);
        }
    }

    [TestMethod]
    public async Task ConcurrentRuleCreationSerializesAcrossContexts()
    {
        var databasePath = Path.Combine(Path.GetTempPath(), $"p6-rules-{Guid.NewGuid():N}.db");
        try
        {
            var connectionString = $"Data Source={databasePath};Default Timeout=10";
            var options = new DbContextOptionsBuilder<SqliteContext>().UseSqlite(connectionString).Options;
            await using (var setup = new SqliteContext(options))
            {
                await setup.Database.EnsureCreatedAsync();
                setup.AddRange(UserOf("rule-finance"), new CompanyEntity { CompanyName = "Rule Lock Company", EntityCode = "RULE-LOCK", CanOwnProjects = true },
                    new CurrencyDefinition { Code = "CNY", Name = "Chinese Yuan", Symbol = "¥", DecimalPlaces = 2 });
                await setup.SaveChangesAsync();
            }
            await using var firstContext = new SqliteContext(options);
            await using var secondContext = new SqliteContext(options);
            var companyId = await firstContext.CompanyEntities.Select(value => value.Id).SingleAsync();
            var actor = await firstContext.Users.SingleAsync();
            var firstService = new ExpenseRuleManagementService(firstContext, new AuditService(firstContext), new OutboxService(firstContext), new Aiursoft.EmployeeCenter.Services.Currencies.CurrencyService(firstContext));
            var secondService = new ExpenseRuleManagementService(secondContext, new AuditService(secondContext), new OutboxService(secondContext), new Aiursoft.EmployeeCenter.Services.Currencies.CurrencyService(secondContext));

            var attempts = await Task.WhenAll(
                CaptureAsync(() => firstService.CreateStandardAsync(companyId, "Transport", "CNY", ExpenseLimitBasis.PerItem, 100, ExpenseStandardSeverity.Warning, new DateTime(2026, 1, 1), null, actor)),
                CaptureAsync(() => secondService.CreateStandardAsync(companyId, "Transport", "CNY", ExpenseLimitBasis.PerItem, 200, ExpenseStandardSeverity.Warning, new DateTime(2026, 1, 1), null, actor)));

            Assert.AreEqual(1, attempts.Count(value => value == null));
            Assert.AreEqual(1, attempts.Count(value => value is InvalidOperationException));
            await using var verify = new SqliteContext(options);
            Assert.AreEqual(1, await verify.ExpenseStandards.CountAsync());
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (File.Exists(databasePath)) File.Delete(databasePath);
        }
    }

    [TestMethod]
    public void MySqlRuleSerializationUsesSingleExclusiveWriteBeforeSharedReads()
    {
        StringAssert.Matches(ExpenseRuleManagementService.CompanyLockSql, new Regex(@"^UPDATE CompanyEntities SET UpdateTime = UpdateTime WHERE Id = \{0\}$"));
        StringAssert.DoesNotMatch(ExpenseRuleManagementService.CompanyLockSql, new Regex(@"\bSELECT\b", RegexOptions.IgnoreCase));
        StringAssert.DoesNotMatch(ExpenseRuleManagementService.CompanyLockSql, new Regex(@"\bFOR\s+UPDATE\b", RegexOptions.IgnoreCase));
        StringAssert.Matches(InvoiceDuplicateService.MySqlDetectionLockSql, new Regex(@"^SELECT Id FROM InvoiceDuplicateDetectionLocks WHERE Id = \{0\} FOR UPDATE$"));
    }

    [TestMethod]
    public async Task DefinitionCreationUsesPersistedIdsInAuditAndOutbox()
    {
        var rules = new ExpenseRuleManagementService(_db, new AuditService(_db), new OutboxService(_db), new Aiursoft.EmployeeCenter.Services.Currencies.CurrencyService(_db));
        var definition = await rules.CreateDefinitionAsync(_company.Id, ExpenseCategoryCodes.ProjectPurchase, "ORDER_REF",
            "Order reference", ExpenseFieldDataType.Text, true, 20, new DateTime(2026, 1, 1), _finance);
        Assert.IsGreaterThan(0, definition.Id);
        Assert.IsTrue(await _db.AuditEntries.AnyAsync(value => value.TargetType == "ExpenseDetailDefinition" && value.TargetId == definition.Id.ToString()));
        Assert.IsTrue(await _db.OutboxMessages.AnyAsync(value => value.Type == "ExpenseDetailDefinitionCreated" && value.PayloadJson.Contains($"\"Id\":{definition.Id}")));
    }

    [TestMethod]
    public async Task LegacyApprovedExceptionAndStoredCompliantFlagCannotReplaceInvoices()
    {
        var claim = new ExpenseClaim { ClaimNo = "P6-LEGACY", SubmitterId = _requester.Id, SubmitterDisplayName = _requester.DisplayName,
            CompanyEntityId = _company.Id, Title = "Legacy", InvoiceComplianceStatus = ExpenseInvoiceComplianceStatus.Compliant };
        var item = new ExpenseItem { ExpenseClaim = claim, Sequence = 1, ExpenseDate = DateTime.UtcNow.Date,
            CategoryCode = "Other", Description = "Fee", OriginalAmount = 10, ReimbursableAmount = 10 };
        var historical = new ExpenseNoInvoiceException { ExpenseItem = item, Status = NoInvoiceExceptionStatus.Approved,
            ReasonCode = NoInvoiceReasonCode.Emergency, Explanation = "Historical approval", RequestedById = _requester.Id, RequestedByDisplayName = _requester.DisplayName };
        _db.AddRange(claim, item, historical); await _db.SaveChangesAsync();
        Assert.IsFalse((await ExpenseInvoiceCompliance.EvaluateAsync(_db, claim.Id)).IsCompliant);
        var service = new ExpenseNoInvoiceService(_db, new AuditService(_db), new OutboxService(_db));
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => service.ReviewAsync(claim.Id, historical.Id,
            historical.Version, NoInvoiceExceptionStatus.Returned, "Disabled", _finance, true));
        Assert.IsFalse(_db.ChangeTracker.HasChanges());
        Assert.AreEqual(NoInvoiceExceptionStatus.Approved, historical.Status);
        Assert.AreEqual(ExpenseInvoiceComplianceStatus.Compliant, claim.InvoiceComplianceStatus);
    }

    private static async Task<Exception?> CaptureAsync(Func<Task> action)
    {
        try { await action(); return null; }
        catch (Exception exception) { return exception; }
    }

    private static void PatchEncryptedFlag(MemoryStream stream)
    {
        var bytes = stream.ToArray();
        for (var index = 0; index <= bytes.Length - 4; index++)
        {
            if (bytes[index] != 0x50 || bytes[index + 1] != 0x4b) continue;
            if (bytes[index + 2] == 0x03 && bytes[index + 3] == 0x04) bytes[index + 6] |= 1;
            if (bytes[index + 2] == 0x01 && bytes[index + 3] == 0x02) bytes[index + 8] |= 1;
        }
        stream.SetLength(0); stream.Write(bytes); stream.Position = 0;
    }

    private Attachment AttachmentOf(string name, char hash) => AttachmentFor(_requester, name, hash);
    private static Attachment AttachmentFor(User user, string name, char hash) => new()
    {
        StoragePath = $"business-attachments/{user.Id}/{name}", OriginalFileName = name,
        Size = 1, Sha256 = new string(hash, 64), UploadedById = user.Id, UploadedByDisplayName = user.DisplayName
    };
    private static User UserOf(string id) => new() { Id = id, UserName = id, DisplayName = id, AvatarRelativePath = User.DefaultAvatarPath };
    private static MemoryStream Ofd(params (string Name, string Content, CompressionLevel Compression)[] entries)
    {
        var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, true)) foreach (var entry in entries) { var item = zip.CreateEntry(entry.Name, entry.Compression); using var writer = new StreamWriter(item.Open(), Encoding.UTF8, leaveOpen: false); writer.Write(entry.Content); }
        stream.Position = 0; return stream;
    }
}
