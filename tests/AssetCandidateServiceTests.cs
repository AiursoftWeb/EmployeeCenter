using Aiursoft.EmployeeCenter.Services.Assets;
using Aiursoft.EmployeeCenter.Services.Auditing;
using Aiursoft.EmployeeCenter.Services.Messaging;
using Aiursoft.EmployeeCenter.Sqlite;
using Microsoft.Data.Sqlite;

namespace Aiursoft.EmployeeCenter.Tests;

[TestClass]
public class AssetCandidateServiceTests
{
    private SqliteConnection _connection = null!;
    private SqliteContext _db = null!;
    private AssetCandidateService _service = null!;
    private User _administrator = null!;
    private AssetCandidate _candidate = null!;

    [TestInitialize]
    public async Task Initialize()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        await _connection.OpenAsync();
        _db = new SqliteContext(new DbContextOptionsBuilder<SqliteContext>().UseSqlite(_connection).Options);
        await _db.Database.EnsureCreatedAsync();
        _administrator = new User { Id = "asset-admin", UserName = "asset-admin", DisplayName = "Asset Administrator", AvatarRelativePath = Entities.User.DefaultAvatarPath };
        _candidate = new AssetCandidate
        {
            DeliveryAcceptanceId = Guid.NewGuid(), AcceptanceNo = "DA-1", PurchaseOrderId = Guid.NewGuid(), PurchaseOrderNo = "PO-1",
            PurchaseOrderLineId = 1, PurchaseOrderLineSequence = 1, Description = "Laptop", BuyerCompanyName = "Buyer",
            SupplierName = "Supplier", Currency = "CNY", AcceptedAmount = 100m, AcceptedAt = DateTime.UtcNow.Date
        };
        _db.AddRange(_administrator, _candidate);
        await _db.SaveChangesAsync();
        _service = new AssetCandidateService(_db, new AuditService(_db), new OutboxService(_db));
    }

    [TestCleanup]
    public async Task Cleanup()
    {
        await _db.DisposeAsync();
        await _connection.DisposeAsync();
    }

    [TestMethod]
    public async Task ResolveCandidateAuditsOutboxesAndIsIdempotent()
    {
        await _service.ResolveAsync(_candidate.Id, AssetCandidateStatus.ConfirmedForRegistration, "Asset administrator reviewed delivery evidence.", _administrator);
        await _service.ResolveAsync(_candidate.Id, AssetCandidateStatus.ConfirmedForRegistration, "Asset administrator reviewed delivery evidence.", _administrator);
        _db.ChangeTracker.Clear();

        var resolved = await _db.AssetCandidates.SingleAsync();
        Assert.AreEqual(AssetCandidateStatus.ConfirmedForRegistration, resolved.Status);
        Assert.AreEqual(_administrator.Id, resolved.ResolvedById);
        Assert.AreEqual(1, await _db.AuditEntries.CountAsync(entry => entry.TargetType == "AssetCandidate" && entry.TargetId == _candidate.Id.ToString() && entry.Action == "Resolved"));
        Assert.AreEqual(1, await _db.OutboxMessages.CountAsync(message => message.Type == "AssetCandidateResolved"));
        Assert.AreEqual(0, await _db.Assets.CountAsync());
    }

    [TestMethod]
    public async Task ResolveLegacyLowercaseCandidateId()
    {
        await _db.Database.ExecuteSqlInterpolatedAsync($"UPDATE AssetCandidates SET Id = { _candidate.Id.ToString().ToLowerInvariant() } WHERE Id = { _candidate.Id.ToString() }");
        _db.ChangeTracker.Clear();

        await _service.ResolveAsync(_candidate.Id, AssetCandidateStatus.ConfirmedForRegistration,
            "Verified physical delivery", _administrator);
        _db.ChangeTracker.Clear();

        var resolved = await _db.AssetCandidates.SingleAsync();
        Assert.AreEqual(AssetCandidateStatus.ConfirmedForRegistration, resolved.Status);
    }

    [TestMethod]
    public async Task ResolveCandidateRequiresReasonAndDoesNotChangeFinancialFacts()
    {
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _service.ResolveAsync(_candidate.Id, AssetCandidateStatus.NotAnAsset, " ", _administrator));
        _db.ChangeTracker.Clear();
        var pending = await _db.AssetCandidates.SingleAsync();
        Assert.AreEqual(AssetCandidateStatus.Pending, pending.Status);
        Assert.AreEqual(100m, pending.AcceptedAmount);
        Assert.AreEqual("CNY", pending.Currency);
    }
}
