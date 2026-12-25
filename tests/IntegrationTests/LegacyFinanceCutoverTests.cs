using Aiursoft.EmployeeCenter.Configuration;
using Aiursoft.EmployeeCenter.Services;
using Aiursoft.EmployeeCenter.Services.LegacyMigration;

namespace Aiursoft.EmployeeCenter.Tests.IntegrationTests;

[TestClass]
public class LegacyFinanceCutoverTests : TestBase
{
    [TestMethod]
    public async Task AdminCanReadMigrationPageAndOldGetRoutes()
    {
        await LoginAsAdmin();
        Assert.AreEqual(HttpStatusCode.OK, (await Http.GetAsync("/LegacyFinanceMigration/Index")).StatusCode);
        Assert.AreEqual(HttpStatusCode.OK, (await Http.GetAsync("/Reimbursement/Index")).StatusCode);
        Assert.AreEqual(HttpStatusCode.OK, (await Http.GetAsync("/CollectionChannels/Index")).StatusCode);
        Assert.AreEqual(HttpStatusCode.MethodNotAllowed, (await Http.GetAsync("/LegacyFinanceMigration/DryRunReimbursements")).StatusCode);
    }

    [TestMethod]
    public async Task MigrationPageRequiresPermission()
    {
        await RegisterAndLoginAsync();
        Assert.AreEqual(HttpStatusCode.Found, (await Http.GetAsync("/LegacyFinanceMigration/Index")).StatusCode);
    }

    [TestMethod]
    public async Task ApplyRequiresMigrationEnabledAndFrozenWrites()
    {
        await LoginAsAdmin();
        var response = await PostForm("/LegacyFinanceMigration/ApplyReimbursements", new Dictionary<string, string>
        {
            ["BatchSize"] = "10",
            ["CostObjectId"] = "1",
            ["MappingVersion"] = "integration-v1",
            ["CategoryMappingsJson"] = "{}"
        }, "/LegacyFinanceMigration/Index");
        Assert.AreEqual(HttpStatusCode.Conflict, response.StatusCode);
    }

    [TestMethod]
    public async Task CollectionPostAcceptsDocumentedLowerCamelMappings()
    {
        await LoginAsAdmin();
        var settings = GetService<GlobalSettingsService>();
        await settings.UpdateSettingAsync(SettingsMap.LegacyFinanceMigrationEnabled, "True");
        try
        {
            var response = await PostForm("/LegacyFinanceMigration/DryRunCollections", new Dictionary<string, string>
            {
                ["BatchSize"] = "1",
                ["LegacyIds"] = "987654321",
                ["MappingVersion"] = "lower-camel-v1",
                ["RecordMappingsJson"] = "{\"987654321\":{\"legacyRecordId\":987654321,\"salesInvoiceId\":\"00000000-0000-0000-0000-000000000001\",\"customerId\":1,\"projectId\":1,\"companyEntityId\":1,\"financeAccountId\":1,\"currencyExponent\":2}}"
            }, "/LegacyFinanceMigration/Index");
            Assert.AreEqual(HttpStatusCode.Found, response.StatusCode);
        }
        finally
        {
            await settings.UpdateSettingAsync(SettingsMap.LegacyFinanceMigrationEnabled, "False");
        }
    }

    [TestMethod]
    public async Task DurableMarkerOverridesSettingsAndCannotBeReenabled()
    {
        await LoginAsAdmin();
        using var scope = Server!.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
        var settings = scope.ServiceProvider.GetRequiredService<GlobalSettingsService>();
        var policy = scope.ServiceProvider.GetRequiredService<LegacyCutoverPolicy>();
        var admin = await db.Users.SingleAsync(user => user.UserName == "admin");
        await settings.UpdateSettingAsync(SettingsMap.LegacyReimbursementWritesEnabled, "False");
        await policy.FinalizeAsync(LegacyMigrationSourceKind.Reimbursement, admin, "integration-marker-v1");
        Assert.IsFalse(await policy.AreWritesEnabledAsync(LegacyMigrationSourceKind.Reimbursement));
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            settings.UpdateSettingAsync(SettingsMap.LegacyReimbursementWritesEnabled, "True"));
        db.ChangeTracker.Clear();
        Assert.IsTrue(await db.LegacyCutoverMarkers.AnyAsync(marker => marker.SourceKind == LegacyMigrationSourceKind.Reimbursement));
        var response = await PostForm("/Reimbursement/Create", new Dictionary<string, string>
        {
            ["ExpenseTime"] = DateTime.UtcNow.Date.ToString("O"), ["Purpose"] = "blocked by marker",
            ["Amount"] = "1", ["Currency"] = "CNY", ["Category"] = "Travel"
        }, "/LegacyFinanceMigration/Index");
        Assert.AreEqual(HttpStatusCode.Conflict, response.StatusCode);
        db.LegacyCutoverMarkers.Remove(await db.LegacyCutoverMarkers.SingleAsync(marker => marker.SourceKind == LegacyMigrationSourceKind.Reimbursement));
        await db.SaveChangesAsync();
        await settings.UpdateSettingAsync(SettingsMap.LegacyReimbursementWritesEnabled, "True");
    }

    [TestMethod]
    public async Task EveryLegacyPostIsBlockedWhileOldGetsRemainReadable()
    {
        await LoginAsAdmin();
        var settings = GetService<GlobalSettingsService>();
        await settings.UpdateSettingAsync(SettingsMap.LegacyReimbursementWritesEnabled, "False");
        await settings.UpdateSettingAsync(SettingsMap.LegacyCollectionWritesEnabled, "False");
        try
        {
        Assert.AreEqual(HttpStatusCode.OK, (await Http.GetAsync("/Reimbursement/Index")).StatusCode);
        Assert.AreEqual(HttpStatusCode.OK, (await Http.GetAsync("/CollectionChannels/Index")).StatusCode);
        foreach (var (url, data) in new (string, Dictionary<string, string>)[]
        {
            ("/Reimbursement/Create", new() { ["ExpenseTime"] = DateTime.UtcNow.Date.ToString("O"), ["Purpose"] = "blocked", ["Amount"] = "1", ["Currency"] = "CNY", ["Category"] = "Travel" }),
            ("/Reimbursement/Edit", new() { ["Id"] = "1", ["ExpenseTime"] = DateTime.UtcNow.Date.ToString("O"), ["Purpose"] = "blocked", ["Amount"] = "1", ["Currency"] = "CNY", ["Category"] = "Travel" }),
            ("/Reimbursement/Delete/1", new()),
            ("/Reimbursement/Revoke/1", new()),
            ("/Reimbursement/Acknowledge/1", new()),
            ("/Reimbursement/Reimburse", new() { ["Id"] = "1", ["Comment"] = "blocked" }),
            ("/Reimbursement/Reject", new() { ["Id"] = "1", ["Comment"] = "blocked" }),
            ("/CollectionChannels/Create", new()),
            ("/CollectionChannels/Edit", new() { ["Id"] = "1" }),
            ("/CollectionChannels/Terminate/1", new()),
            ("/CollectionRecords/Create", new() { ["ChannelId"] = "1" }),
            ("/CollectionRecords/Edit", new() { ["Id"] = "1", ["ChannelId"] = "1" }),
            ("/CollectionRecords/Delete/1", new())
        })
        {
            var response = await PostForm(url, data, "/LegacyFinanceMigration/Index");
            Assert.AreEqual(HttpStatusCode.Conflict, response.StatusCode, $"Expected {url} to be blocked.");
        }
        }
        finally
        {
            if (!await GetService<LegacyCutoverPolicy>().IsFinalizedAsync(LegacyMigrationSourceKind.Reimbursement))
                await settings.UpdateSettingAsync(SettingsMap.LegacyReimbursementWritesEnabled, "True");
            if (!await GetService<LegacyCutoverPolicy>().IsFinalizedAsync(LegacyMigrationSourceKind.CollectionRecord))
                await settings.UpdateSettingAsync(SettingsMap.LegacyCollectionWritesEnabled, "True");
        }
    }
}
