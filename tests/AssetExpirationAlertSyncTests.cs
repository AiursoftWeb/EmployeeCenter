using Aiursoft.AiurProtocol.Models;
using Aiursoft.AlertCenter.SDK.Models;
using Aiursoft.EmployeeCenter.Configuration;
using Aiursoft.EmployeeCenter.Services.BackgroundJobs;
using Aiursoft.EmployeeCenter.Services.DnsAudit;
using Aiursoft.EmployeeCenter.Tests.IntegrationTests;
using Microsoft.Extensions.Logging.Abstractions;
using Newtonsoft.Json.Linq;

namespace Aiursoft.EmployeeCenter.Tests;

[TestClass]
public class AssetExpirationAlertSyncTests : TestBase
{
    private readonly FakeClient _client = new();

    private async Task<bool> SyncAsync(DateTime nowUtc, bool enabled = true, string publicBaseUrl = "https://employee.aiursoft.com")
    {
        using var scope = Server!.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
        var service = new AssetExpirationAlertSyncService(
            db,
            _client,
            new Settings(enabled, publicBaseUrl),
            NullLogger<AssetExpirationAlertSyncService>.Instance);
        return await service.SynchronizeAsync(nowUtc);
    }

    [TestMethod]
    public void LevelFor_MapsThresholdsCorrectly()
    {
        var now = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);

        Assert.IsNull(AssetExpirationAlertSyncService.LevelFor(now.AddDays(31), now));
        Assert.AreEqual("sev4", AssetExpirationAlertSyncService.LevelFor(now.AddDays(30), now));
        Assert.AreEqual("sev4", AssetExpirationAlertSyncService.LevelFor(now.AddDays(8), now));
        Assert.AreEqual("sev3", AssetExpirationAlertSyncService.LevelFor(now.AddDays(7), now));
        Assert.AreEqual("sev3", AssetExpirationAlertSyncService.LevelFor(now.AddDays(4), now));
        Assert.AreEqual("sev2", AssetExpirationAlertSyncService.LevelFor(now.AddDays(3), now));
        Assert.AreEqual("sev2", AssetExpirationAlertSyncService.LevelFor(now.AddDays(2), now));
        Assert.AreEqual("sev1", AssetExpirationAlertSyncService.LevelFor(now.AddDays(1), now));
        Assert.AreEqual("sev1", AssetExpirationAlertSyncService.LevelFor(now, now));
        Assert.AreEqual("sev1", AssetExpirationAlertSyncService.LevelFor(now.AddDays(-5), now));
    }

    [TestMethod]
    public async Task EscalatesPasswordAndIntangibleAssetThroughTiersAndAutoMitigatesOnRenewal()
    {
        var expiration = new DateTime(2027, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        Guid passwordId;
        Guid assetId;

        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var admin = await db.Users.FirstAsync();

            var password = new Password
            {
                Id = Guid.NewGuid(),
                Title = "Production Cloudflare API Token",
                Account = "cf-bot",
                Secret = "SUPER-SECRET-TOKEN-VALUE",
                Note = "PRIVATE-NOTE-CONTENT",
                ExpirationDate = expiration,
                CreatorId = admin.Id
            };
            var asset = new IntangibleAsset
            {
                Id = Guid.NewGuid(),
                Name = "example.org SSL Certificate",
                Type = IntangibleAssetType.CloudServiceResource,
                Status = IntangibleAssetStatus.Active,
                Password = "ASSET-SECRET-PASSWORD",
                ExpirationDate = expiration,
                AssigneeId = admin.Id
            };
            db.Passwords.Add(password);
            db.IntangibleAssets.Add(asset);
            await db.SaveChangesAsync();
            passwordId = password.Id;
            assetId = asset.Id;
        }

        // 35 days before expiration: no alerts
        Assert.IsTrue(await SyncAsync(expiration.AddDays(-35)));
        Assert.HasCount(0, _client.Incidents);

        // 30 days before expiration: sev4 created for both
        Assert.IsTrue(await SyncAsync(expiration.AddDays(-30)));
        Assert.HasCount(2, _client.Incidents);
        Assert.IsTrue(_client.Incidents.All(i => i.Level == "sev4"));

        // Ensure secrets are never leaked into AlertCenter payloads
        foreach (var created in _client.Created)
        {
            Assert.DoesNotContain("SUPER-SECRET-TOKEN-VALUE", created.Content!);
            Assert.DoesNotContain("PRIVATE-NOTE-CONTENT", created.Content!);
            Assert.DoesNotContain("ASSET-SECRET-PASSWORD", created.Content!);
            Assert.DoesNotContain("SUPER-SECRET-TOKEN-VALUE", created.Title);
        }

        var passwordCreated = _client.Created.Single(c => c.InvestigateUrl == $"https://employee.aiursoft.com/Passwords/Details/{passwordId:D}");
        var assetCreated = _client.Created.Single(c => c.InvestigateUrl == $"https://employee.aiursoft.com/IntangibleAssets/Details/{assetId:D}");
        Assert.IsNotNull(passwordCreated);
        Assert.IsNotNull(assetCreated);

        // 7 days before expiration: escalated in-place to sev3
        Assert.IsTrue(await SyncAsync(expiration.AddDays(-7)));
        Assert.HasCount(2, _client.Incidents);
        Assert.IsTrue(_client.Incidents.All(i => i.Level == "sev3"));
        Assert.HasCount(2, _client.Escalated);

        // 3 days before expiration: escalated in-place to sev2
        Assert.IsTrue(await SyncAsync(expiration.AddDays(-3)));
        Assert.HasCount(2, _client.Incidents);
        Assert.IsTrue(_client.Incidents.All(i => i.Level == "sev2"));
        Assert.HasCount(4, _client.Escalated);

        // 1 day before expiration: escalated in-place to sev1
        Assert.IsTrue(await SyncAsync(expiration.AddDays(-1)));
        Assert.HasCount(2, _client.Incidents);
        Assert.IsTrue(_client.Incidents.All(i => i.Level == "sev1"));
        Assert.HasCount(6, _client.Escalated);

        // Already expired: stays sev1 without duplicate incidents or escalations
        Assert.IsTrue(await SyncAsync(expiration.AddDays(2)));
        Assert.HasCount(2, _client.Incidents);
        Assert.HasCount(6, _client.Escalated);

        // Renew both assets by 1 year -> automatically mitigated
        var nextExpiration = expiration.AddYears(1);
        using (var scope = Server.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var password = await db.Passwords.FindAsync(passwordId);
            var asset = await db.IntangibleAssets.FindAsync(assetId);
            password!.ExpirationDate = nextExpiration;
            asset!.ExpirationDate = nextExpiration;
            await db.SaveChangesAsync();
        }

        Assert.IsTrue(await SyncAsync(expiration.AddDays(3)));
        Assert.IsTrue(_client.Incidents.All(i => i.Status == "mitigated"));

        // Approaching next year's expiration -> new incidents with distinct ReportIds
        Assert.IsTrue(await SyncAsync(nextExpiration.AddDays(-7)));
        Assert.HasCount(4, _client.Incidents);
        var newIncidents = _client.Incidents.Where(i => i.Status == "new").ToList();
        Assert.HasCount(2, newIncidents);
        Assert.IsTrue(newIncidents.All(i => i.Level == "sev3"));
        Assert.AreEqual(4, _client.Incidents.Select(i => i.ReportId).Distinct().Count());
    }

    [TestMethod]
    public async Task IgnoresInactiveIntangibleAssetsAndMitigatesWhenDeactivatedOrDeleted()
    {
        var now = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        Guid activeAssetId;
        Guid passwordId;

        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var admin = await db.Users.FirstAsync();

            var activeAsset = new IntangibleAsset
            {
                Id = Guid.NewGuid(),
                Name = "Active Domain",
                Type = IntangibleAssetType.Domain,
                Status = IntangibleAssetStatus.Running,
                ExpirationDate = now.AddDays(5)
            };
            var revokedAsset = new IntangibleAsset
            {
                Id = Guid.NewGuid(),
                Name = "Revoked Domain",
                Type = IntangibleAssetType.Domain,
                Status = IntangibleAssetStatus.Revoked,
                ExpirationDate = now.AddDays(2)
            };
            var suspendedAsset = new IntangibleAsset
            {
                Id = Guid.NewGuid(),
                Name = "Suspended License",
                Type = IntangibleAssetType.License,
                Status = IntangibleAssetStatus.Suspended,
                ExpirationDate = now.AddDays(1)
            };
            var password = new Password
            {
                Id = Guid.NewGuid(),
                Title = "Temporary Token",
                Secret = "secret",
                ExpirationDate = now.AddDays(3),
                CreatorId = admin.Id
            };
            db.IntangibleAssets.AddRange(activeAsset, revokedAsset, suspendedAsset);
            db.Passwords.Add(password);
            await db.SaveChangesAsync();
            activeAssetId = activeAsset.Id;
            passwordId = password.Id;
        }

        Assert.IsTrue(await SyncAsync(now));
        Assert.HasCount(2, _client.Incidents);

        // Revoke the intangible asset and delete the password
        using (var scope = Server.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var asset = await db.IntangibleAssets.FindAsync(activeAssetId);
            asset!.Status = IntangibleAssetStatus.Revoked;
            var password = await db.Passwords.FindAsync(passwordId);
            db.Passwords.Remove(password!);
            await db.SaveChangesAsync();
        }

        Assert.IsTrue(await SyncAsync(now.AddHours(1)));
        Assert.IsTrue(_client.Incidents.All(i => i.Status == "mitigated"));
    }

    [TestMethod]
    public async Task PreservesHigherHumanSetSeverityAndIsolatesOtherInstances()
    {
        var now = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        Guid passwordId;

        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var admin = await db.Users.FirstAsync();
            var password = new Password
            {
                Id = Guid.NewGuid(),
                Title = "Human-Escalated Token",
                Secret = "secret",
                ExpirationDate = now.AddDays(20),
                CreatorId = admin.Id
            };
            db.Passwords.Add(password);
            await db.SaveChangesAsync();
            passwordId = password.Id;
        }

        // Seed an active incident already escalated to sev1 by a human, plus an incident from another instance
        var humanEscalated = new IncidentDetails
        {
            IncidentId = Guid.NewGuid(),
            ReportId = Guid.NewGuid(),
            Version = Guid.NewGuid(),
            Status = "acked",
            Level = "sev1",
            ReceivedAtUtc = DateTimeOffset.UtcNow.AddHours(-2),
            Context = new JObject
            {
                ["source"] = AssetExpirationAlertSyncService.Source,
                ["instance"] = "https://employee.aiursoft.com",
                ["assetKind"] = AssetExpirationAlertSyncService.PasswordKind,
                ["assetId"] = passwordId.ToString("D")
            }
        };
        var otherInstanceIncident = new IncidentDetails
        {
            IncidentId = Guid.NewGuid(),
            ReportId = Guid.NewGuid(),
            Version = Guid.NewGuid(),
            Status = "new",
            Level = "sev3",
            ReceivedAtUtc = DateTimeOffset.UtcNow.AddHours(-2),
            Context = new JObject
            {
                ["source"] = AssetExpirationAlertSyncService.Source,
                ["instance"] = "https://other.aiursoft.com",
                ["assetKind"] = AssetExpirationAlertSyncService.PasswordKind,
                ["assetId"] = Guid.NewGuid().ToString("D")
            }
        };
        _client.Incidents.AddRange([humanEscalated, otherInstanceIncident]);

        Assert.IsTrue(await SyncAsync(now));
        Assert.AreEqual("sev1", humanEscalated.Level);
        Assert.AreEqual("acked", humanEscalated.Status);
        Assert.AreEqual("new", otherInstanceIncident.Status);
        Assert.HasCount(0, _client.Created);
        Assert.HasCount(0, _client.Escalated);
    }

    [TestMethod]
    public async Task DoesNothingWhenAlertCenterDisabled()
    {
        var now = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var admin = await db.Users.FirstAsync();
            db.Passwords.Add(new Password
            {
                Id = Guid.NewGuid(),
                Title = "Expiring Soon",
                Secret = "secret",
                ExpirationDate = now.AddDays(1),
                CreatorId = admin.Id
            });
            await db.SaveChangesAsync();
        }

        Assert.IsTrue(await SyncAsync(now, enabled: false));
        Assert.HasCount(0, _client.Incidents);
        Assert.HasCount(0, _client.Created);
    }

    private sealed class Settings(bool enabled, string publicBaseUrl) : IAlertCenterSettingsProvider
    {
        public Task<AlertCenterSettings> GetAsync() => Task.FromResult(new AlertCenterSettings
        {
            Enabled = enabled,
            ApiKey = "synthetic-test-key",
            PublicBaseUrl = publicBaseUrl
        });
    }

    private sealed class FakeClient : IAuditIncidentClient
    {
        public List<IncidentDetails> Incidents { get; } = [];
        public List<CreateIncidentRequest> Created { get; } = [];
        public List<Guid> Escalated { get; } = [];

        public Task<QueryIncidentsResponse> QueryAsync(QueryIncidentsRequest request)
        {
            Assert.AreEqual("source", request.MetadataKey);
            Assert.AreEqual(AssetExpirationAlertSyncService.Source, request.MetadataValue);
            Assert.IsTrue(request.ActiveOnly);
            var active = Incidents.Where(i => !string.Equals(i.Status, "resolved", StringComparison.OrdinalIgnoreCase)).ToList();
            return Task.FromResult(new QueryIncidentsResponse
            {
                Code = Code.JobDone,
                Page = request.Page,
                PageSize = request.PageSize,
                TotalCount = active.Count,
                Items = active.Skip((request.Page - 1) * request.PageSize).Take(request.PageSize).ToList()
            });
        }

        public Task<CreateIncidentResponse> CreateAsync(CreateIncidentRequest request)
        {
            Created.Add(request);
            var incident = new IncidentDetails
            {
                IncidentId = Guid.NewGuid(),
                ReportId = request.ReportId,
                Version = Guid.NewGuid(),
                Context = request.Context,
                Status = "new",
                Level = request.Level,
                ReceivedAtUtc = DateTimeOffset.UtcNow
            };
            Incidents.Add(incident);
            return Task.FromResult(new CreateIncidentResponse { Code = Code.JobDone, IncidentId = incident.IncidentId });
        }

        public Task<ChangeIncidentSeverityResponse> ChangeSeverityAsync(Guid id, ChangeIncidentSeverityRequest request)
        {
            var incident = Incidents.Single(item => item.IncidentId == id);
            Assert.AreEqual(incident.Version, request.Version);
            incident.Level = request.Level;
            incident.Version = Guid.NewGuid();
            Escalated.Add(id);
            return Task.FromResult(new ChangeIncidentSeverityResponse { Code = Code.JobDone, IncidentId = id });
        }

        public Task<MitigateIncidentResponse> MitigateAsync(Guid id, MitigateIncidentRequest request)
        {
            var incident = Incidents.Single(item => item.IncidentId == id);
            Assert.AreEqual(incident.Version, request.Version);
            incident.Status = "mitigated";
            incident.Version = Guid.NewGuid();
            return Task.FromResult(new MitigateIncidentResponse { Code = Code.JobDone, IncidentId = id });
        }
    }
}
