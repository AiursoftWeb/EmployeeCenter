using Aiursoft.EmployeeCenter.Entities;
using Aiursoft.EmployeeCenter.Services.Auditing;
using Aiursoft.EmployeeCenter.Services.Currencies;
using Aiursoft.EmployeeCenter.Services.Messaging;
using Aiursoft.EmployeeCenter.Sqlite;
using Microsoft.Data.Sqlite;

namespace Aiursoft.EmployeeCenter.Tests;

[TestClass]
public class CurrencyExchangeRateServiceTests
{
    private SqliteConnection _connection = null!;
    private SqliteContext _db = null!;
    private CurrencyService _currencies = null!;
    private ExchangeRateService _rates = null!;
    private CurrencyManagementService _management = null!;
    private User _actor = null!;

    [TestInitialize]
    public async Task Initialize()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        await _connection.OpenAsync();
        _db = new SqliteContext(new DbContextOptionsBuilder<SqliteContext>().UseSqlite(_connection).Options);
        await _db.Database.EnsureCreatedAsync();
        _actor = new User { Id = "currency-admin", UserName = "currency-admin", DisplayName = "Currency Admin", AvatarRelativePath = User.DefaultAvatarPath };
        _db.Add(_actor);
        _db.CurrencyDefinitions.AddRange(
            new CurrencyDefinition { Code = "CNY", Name = "Chinese Yuan", Symbol = "¥", DisplayOrder = 10 },
            new CurrencyDefinition { Code = "USD", Name = "US Dollar", Symbol = "$", DisplayOrder = 20 },
            new CurrencyDefinition { Code = "EUR", Name = "Euro", Symbol = "€", DisplayOrder = 30 },
            new CurrencyDefinition { Code = "OLD", Name = "Legacy", Symbol = "¤", IsActive = false, DisplayOrder = 99 });
        await _db.SaveChangesAsync();
        _currencies = new CurrencyService(_db);
        _rates = new ExchangeRateService(_db);
        _management = new CurrencyManagementService(_db, new AuditService(_db), new OutboxService(_db));
    }

    [TestCleanup]
    public async Task Cleanup()
    {
        await _db.DisposeAsync();
        await _connection.DisposeAsync();
    }

    [TestMethod]
    public async Task CurrencyNormalizationAndHistoryRulesAreControlled()
    {
        Assert.AreEqual("USD", await _currencies.RequireActiveAsync(" usd "));
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _currencies.RequireActiveAsync("old"));
        Assert.AreEqual("OLD", await _currencies.RequireActiveOrUnchangedAsync("old", "OLD"));
        Assert.AreEqual("USD", await _currencies.RequireActiveOrUnchangedAsync("usd", "OLD"));
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            _currencies.RequireActiveOrUnchangedAsync("OLD", "USD"));
        var options = await _currencies.GetOptionsAsync("OLD");
        Assert.IsTrue(options.Single(option => option.Code == "OLD").Label.Contains("inactive"));
        Assert.IsFalse(options.Single(option => option.Code == "OLD").IsActive);

        const string invalidLegacy = " US$ ";
        var invalidOptions = await _currencies.GetOptionsAsync(invalidLegacy);
        var invalidOption = invalidOptions.Single(option => option.Code == invalidLegacy);
        Assert.IsFalse(invalidOption.IsActive);
        StringAssert.Contains(invalidOption.Label, "invalid code");
        Assert.AreEqual(invalidLegacy, await _currencies.RequireActiveOrUnchangedAsync("us$", invalidLegacy));
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            _currencies.RequireActiveOrUnchangedAsync("RMB 元", invalidLegacy));
    }

    [TestMethod]
    public async Task DirectRateTakesPrecedenceAndRespectsEffectiveDate()
    {
        AddRate("USD", "CNY", 7m, new DateTime(2026, 1, 1));
        AddRate("USD", "CNY", 7.2m, new DateTime(2026, 9, 1));
        AddRate("CNY", "USD", 0.13m, new DateTime(2026, 1, 1));
        await _db.SaveChangesAsync();

        Assert.AreEqual(7m, (await _rates.GetRateAsync("USD", "CNY", new DateTime(2026, 8, 31))).Rate);
        var latest = await _rates.GetRateAsync("USD", "CNY", new DateTime(2026, 9, 5));
        Assert.AreEqual(7.2m, latest.Rate);
        Assert.IsFalse(latest.IsReciprocal);
    }

    [TestMethod]
    public async Task ReciprocalIsRoundedAndNoTriangulationOccurs()
    {
        AddRate("CNY", "USD", 0.13888889m, new DateTime(2026, 1, 1));
        AddRate("USD", "EUR", 0.9m, new DateTime(2026, 1, 1));
        await _db.SaveChangesAsync();

        var reverse = await _rates.GetRateAsync("USD", "CNY", new DateTime(2026, 9, 5));
        Assert.AreEqual(7.19999994m, reverse.Rate);
        Assert.IsTrue(reverse.IsReciprocal);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            _rates.GetRateAsync("CNY", "EUR", new DateTime(2026, 9, 5)));
    }

    [TestMethod]
    public async Task RateCreationRejectsUnrepresentableDirectAndReciprocalBoundaries()
    {
        foreach (var invalid in new[] { 0m, 0.000000004m, 200000001m, 100000000000m })
        {
            var exception = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
                _management.CreateRateAsync("USD", "CNY", invalid, DateTime.UtcNow, null, null, _actor));
            StringAssert.Contains(exception.Message, "Exchange rate");
        }

        var minimum = await _management.CreateRateAsync(
            "USD", "CNY", 0.00000001m, new DateTime(2026, 9, 5), "Boundary", null, _actor);
        Assert.AreEqual(0.00000001m, minimum.Rate);
        Assert.AreEqual(100000000m, (await _rates.GetRateAsync("CNY", "USD", new DateTime(2026, 9, 5))).Rate);
    }

    [TestMethod]
    public async Task QueryRejectsLegacyZeroAndZeroRoundedReciprocalRates()
    {
        AddRate("USD", "CNY", 0m, new DateTime(2026, 1, 1));
        AddRate("EUR", "USD", 200000001m, new DateTime(2026, 1, 1));
        await _db.SaveChangesAsync();

        StringAssert.Contains((await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            _rates.GetRateAsync("USD", "CNY", DateTime.UtcNow))).Message, "not positive");
        StringAssert.Contains((await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            _rates.GetRateAsync("USD", "EUR", DateTime.UtcNow))).Message, "rounds to zero");
    }

    [TestMethod]
    public async Task StaleDeactivationAcrossSqliteContextsCannotLeaveActiveRate()
    {
        var staleVersion = (await _db.CurrencyDefinitions.FindAsync("USD"))!.Version;
        await using var secondContext = new SqliteContext(
            new DbContextOptionsBuilder<SqliteContext>().UseSqlite(_connection).Options);
        var secondManagement = new CurrencyManagementService(
            secondContext, new AuditService(secondContext), new OutboxService(secondContext));
        var secondActor = await secondContext.Users.FindAsync(_actor.Id) ?? throw new AssertFailedException();
        var rate = await secondManagement.CreateRateAsync(
            "USD", "CNY", 7m, new DateTime(2026, 9, 6), null, null, secondActor);
        _db.ChangeTracker.Clear();

        await Assert.ThrowsExactlyAsync<DbUpdateConcurrencyException>(() =>
            _management.DeactivateCurrencyAsync("USD", staleVersion, _actor));
        Assert.IsTrue((await _db.CurrencyDefinitions.FindAsync("USD"))!.IsActive);
        Assert.IsTrue((await _db.ExchangeRateDefinitions.FindAsync(rate.Id))!.IsActive);

        _db.ChangeTracker.Clear();
        var currentVersion = (await _db.CurrencyDefinitions.FindAsync("USD"))!.Version;
        await _management.DeactivateCurrencyAsync("USD", currentVersion, _actor);
        _db.ChangeTracker.Clear();
        Assert.IsFalse((await _db.CurrencyDefinitions.FindAsync("USD"))!.IsActive);
        Assert.IsFalse((await _db.ExchangeRateDefinitions.FindAsync(rate.Id))!.IsActive);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            _management.CreateRateAsync("USD", "EUR", 1m, DateTime.UtcNow, null, null, _actor));
    }

    [TestMethod]
    public async Task CurrencyAmountPrecisionAndStorageBoundsAreEnforcedWithoutRounding()
    {
        var jpy = await _db.CurrencyDefinitions.FindAsync("CNY") ?? throw new AssertFailedException();
        jpy.DecimalPlaces = 0;
        await _db.SaveChangesAsync();

        await _currencies.NormalizeAndValidateAmountAsync("USD", 100.12m, "Amount");
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            _currencies.NormalizeAndValidateAmountAsync("CNY", 100.5m, "Amount"));
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            _currencies.NormalizeAndValidateAmountAsync("USD", 100.123m, "Amount"));
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            _currencies.NormalizeAndValidateAmountAsync("USD", 1000000000000000m, "Amount"));
        await _currencies.NormalizeAndValidateAmountAsync("USD", 0m, "Optional amount", allowZero: true);
    }

    [TestMethod]
    public async Task CurrencyDecimalPlacesAreImmutableAfterCreation()
    {
        var usd = await _db.CurrencyDefinitions.FindAsync("USD") ?? throw new AssertFailedException();
        var exception = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            _management.UpdateCurrencyAsync("USD", usd.Version, usd.Name, usd.Symbol, 3, usd.DisplayOrder, _actor));
        StringAssert.Contains(exception.Message, "immutable");
        _db.ChangeTracker.Clear();
        Assert.AreEqual(2, (await _db.CurrencyDefinitions.FindAsync("USD"))!.DecimalPlaces);
    }

    [TestMethod]
    public void LegacyCollectionMoneyUsesExactFixedCentsIndependentOfCurrency()
    {
        Assert.AreEqual(12345L, Services.LegacyMoney.ToMinorUnits(123.45m, "Amount"));
        Assert.AreEqual(123.45m, Services.LegacyMoney.FromMinorUnits(12345L));
        Assert.ThrowsExactly<InvalidOperationException>(() => Services.LegacyMoney.ToMinorUnits(1.2345m, "Amount"));
        Assert.ThrowsExactly<InvalidOperationException>(() => Services.LegacyMoney.ToMinorUnits(decimal.MaxValue, "Amount"));
    }

    [TestMethod]
    public async Task SameCurrencyIsAlwaysOneWithoutConfiguredRow()
    {
        var quote = await _rates.GetRateAsync("USD", "usd", DateTime.UtcNow);
        Assert.AreEqual(1m, quote.Rate);
        Assert.IsNull(quote.DefinitionId);
    }

    private void AddRate(string from, string to, decimal rate, DateTime effectiveFrom) =>
        _db.ExchangeRateDefinitions.Add(new ExchangeRateDefinition
        {
            FromCurrencyCode = from,
            ToCurrencyCode = to,
            Rate = rate,
            EffectiveFrom = effectiveFrom
        });
}
