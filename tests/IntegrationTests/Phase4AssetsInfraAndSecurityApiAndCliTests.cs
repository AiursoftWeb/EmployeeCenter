using System.Text;
using Aiursoft.AiurProtocol.Exceptions;
using Aiursoft.AiurProtocol.Models;
using Aiursoft.EmployeeCenter.Authorization;
using Aiursoft.EmployeeCenter.Client;
using Aiursoft.EmployeeCenter.Models.DnsAuditViewModels;
using Aiursoft.EmployeeCenter.SDK;
using Aiursoft.EmployeeCenter.SDK.Models;
using AngleSharp.Html.Parser;
using Newtonsoft.Json.Linq;

namespace Aiursoft.EmployeeCenter.Tests.IntegrationTests;

[TestClass]
public class Phase4AssetsInfraAndSecurityApiAndCliTests : TestBase
{
    private string _tempDir = null!;

    [TestInitialize]
    public void CreateTempWorkspace()
    {
        _tempDir = Directory.CreateTempSubdirectory("EmplPhase4Tests-").FullName;
    }

    [TestCleanup]
    public void CleanupTempWorkspace()
    {
        if (!string.IsNullOrEmpty(_tempDir) && Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    private EmplCliEnvironment CreateEnv(string apiKey)
    {
        var serverUrl = Http.BaseAddress!.ToString().TrimEnd('/');
        var credentialsFile = Path.Combine(_tempDir, $"auth-{Guid.NewGuid():N}.json");
        var vars = new Dictionary<string, string?>
        {
            [EmplCredentials.ServerEnvVar] = serverUrl,
            [EmplCredentials.ApiKeyEnvVar] = apiKey
        };
        return new EmplCliEnvironment(
            credentialsFile,
            key => vars.GetValueOrDefault(key),
            () => null,
            () => string.Empty);
    }

    private (ServiceProvider Provider, EmployeeCenterApiClient Client) CreateSdkClient(string apiKey)
    {
        var serverUrl = Http.BaseAddress!.ToString().TrimEnd('/');
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddEmployeeCenterSdk(serverUrl);
        services.AddScoped<IEmployeeCenterAccessTokenProvider>(_ => new StaticTokenProvider(apiKey));
        var provider = services.BuildServiceProvider();
        return (provider, provider.GetRequiredService<EmployeeCenterApiClient>());
    }

    private async Task<string> CreateCurrentUserApiKeyAsync(string name)
    {
        var response = await PostForm("/ApiKeys/Create", new Dictionary<string, string>
        {
            ["Name"] = name,
            ["ExpirationDays"] = "30"
        });
        Assert.AreEqual(HttpStatusCode.Found, response.StatusCode);
        var usageResponse = await Http.GetAsync(response.Headers.Location!);
        usageResponse.EnsureSuccessStatusCode();
        using var doc = new HtmlParser().ParseDocument(await usageResponse.Content.ReadAsStringAsync());
        return doc.QuerySelector("#new-api-key")!.TextContent.Trim();
    }

    private async Task<(string UserId, string Email, string ApiKey, string? RoleId)> RegisterUserWithApiKeyAsync(
        string keyName,
        params string[] permissions)
    {
        var (email, _) = await RegisterAndLoginAsync();
        var apiKey = await CreateCurrentUserApiKeyAsync(keyName);

        using var scope = Server!.Services.CreateScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
        var roleManager = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
        var user = (await userManager.FindByEmailAsync(email))!;

        string? roleId = null;
        if (permissions.Length > 0)
        {
            var roleName = $"Phase4Role-{Guid.NewGuid():N}";
            var role = new IdentityRole(roleName);
            await roleManager.CreateAsync(role);
            roleId = role.Id;
            foreach (var perm in permissions)
            {
                await roleManager.AddClaimAsync(role, new Claim(AppPermissions.Type, perm));
            }

            await userManager.AddToRoleAsync(user, roleName);
        }

        return (user.Id, email, apiKey, roleId);
    }

    [TestMethod]
    public async Task PhysicalAssetsCatalogAndEmployeeConfirmationEndToEnd()
    {
        var (_, _, assetAdminKey, _) = await RegisterUserWithApiKeyAsync(
            "Asset Admin Key",
            AppPermissionNames.CanManageAssets);
        var (empId, _, empKey, _) = await RegisterUserWithApiKeyAsync("Employee Asset Key");
        var (_, _, otherEmpKey, _) = await RegisterUserWithApiKeyAsync("Other Employee Key");

        var adminEnv = CreateEnv(assetAdminKey);
        var empEnv = CreateEnv(empKey);
        using var adminSdk = CreateSdkClient(assetAdminKey).Provider;
        var adminClient = adminSdk.GetRequiredService<EmployeeCenterApiClient>();
        using var empSdk = CreateSdkClient(empKey).Provider;
        var empClient = empSdk.GetRequiredService<EmployeeCenterApiClient>();
        using var otherSdk = CreateSdkClient(otherEmpKey).Provider;
        var otherClient = otherSdk.GetRequiredService<EmployeeCenterApiClient>();

        // 1. Catalog master data via CLI.
        var catRes = await EmplCommandApp.Create(adminEnv).TestRunAsync([
            "asset", "category", "create", "--name", "Laptops", "--code", "LAP", "--json"
        ]);
        Assert.AreEqual(0, catRes.ProgramReturn, catRes.StdErr);
        var categoryId = JObject.Parse(catRes.StdOut)["category"]!.Value<int>("id");

        var modelRes = await EmplCommandApp.Create(adminEnv).TestRunAsync([
            "asset", "model", "create",
            "--category-id", categoryId.ToString(),
            "--brand", "ThinkPad",
            "--model-name", "X1 Carbon Gen 12",
            "--specs", "32GB / 1TB NVMe",
            "--json"
        ]);
        Assert.AreEqual(0, modelRes.ProgramReturn, modelRes.StdErr);
        var modelId = JObject.Parse(modelRes.StdOut)["model"]!.Value<int>("id");

        var locRes = await EmplCommandApp.Create(adminEnv).TestRunAsync([
            "asset", "location", "create", "--name", "HQ Storage Room A", "--json"
        ]);
        Assert.AreEqual(0, locRes.ProgramReturn, locRes.StdErr);
        var locationId = JObject.Parse(locRes.StdOut)["location"]!.Value<int>("id");

        var vendorRes = await EmplCommandApp.Create(adminEnv).TestRunAsync([
            "asset", "vendor", "create", "--name", "Lenovo Direct", "--contact", "sales@lenovo.example", "--json"
        ]);
        Assert.AreEqual(0, vendorRes.ProgramReturn, vendorRes.StdErr);
        var vendorId = JObject.Parse(vendorRes.StdOut)["vendor"]!.Value<int>("id");

        // 2. Create physical asset with local invoice upload.
        var invoiceFile = Path.Combine(_tempDir, "laptop-invoice.pdf");
        await File.WriteAllBytesAsync(invoiceFile, Encoding.UTF8.GetBytes("%PDF-1.4 laptop-invoice"));

        var assetTag = $"LAP-{Guid.NewGuid():N}"[..12];
        var createAssetRes = await EmplCommandApp.Create(adminEnv).TestRunAsync([
            "asset", "create",
            "--tag", assetTag,
            "--model-id", modelId.ToString(),
            "--serial", "SN-X1-998877",
            "--location-id", locationId.ToString(),
            "--vendor-id", vendorId.ToString(),
            "--purchase-price", "12999.50",
            "--purchase-date", "2026-10-01",
            "--invoice-file", invoiceFile,
            "--reimbursed",
            "--json"
        ]);
        Assert.AreEqual(0, createAssetRes.ProgramReturn, createAssetRes.StdErr);
        var assetJson = JObject.Parse(createAssetRes.StdOut)["asset"]!;
        var assetId = Guid.Parse(assetJson.Value<string>("id")!);
        Assert.AreEqual("Idle", assetJson.Value<string>("status"));
        Assert.IsFalse(string.IsNullOrWhiteSpace(assetJson.Value<string>("invoiceFileUrl")));

        // Duplicate asset tag is rejected with Conflict.
        var dupEx = await Assert.ThrowsExactlyAsync<AiurUnexpectedServerResponseException>(() =>
            adminClient.CreateAssetAsync(new CreateAssetRequest
            {
                AssetTag = assetTag,
                ModelId = modelId
            }));
        Assert.AreEqual(Code.Conflict, dupEx.Response.Code);

        // Regular employee cannot list admin inventory.
        var noPermEx = await Assert.ThrowsExactlyAsync<AiurUnexpectedServerResponseException>(() =>
            empClient.ListAssetsAsync());
        Assert.AreEqual(Code.Unauthorized, noPermEx.Response.Code);

        // 3. Assign -> Employee sees it -> Rejects -> Back to Idle.
        var assignRes = await EmplCommandApp.Create(adminEnv).TestRunAsync([
            "asset", "assign", "--id", assetId.ToString(), "--assignee-id", empId, "--notes", "First delivery", "--json"
        ]);
        Assert.AreEqual(0, assignRes.ProgramReturn, assignRes.StdErr);
        Assert.AreEqual("PendingAccept", JObject.Parse(assignRes.StdOut)["asset"]!.Value<string>("status"));

        var mineRes = await EmplCommandApp.Create(empEnv).TestRunAsync(["asset", "mine", "--json"]);
        Assert.AreEqual(0, mineRes.ProgramReturn, mineRes.StdErr);
        Assert.IsTrue(JObject.Parse(mineRes.StdOut)["assets"]!.Any(i => i.Value<string>("id") == assetId.ToString()));

        // Another employee cannot view emp's asset.
        var otherGetEx = await Assert.ThrowsExactlyAsync<AiurUnexpectedServerResponseException>(() =>
            otherClient.GetMyAssetAsync(assetId));
        Assert.AreEqual(Code.NotFound, otherGetEx.Response.Code);

        var rejectRes = await EmplCommandApp.Create(empEnv).TestRunAsync([
            "asset", "reject", "--id", assetId.ToString(), "--reason", "Wrong keyboard layout", "--json"
        ]);
        Assert.AreEqual(0, rejectRes.ProgramReturn, rejectRes.StdErr);
        Assert.AreEqual("Idle", JObject.Parse(rejectRes.StdOut)["asset"]!.Value<string>("status"));

        // 4. Re-assign -> Employee confirms -> InUse -> Admin returns -> Idle.
        var reAssignRes = await EmplCommandApp.Create(adminEnv).TestRunAsync([
            "asset", "assign", "--id", assetId.ToString(), "--assignee-id", empId, "--notes", "Correct US layout", "--json"
        ]);
        Assert.AreEqual(0, reAssignRes.ProgramReturn, reAssignRes.StdErr);

        var confirmRes = await EmplCommandApp.Create(empEnv).TestRunAsync([
            "asset", "confirm", "--id", assetId.ToString(), "--json"
        ]);
        Assert.AreEqual(0, confirmRes.ProgramReturn, confirmRes.StdErr);
        Assert.AreEqual("InUse", JObject.Parse(confirmRes.StdOut)["asset"]!.Value<string>("status"));

        var detailRes = await EmplCommandApp.Create(adminEnv).TestRunAsync([
            "asset", "get", "--id", assetId.ToString(), "--json"
        ]);
        Assert.AreEqual(0, detailRes.ProgramReturn, detailRes.StdErr);
        Assert.IsTrue(JObject.Parse(detailRes.StdOut)["histories"]!.Count() >= 4);

        var returnRes = await EmplCommandApp.Create(adminEnv).TestRunAsync([
            "asset", "return", "--id", assetId.ToString(), "--location-id", locationId.ToString(), "--reason", "Upgraded", "--json"
        ]);
        Assert.AreEqual(0, returnRes.ProgramReturn, returnRes.StdErr);
        Assert.AreEqual("Idle", JObject.Parse(returnRes.StdOut)["asset"]!.Value<string>("status"));

        // Category deletion blocked while model references it.
        var delCatEx = await Assert.ThrowsExactlyAsync<AiurUnexpectedServerResponseException>(() =>
            adminClient.DeleteAssetCategoryAsync(categoryId));
        Assert.AreEqual(Code.Conflict, delCatEx.Response.Code);
    }

    [TestMethod]
    public async Task IntangibleAssetsLifecycleAndPasswordRedactionEndToEnd()
    {
        var (_, _, assetAdminKey, _) = await RegisterUserWithApiKeyAsync(
            "Intangible Admin Key",
            AppPermissionNames.CanManageAssets);
        var (empId, _, empKey, _) = await RegisterUserWithApiKeyAsync("Intangible Employee Key");

        var adminEnv = CreateEnv(assetAdminKey);
        var empEnv = CreateEnv(empKey);
        using var empSdk = CreateSdkClient(empKey).Provider;
        var empClient = empSdk.GetRequiredService<EmployeeCenterApiClient>();

        var invoiceFile = Path.Combine(_tempDir, "domain-invoice.pdf");
        await File.WriteAllBytesAsync(invoiceFile, Encoding.UTF8.GetBytes("%PDF-1.4 domain-invoice"));

        // 1. Create public + assigned intangible asset with password & invoice.
        var createRes = await EmplCommandApp.Create(adminEnv).TestRunAsync([
            "intangible", "create",
            "--name", "example-corp.ai",
            "--type", "Domain",
            "--status", "Active",
            "--supplier", "Cloudflare Registrar",
            "--account", "ops@example-corp.ai",
            "--password", "TopSecretRegistrar#2026",
            "--purchase-price", "68.00",
            "--currency", "USD",
            "--invoice-file", invoiceFile,
            "--assignee-id", empId,
            "--public",
            "--json"
        ]);
        Assert.AreEqual(0, createRes.ProgramReturn, createRes.StdErr);
        var created = JObject.Parse(createRes.StdOut)["asset"]!;
        var id = Guid.Parse(created.Value<string>("id")!);
        Assert.IsTrue(created.Value<bool>("hasPassword"));
        Assert.IsNull(created.Value<string>("password"));

        // 2. Employee self-service ALWAYS redacts password.
        var mineRes = await EmplCommandApp.Create(empEnv).TestRunAsync(["intangible", "mine", "--json"]);
        Assert.AreEqual(0, mineRes.ProgramReturn, mineRes.StdErr);
        var mineJson = JObject.Parse(mineRes.StdOut);
        Assert.IsTrue(mineJson["assignedToMe"]!.Any(a => a.Value<string>("id") == id.ToString()));
        Assert.IsTrue(mineJson["publicAssets"]!.Any(a => a.Value<string>("id") == id.ToString()));

        var myGetRes = await EmplCommandApp.Create(empEnv).TestRunAsync([
            "intangible", "my-get", "--id", id.ToString(), "--json"
        ]);
        Assert.AreEqual(0, myGetRes.ProgramReturn, myGetRes.StdErr);
        var myAsset = JObject.Parse(myGetRes.StdOut)["asset"]!;
        Assert.IsTrue(myAsset.Value<bool>("hasPassword"));
        Assert.IsNull(myAsset.Value<string>("password"));

        // Non-admin blocked from admin endpoint.
        var noPermEx = await Assert.ThrowsExactlyAsync<AiurUnexpectedServerResponseException>(() =>
            empClient.GetIntangibleAssetAsync(id, includePassword: true));
        Assert.AreEqual(Code.Unauthorized, noPermEx.Response.Code);

        // 3. Admin explicit --include-password reveals secret; default omits it.
        var adminGetDefault = await EmplCommandApp.Create(adminEnv).TestRunAsync([
            "intangible", "get", "--id", id.ToString(), "--json"
        ]);
        Assert.AreEqual(0, adminGetDefault.ProgramReturn, adminGetDefault.StdErr);
        Assert.IsNull(JObject.Parse(adminGetDefault.StdOut)["asset"]!.Value<string>("password"));

        var adminGetSecret = await EmplCommandApp.Create(adminEnv).TestRunAsync([
            "intangible", "get", "--id", id.ToString(), "--include-password", "--json"
        ]);
        Assert.AreEqual(0, adminGetSecret.ProgramReturn, adminGetSecret.StdErr);
        Assert.AreEqual("TopSecretRegistrar#2026", JObject.Parse(adminGetSecret.StdOut)["asset"]!.Value<string>("password"));

        // 4. Update (--clear-password) and delete.
        var updateRes = await EmplCommandApp.Create(adminEnv).TestRunAsync([
            "intangible", "update", "--id", id.ToString(), "--clear-password", "--status", "Suspended", "--json"
        ]);
        Assert.AreEqual(0, updateRes.ProgramReturn, updateRes.StdErr);
        var updated = JObject.Parse(updateRes.StdOut)["asset"]!;
        Assert.IsFalse(updated.Value<bool>("hasPassword"));
        Assert.AreEqual("Suspended", updated.Value<string>("status"));

        var deleteRes = await EmplCommandApp.Create(adminEnv).TestRunAsync([
            "intangible", "delete", "--id", id.ToString(), "--json"
        ]);
        Assert.AreEqual(0, deleteRes.ProgramReturn, deleteRes.StdErr);
    }

    [TestMethod]
    public async Task ServersServicesDataQualityDomainAliasesAndAuditEndToEnd()
    {
        var (_, _, noPermKey, _) = await RegisterUserWithApiKeyAsync("No Infra Perm Key");
        var (_, _, infraViewerKey, _) = await RegisterUserWithApiKeyAsync(
            "Infra Viewer Key",
            AppPermissionNames.CanViewInfrastructure,
            AppPermissionNames.CanViewServiceAudit);
        var (_, _, infraAdminKey, _) = await RegisterUserWithApiKeyAsync(
            "Infra Admin Key",
            AppPermissionNames.CanViewInfrastructure,
            AppPermissionNames.CanManageInfrastructure,
            AppPermissionNames.CanViewServiceAudit,
            AppPermissionNames.CanRunServiceAudit);

        var adminEnv = CreateEnv(infraAdminKey);
        var viewerEnv = CreateEnv(infraViewerKey);
        using var noPermSdk = CreateSdkClient(noPermKey).Provider;
        var noPermClient = noPermSdk.GetRequiredService<EmployeeCenterApiClient>();
        using var viewerSdk = CreateSdkClient(infraViewerKey).Provider;
        var viewerClient = viewerSdk.GetRequiredService<EmployeeCenterApiClient>();
        using var adminSdk = CreateSdkClient(infraAdminKey).Provider;
        var adminClient = adminSdk.GetRequiredService<EmployeeCenterApiClient>();

        // 1. Strict permission checks.
        var noViewEx = await Assert.ThrowsExactlyAsync<AiurUnexpectedServerResponseException>(() =>
            noPermClient.ListServersAsync());
        Assert.AreEqual(Code.Unauthorized, noViewEx.Response.Code);

        var viewerMutateEx = await Assert.ThrowsExactlyAsync<AiurUnexpectedServerResponseException>(() =>
            viewerClient.CreateServerAsync(new CreateServerRequest { Hostname = "blocked.example.com" }));
        Assert.AreEqual(Code.Unauthorized, viewerMutateEx.Response.Code);

        // 2. Providers, DNS providers, Servers & optimistic concurrency.
        var provRes = await EmplCommandApp.Create(adminEnv).TestRunAsync([
            "server", "provider", "create", "--name", "Hetzner Cloud", "--json"
        ]);
        Assert.AreEqual(0, provRes.ProgramReturn, provRes.StdErr);
        var providerId = JObject.Parse(provRes.StdOut)["provider"]!.Value<int>("id");

        var dnsProvRes = await EmplCommandApp.Create(adminEnv).TestRunAsync([
            "service", "dns-provider", "create", "--name", "Cloudflare", "--description", "Primary DNS", "--json"
        ]);
        Assert.AreEqual(0, dnsProvRes.ProgramReturn, dnsProvRes.StdErr);
        var dnsProviderId = JObject.Parse(dnsProvRes.StdOut)["dnsProvider"]!.Value<int>("id");

        var srvARes = await EmplCommandApp.Create(adminEnv).TestRunAsync([
            "server", "create",
            "--hostname", "node-a.infra.example",
            "--ip", "203.0.113.10",
            "--provider-id", providerId.ToString(),
            "--json"
        ]);
        Assert.AreEqual(0, srvARes.ProgramReturn, srvARes.StdErr);
        var serverAId = JObject.Parse(srvARes.StdOut)["server"]!.Value<int>("id");

        var srvBRes = await EmplCommandApp.Create(adminEnv).TestRunAsync([
            "server", "create",
            "--hostname", "node-b.infra.example",
            "--ip", "203.0.113.20",
            "--provider-id", providerId.ToString(),
            "--json"
        ]);
        Assert.AreEqual(0, srvBRes.ProgramReturn, srvBRes.StdErr);
        var serverBId = JObject.Parse(srvBRes.StdOut)["server"]!.Value<int>("id");

        // Stale concurrency token rejected with Conflict.
        var staleTokenEx = await Assert.ThrowsExactlyAsync<AiurUnexpectedServerResponseException>(() =>
            adminClient.UpdateServerAsync(serverAId, new UpdateServerRequest
            {
                Hostname = "node-a-updated.infra.example",
                ConcurrencyToken = "stale-token"
            }));
        Assert.AreEqual(Code.Conflict, staleTokenEx.Response.Code);

        // 3. Services CRUD, alternative cycle check, summary, data-quality, soft-retire guard.
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var primaryDomain = $"portal-{suffix}.example.com";
        var mirrorDomain = $"portal-cn-{suffix}.example.com";
        var legacyDomain = $"legacy-{suffix}.example.com";

        var svc1Res = await EmplCommandApp.Create(adminEnv).TestRunAsync([
            "service", "create",
            "--name", "Portal Primary",
            "--domain", primaryDomain,
            "--server-id", serverAId.ToString(),
            "--dns-provider-id", dnsProviderId.ToString(),
            "--protocols", "HTTPS",
            "--authentik",
            "--self-developed",
            "--json"
        ]);
        Assert.AreEqual(0, svc1Res.ProgramReturn, svc1Res.StdErr);
        var svc1Id = JObject.Parse(svc1Res.StdOut)["service"]!.Value<int>("id");

        var svc2Res = await EmplCommandApp.Create(adminEnv).TestRunAsync([
            "service", "create",
            "--name", "Portal Mirror",
            "--domain", mirrorDomain,
            "--server-id", serverBId.ToString(),
            "--dns-provider-id", dnsProviderId.ToString(),
            "--alternative-service-id", svc1Id.ToString(),
            "--purpose", "Domestic",
            "--json"
        ]);
        Assert.AreEqual(0, svc2Res.ProgramReturn, svc2Res.StdErr);
        var svc2Id = JObject.Parse(svc2Res.StdOut)["service"]!.Value<int>("id");

        // Alternative cycle (svc1 -> svc2 -> svc1) rejected.
        var cycleEx = await Assert.ThrowsExactlyAsync<AiurBadApiInputException>(() =>
            adminClient.UpdateServiceAsync(svc1Id, new UpdateServiceRequest
            {
                AlternativeServiceId = svc2Id
            }));
        Assert.AreEqual(Code.InvalidInput, cycleEx.Response.Code);

        // Retiring serverA while active svc1 references it is blocked with Conflict.
        var retireBlockedEx = await Assert.ThrowsExactlyAsync<AiurUnexpectedServerResponseException>(() =>
            adminClient.RetireServerAsync(serverAId));
        Assert.AreEqual(Code.Conflict, retireBlockedEx.Response.Code);

        // Summary & data-quality scan via CLI.
        var summaryRes = await EmplCommandApp.Create(viewerEnv).TestRunAsync(["service", "summary", "--json"]);
        Assert.AreEqual(0, summaryRes.ProgramReturn, summaryRes.StdErr);
        Assert.IsTrue(JObject.Parse(summaryRes.StdOut).Value<int>("totalServices") >= 2);

        var dqRes = await EmplCommandApp.Create(adminEnv).TestRunAsync(["service", "data-quality", "--json"]);
        Assert.AreEqual(0, dqRes.ProgramReturn, dqRes.StdErr);
        Assert.IsNotNull(JObject.Parse(dqRes.StdOut)["issues"]);

        // Retire svc1, then retire serverA cleanly.
        var retireSvc1Res = await EmplCommandApp.Create(adminEnv).TestRunAsync([
            "service", "retire", "--id", svc1Id.ToString(), "--json"
        ]);
        Assert.AreEqual(0, retireSvc1Res.ProgramReturn, retireSvc1Res.StdErr);
        Assert.IsNotNull(JObject.Parse(retireSvc1Res.StdOut)["service"]!.Value<DateTime?>("retiredAt"));

        var retireSrvARes = await EmplCommandApp.Create(adminEnv).TestRunAsync([
            "server", "retire", "--id", serverAId.ToString(), "--json"
        ]);
        Assert.AreEqual(0, retireSrvARes.ProgramReturn, retireSrvARes.StdErr);
        Assert.IsNotNull(JObject.Parse(retireSrvARes.StdOut)["server"]!.Value<DateTime?>("retiredAt"));

        // 4. Domain Aliases (requires current UnknownDns audit finding) + Service Audit.
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var now = DateTime.UtcNow;
            var latestCompleted = await db.ServiceAuditRuns
                .Where(r => r.CompletedAt != null)
                .Select(r => r.CompletedAt)
                .MaxAsync();
            var completedAt = latestCompleted.HasValue && latestCompleted.Value >= now
                ? latestCompleted.Value.AddSeconds(1)
                : now;

            var run = new ServiceAuditRun
            {
                Status = ServiceAuditRunStatus.Succeeded,
                RequestedAt = completedAt,
                StartedAt = completedAt,
                CompletedAt = completedAt,
                ZoneCount = 1,
                RecordCount = 2,
                WarningCount = 1,
                Issues =
                [
                    new ServiceAuditIssue
                    {
                        Type = nameof(DnsAuditIssueType.UnknownDns),
                        Severity = "Warning",
                        Domain = legacyDomain,
                        Details = "Unknown DNS record seeded for Phase 4 test"
                    }
                ]
            };
            db.ServiceAuditRuns.Add(run);
            await db.SaveChangesAsync();
        }

        // Domain not in UnknownDns findings is rejected.
        var notUnknownEx = await Assert.ThrowsExactlyAsync<AiurBadApiInputException>(() =>
            adminClient.CreateDomainAliasAsync(new CreateDomainAliasRequest
            {
                Domain = $"untracked-{suffix}.example.com",
                TargetServiceId = svc2Id,
                Type = "HttpRedirect",
                TargetUrl = $"https://{mirrorDomain}"
            }));
        Assert.AreEqual(Code.InvalidInput, notUnknownEx.Response.Code);

        // Domain in UnknownDns findings succeeds via CLI, then update & delete.
        var aliasCreateRes = await EmplCommandApp.Create(adminEnv).TestRunAsync([
            "domain-alias", "create",
            "--domain", legacyDomain,
            "--target-service-id", svc2Id.ToString(),
            "--type", "HttpRedirect",
            "--target-url", $"https://{mirrorDomain}",
            "--json"
        ]);
        Assert.AreEqual(0, aliasCreateRes.ProgramReturn, aliasCreateRes.StdErr);
        var aliasId = JObject.Parse(aliasCreateRes.StdOut)["domainAlias"]!.Value<int>("id");

        var aliasUpdateRes = await EmplCommandApp.Create(adminEnv).TestRunAsync([
            "domain-alias", "update",
            "--id", aliasId.ToString(),
            "--type", "Cname",
            "--json"
        ]);
        Assert.AreEqual(0, aliasUpdateRes.ProgramReturn, aliasUpdateRes.StdErr);
        Assert.AreEqual("Cname", JObject.Parse(aliasUpdateRes.StdOut)["domainAlias"]!.Value<string>("type"));

        var aliasListRes = await EmplCommandApp.Create(viewerEnv).TestRunAsync(["domain-alias", "list", "--json"]);
        Assert.AreEqual(0, aliasListRes.ProgramReturn, aliasListRes.StdErr);
        Assert.IsTrue(JObject.Parse(aliasListRes.StdOut)["domainAliases"]!.Any(a => a.Value<int>("id") == aliasId));

        var aliasDelRes = await EmplCommandApp.Create(adminEnv).TestRunAsync([
            "domain-alias", "delete", "--id", aliasId.ToString(), "--json"
        ]);
        Assert.AreEqual(0, aliasDelRes.ProgramReturn, aliasDelRes.StdErr);

        // 5. Service Audit status (viewer), settings & refresh (runner).
        var auditStatusRes = await EmplCommandApp.Create(viewerEnv).TestRunAsync(["service-audit", "status", "--json"]);
        Assert.AreEqual(0, auditStatusRes.ProgramReturn, auditStatusRes.StdErr);
        Assert.IsTrue(JObject.Parse(auditStatusRes.StdOut)["recentRuns"]!.Any());

        var viewerRefreshEx = await Assert.ThrowsExactlyAsync<AiurUnexpectedServerResponseException>(() =>
            viewerClient.RefreshServiceAuditAsync());
        Assert.AreEqual(Code.Unauthorized, viewerRefreshEx.Response.Code);

        var setSettingsRes = await EmplCommandApp.Create(adminEnv).TestRunAsync([
            "service-audit", "set-settings",
            "--audit-all-zones", "false",
            "--include-zone", "example.com",
            "--exclude-domain", "skip.example.com",
            "--json"
        ]);
        Assert.AreEqual(0, setSettingsRes.ProgramReturn, setSettingsRes.StdErr);
        var settingsJson = JObject.Parse(setSettingsRes.StdOut);
        Assert.IsFalse(settingsJson.Value<bool>("auditAllZones"));
        CollectionAssert.Contains(settingsJson["includedZones"]!.Values<string>().ToList(), "example.com");
        CollectionAssert.Contains(settingsJson["excludedDomains"]!.Values<string>().ToList(), "skip.example.com");

        var refreshRes = await EmplCommandApp.Create(adminEnv).TestRunAsync(["service-audit", "refresh", "--json"]);
        Assert.AreEqual(0, refreshRes.ProgramReturn, refreshRes.StdErr);
        Assert.IsTrue(JObject.Parse(refreshRes.StdOut).Value<long>("runId") > 0);
    }

    [TestMethod]
    public async Task SshKeysSelfServiceAdminAndFiveKeyLimitEndToEnd()
    {
        var (empId, _, empKey, _) = await RegisterUserWithApiKeyAsync("SSH Employee Key");
        var (_, _, otherKey, _) = await RegisterUserWithApiKeyAsync("SSH Other User Key");
        var (_, _, sshAdminKey, _) = await RegisterUserWithApiKeyAsync(
            "SSH Admin Key",
            AppPermissionNames.CanManageSshKeys);

        var empEnv = CreateEnv(empKey);
        var adminEnv = CreateEnv(sshAdminKey);
        using var empSdk = CreateSdkClient(empKey).Provider;
        var empClient = empSdk.GetRequiredService<EmployeeCenterApiClient>();
        using var otherSdk = CreateSdkClient(otherKey).Provider;
        var otherClient = otherSdk.GetRequiredService<EmployeeCenterApiClient>();

        // 1. Create key from .pub file via CLI.
        var pubFile = Path.Combine(_tempDir, "id_ed25519.pub");
        await File.WriteAllTextAsync(pubFile, "ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAIMockKey1 emp@workstation");

        var create1 = await EmplCommandApp.Create(empEnv).TestRunAsync([
            "ssh-key", "create", "--name", "Workstation", "--public-key-file", pubFile, "--json"
        ]);
        Assert.AreEqual(0, create1.ProgramReturn, create1.StdErr);
        var key1Id = JObject.Parse(create1.StdOut)["key"]!.Value<int>("id");

        // Update label via CLI.
        var update1 = await EmplCommandApp.Create(empEnv).TestRunAsync([
            "ssh-key", "update", "--id", key1Id.ToString(), "--name", "Main Workstation", "--json"
        ]);
        Assert.AreEqual(0, update1.ProgramReturn, update1.StdErr);
        Assert.AreEqual("Main Workstation", JObject.Parse(update1.StdOut)["key"]!.Value<string>("name"));

        // Other user cannot view or delete emp's key or list with --user-id.
        var otherListEx = await Assert.ThrowsExactlyAsync<AiurUnexpectedServerResponseException>(() =>
            otherClient.ListSshKeysAsync(empId));
        Assert.AreEqual(Code.Unauthorized, otherListEx.Response.Code);

        var otherGetEx = await Assert.ThrowsExactlyAsync<AiurUnexpectedServerResponseException>(() =>
            otherClient.GetSshKeyAsync(key1Id));
        Assert.AreEqual(Code.Unauthorized, otherGetEx.Response.Code);

        // 2. Reach 5-key maximum, verify 6th fails with Conflict.
        for (var i = 2; i <= 5; i++)
        {
            await empClient.CreateSshKeyAsync(new CreateSshKeyRequest
            {
                Name = $"Key #{i}",
                PublicKey = $"ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAIMockKey{i} emp@host{i}"
            });
        }

        var limitEx = await Assert.ThrowsExactlyAsync<AiurUnexpectedServerResponseException>(() =>
            empClient.CreateSshKeyAsync(new CreateSshKeyRequest
            {
                Name = "Key #6",
                PublicKey = "ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAIMockKey6 emp@host6"
            }));
        Assert.AreEqual(Code.Conflict, limitEx.Response.Code);

        // 3. Admin with CanManageSshKeys lists and deletes one key for employee, then adds replacement.
        var adminList = await EmplCommandApp.Create(adminEnv).TestRunAsync([
            "ssh-key", "list", "--user-id", empId, "--json"
        ]);
        Assert.AreEqual(0, adminList.ProgramReturn, adminList.StdErr);
        Assert.AreEqual(5, JObject.Parse(adminList.StdOut)["keys"]!.Count());

        var adminDel = await EmplCommandApp.Create(adminEnv).TestRunAsync([
            "ssh-key", "delete", "--id", key1Id.ToString(), "--json"
        ]);
        Assert.AreEqual(0, adminDel.ProgramReturn, adminDel.StdErr);

        var adminAdd = await EmplCommandApp.Create(adminEnv).TestRunAsync([
            "ssh-key", "create",
            "--user-id", empId,
            "--name", "Admin Provisioned Key",
            "--public-key", "ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAIMockKeyReplacement admin@provisioned",
            "--json"
        ]);
        Assert.AreEqual(0, adminAdd.ProgramReturn, adminAdd.StdErr);
        Assert.AreEqual(empId, JObject.Parse(adminAdd.StdOut)["key"]!.Value<string>("ownerId"));
    }

    [TestMethod]
    public async Task PasswordsVaultEncryptionSharesAndAttachmentEndToEnd()
    {
        var (_, _, ownerKey, _) = await RegisterUserWithApiKeyAsync(
            "Password Owner Key",
            AppPermissionNames.CanAddGlobalPassword);
        var (readerId, _, readerKey, _) = await RegisterUserWithApiKeyAsync("Password Reader Key");
        var (_, _, editorKey, editorRoleId) = await RegisterUserWithApiKeyAsync(
            "Password Editor Role Key",
            AppPermissionNames.CanReadUsers);
        var (_, _, vaultAdminKey, _) = await RegisterUserWithApiKeyAsync(
            "Password Vault Admin Key",
            AppPermissionNames.CanManageAnyPassword);

        var ownerEnv = CreateEnv(ownerKey);
        var readerEnv = CreateEnv(readerKey);
        var editorEnv = CreateEnv(editorKey);
        var vaultAdminEnv = CreateEnv(vaultAdminKey);

        using var readerSdk = CreateSdkClient(readerKey).Provider;
        var readerClient = readerSdk.GetRequiredService<EmployeeCenterApiClient>();

        // 1. User without CanAddGlobalPassword cannot create passwords or list --all.
        var noCreateEx = await Assert.ThrowsExactlyAsync<AiurUnexpectedServerResponseException>(() =>
            readerClient.CreatePasswordAsync(new CreatePasswordRequest
            {
                Title = "Denied",
                Secret = "secret"
            }));
        Assert.AreEqual(Code.Unauthorized, noCreateEx.Response.Code);

        var noAllEx = await Assert.ThrowsExactlyAsync<AiurUnexpectedServerResponseException>(() =>
            readerClient.ListPasswordsAsync(all: true));
        Assert.AreEqual(Code.Unauthorized, noAllEx.Response.Code);

        // 2. Owner creates password with local attachment file; verify encryption at rest in DB.
        var attachFile = Path.Combine(_tempDir, "recovery-codes.txt");
        await File.WriteAllTextAsync(attachFile, "RECOVERY-CODE-1234-5678");

        const string initialSecret = "VaultP@ss#2026-Initial";
        var createRes = await EmplCommandApp.Create(ownerEnv).TestRunAsync([
            "password", "create",
            "--title", "Production Root Breakglass",
            "--account", "root@prod",
            "--secret", initialSecret,
            "--note", "Use only during P0 outage",
            "--file", attachFile,
            "--json"
        ]);
        Assert.AreEqual(0, createRes.ProgramReturn, createRes.StdErr);
        var created = JObject.Parse(createRes.StdOut)["password"]!;
        var passwordId = Guid.Parse(created.Value<string>("id")!);
        Assert.AreEqual(initialSecret, created.Value<string>("secret"));
        Assert.IsFalse(string.IsNullOrWhiteSpace(created.Value<string>("filePath")));

        // Verify DB does NOT store plaintext secret.
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var entity = await db.Passwords.FindAsync(passwordId);
            Assert.IsNotNull(entity);
            Assert.AreNotEqual(initialSecret, entity.Secret);
            Assert.IsFalse(entity.Secret.Contains(initialSecret, StringComparison.Ordinal));
        }

        // Unshared user cannot read.
        var unsharedEx = await Assert.ThrowsExactlyAsync<AiurUnexpectedServerResponseException>(() =>
            readerClient.GetPasswordAsync(passwordId));
        Assert.AreEqual(Code.Unauthorized, unsharedEx.Response.Code);

        // 3. Share ReadOnly with reader user; reader can list & get, cannot edit or delete.
        var addUserShareRes = await EmplCommandApp.Create(ownerEnv).TestRunAsync([
            "password", "share", "add",
            "--password-id", passwordId.ToString(),
            "--user-id", readerId,
            "--permission", "ReadOnly",
            "--json"
        ]);
        Assert.AreEqual(0, addUserShareRes.ProgramReturn, addUserShareRes.StdErr);
        var readerShareId = Guid.Parse(JObject.Parse(addUserShareRes.StdOut)["share"]!.Value<string>("id")!);

        var readerGetRes = await EmplCommandApp.Create(readerEnv).TestRunAsync([
            "password", "get", "--id", passwordId.ToString(), "--json"
        ]);
        Assert.AreEqual(0, readerGetRes.ProgramReturn, readerGetRes.StdErr);
        Assert.AreEqual(initialSecret, JObject.Parse(readerGetRes.StdOut)["password"]!.Value<string>("secret"));

        var readerEditEx = await Assert.ThrowsExactlyAsync<AiurUnexpectedServerResponseException>(() =>
            readerClient.UpdatePasswordAsync(passwordId, new UpdatePasswordRequest { Title = "Hacked", Secret = "x" }));
        Assert.AreEqual(Code.Unauthorized, readerEditEx.Response.Code);

        var readerDelEx = await Assert.ThrowsExactlyAsync<AiurUnexpectedServerResponseException>(() =>
            readerClient.DeletePasswordAsync(passwordId));
        Assert.AreEqual(Code.Unauthorized, readerDelEx.Response.Code);

        // 4. Share Editable with editor's role; editor can rotate secret.
        var addRoleShareRes = await EmplCommandApp.Create(ownerEnv).TestRunAsync([
            "password", "share", "add",
            "--password-id", passwordId.ToString(),
            "--role-id", editorRoleId!,
            "--permission", "Editable",
            "--json"
        ]);
        Assert.AreEqual(0, addRoleShareRes.ProgramReturn, addRoleShareRes.StdErr);

        const string rotatedSecret = "VaultP@ss#2026-Rotated";
        var editorRotateRes = await EmplCommandApp.Create(editorEnv).TestRunAsync([
            "password", "update",
            "--id", passwordId.ToString(),
            "--secret", rotatedSecret,
            "--json"
        ]);
        Assert.AreEqual(0, editorRotateRes.ProgramReturn, editorRotateRes.StdErr);
        Assert.AreEqual(rotatedSecret, JObject.Parse(editorRotateRes.StdOut)["password"]!.Value<string>("secret"));

        // 5. Remove reader's share -> reader immediately loses access.
        var removeShareRes = await EmplCommandApp.Create(ownerEnv).TestRunAsync([
            "password", "share", "remove",
            "--password-id", passwordId.ToString(),
            "--share-id", readerShareId.ToString(),
            "--json"
        ]);
        Assert.AreEqual(0, removeShareRes.ProgramReturn, removeShareRes.StdErr);

        var revokedEx = await Assert.ThrowsExactlyAsync<AiurUnexpectedServerResponseException>(() =>
            readerClient.GetPasswordAsync(passwordId));
        Assert.AreEqual(Code.Unauthorized, revokedEx.Response.Code);

        // 6. Vault admin (--all) lists all passwords and deletes it cleanly.
        var adminListAllRes = await EmplCommandApp.Create(vaultAdminEnv).TestRunAsync([
            "password", "list", "--all", "--json"
        ]);
        Assert.AreEqual(0, adminListAllRes.ProgramReturn, adminListAllRes.StdErr);
        Assert.IsTrue(JObject.Parse(adminListAllRes.StdOut)["allPasswords"]!.Any(p => p.Value<string>("id") == passwordId.ToString()));

        var adminDelRes = await EmplCommandApp.Create(vaultAdminEnv).TestRunAsync([
            "password", "delete", "--id", passwordId.ToString(), "--json"
        ]);
        Assert.AreEqual(0, adminDelRes.ProgramReturn, adminDelRes.StdErr);
    }

    private sealed class StaticTokenProvider(string token) : IEmployeeCenterAccessTokenProvider
    {
        public ValueTask<string?> GetAccessTokenAsync(CancellationToken cancellationToken = default) =>
            ValueTask.FromResult<string?>(token);
    }
}
