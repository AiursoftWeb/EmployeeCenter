using System.Globalization;
using System.Net.Http.Headers;
using Aiursoft.AiurProtocol.Models;
using Aiursoft.EmployeeCenter.Authorization;
using Aiursoft.EmployeeCenter.SDK.Models;
using Aiursoft.EmployeeCenter.Services.Authentication;
using AngleSharp.Html.Parser;
using Newtonsoft.Json;

namespace Aiursoft.EmployeeCenter.Tests.IntegrationTests;

[TestClass]
public class PersonalApiKeyTests : TestBase
{
    private async Task<(int Id, string RawKey)> CreateApiKeyViaUiAsync(string name = "CLI Key", int expirationDays = 365)
    {
        var response = await PostForm("/ApiKeys/Create", new Dictionary<string, string>
        {
            ["Name"] = name,
            ["ExpirationDays"] = expirationDays.ToString(CultureInfo.InvariantCulture)
        });
        Assert.AreEqual(HttpStatusCode.Found, response.StatusCode);
        var location = response.Headers.Location?.OriginalString ?? string.Empty;
        var match = Regex.Match(location, @"/ApiKeys/Usage/(\d+)$", RegexOptions.IgnoreCase);
        Assert.IsTrue(match.Success, $"Expected redirect to /ApiKeys/Usage/{{id}}, got: {location}");
        var id = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);

        var usageResponse = await Http.GetAsync($"/ApiKeys/Usage/{id}");
        usageResponse.EnsureSuccessStatusCode();
        var html = await usageResponse.Content.ReadAsStringAsync();
        using var doc = new HtmlParser().ParseDocument(html);
        var code = doc.QuerySelector("#new-api-key")?.TextContent.Trim();
        Assert.IsNotNull(code, "Expected #new-api-key element on first Usage view render.");
        StringAssert.StartsWith(code, ApiKeyAuthenticationHandler.TokenPrefix);
        Assert.AreEqual(ApiKeyAuthenticationHandler.TokenPrefix.Length + 64, code.Length);
        return (id, code);
    }

    private HttpClient CreateBearerClient(string? rawKey)
    {
        var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
        {
            BaseAddress = Http.BaseAddress
        };
        if (rawKey != null)
        {
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", rawKey);
        }

        return client;
    }

    [TestMethod]
    public async Task FiveViewLifecycle_CreateOneTimeRevealEditWithoutRotationAndRevoke()
    {
        await LoginAsAdmin();

        // Index renders and Manage sidebar links to API Keys.
        var indexRes = await Http.GetAsync("/ApiKeys");
        indexRes.EnsureSuccessStatusCode();
        StringAssert.Contains(await indexRes.Content.ReadAsStringAsync(), "Create New Key");

        var manageHtml = await (await Http.GetAsync("/Manage/ChangeBankInfo")).Content.ReadAsStringAsync();
        StringAssert.Contains(manageHtml, "/ApiKeys");

        // Create -> redirects to Usage and reveals plaintext secret exactly once.
        var (keyId, rawKey) = await CreateApiKeyViaUiAsync("Finance Bot", 36500);

        // Reloading Usage must NOT expose the plaintext secret again.
        var secondUsageHtml = await (await Http.GetAsync($"/ApiKeys/Usage/{keyId}")).Content.ReadAsStringAsync();
        Assert.DoesNotContain(rawKey, secondUsageHtml);
        StringAssert.Contains(secondUsageHtml, rawKey[..15]);

        // Authenticate via /api/v1/whoami -> succeeds and records telemetry.
        using var apiClient = CreateBearerClient(rawKey);
        var whoAmIHttp = await apiClient.GetAsync("/api/v1/whoami");
        Assert.AreEqual(HttpStatusCode.OK, whoAmIHttp.StatusCode);
        var whoAmI = JsonConvert.DeserializeObject<WhoAmIResponse>(await whoAmIHttp.Content.ReadAsStringAsync())!;
        Assert.AreEqual(Code.ResultShown, whoAmI.Code);
        Assert.AreEqual("admin@default.com", whoAmI.Email);
        Assert.IsNotNull(whoAmI.ApiKey);
        Assert.AreEqual(keyId, whoAmI.ApiKey.Id);
        Assert.AreEqual("Finance Bot", whoAmI.ApiKey.Name);
        Assert.AreEqual(1, whoAmI.ApiKey.TotalUses);
        Assert.IsNotNull(whoAmI.ApiKey.LastUsedAt);
        Assert.IsTrue(whoAmI.Permissions.Contains(AppPermissionNames.CanManageLedger));

        // Edit view renders and updates name + expiration WITHOUT rotating key hash.
        var editGet = await Http.GetAsync($"/ApiKeys/Edit/{keyId}");
        editGet.EnsureSuccessStatusCode();
        var newExpiration = DateTime.UtcNow.AddYears(50);
        var editPost = await PostForm($"/ApiKeys/Edit/{keyId}", new Dictionary<string, string>
        {
            ["Name"] = "Finance Bot Renamed",
            ["ExpirationTime"] = newExpiration.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture)
        });
        AssertRedirect(editPost, "/ApiKeys");

        // Same key still authenticates after non-rotating edit and increments call count to 2.
        var whoAmI2Http = await apiClient.GetAsync("/api/v1/whoami");
        Assert.AreEqual(HttpStatusCode.OK, whoAmI2Http.StatusCode);
        var whoAmI2 = JsonConvert.DeserializeObject<WhoAmIResponse>(await whoAmI2Http.Content.ReadAsStringAsync())!;
        Assert.AreEqual("Finance Bot Renamed", whoAmI2.ApiKey!.Name);
        Assert.AreEqual(2, whoAmI2.ApiKey.TotalUses);

        // Edit rejecting >100 years expiration returns validation error (HTTP 200 with form).
        var invalidEdit = await PostForm($"/ApiKeys/Edit/{keyId}", new Dictionary<string, string>
        {
            ["Name"] = "Too Far",
            ["ExpirationTime"] = DateTime.UtcNow.AddDays(36600).ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture)
        });
        Assert.AreEqual(HttpStatusCode.OK, invalidEdit.StatusCode);
        StringAssert.Contains(await invalidEdit.Content.ReadAsStringAsync(), "100 years");

        // Delete confirmation page renders and POST Delete revokes immediately.
        var deleteGet = await Http.GetAsync($"/ApiKeys/Delete/{keyId}");
        deleteGet.EnsureSuccessStatusCode();
        var deletePost = await PostForm($"/ApiKeys/Delete/{keyId}", new Dictionary<string, string>());
        AssertRedirect(deletePost, "/ApiKeys");

        // Immediate rejection after revocation (JSON 401, no 302 redirect, no-store).
        var revokedResponse = await apiClient.GetAsync("/api/v1/whoami");
        Assert.AreEqual(HttpStatusCode.Unauthorized, revokedResponse.StatusCode);
        Assert.AreEqual("no-store", revokedResponse.Headers.CacheControl?.ToString());
        var revokedPayload = JsonConvert.DeserializeObject<AiurResponse>(await revokedResponse.Content.ReadAsStringAsync())!;
        Assert.AreEqual(Code.WrongKey, revokedPayload.Code);
    }

    [TestMethod]
    public async Task RevokePostAliasAndCrossUserIsolationWork()
    {
        await LoginAsAdmin();
        var (adminKeyId, adminKey) = await CreateApiKeyViaUiAsync("Admin Private Key", 30);

        // Register a fresh second user (cookie switches to user B) and verify empty state renders.
        await RegisterAndLoginAsync();
        var freshIndexHtml = await (await Http.GetAsync("/ApiKeys")).Content.ReadAsStringAsync();
        StringAssert.Contains(freshIndexHtml, "Create Your First Key");

        // User B cannot inspect, edit, delete, or revoke Admin's key.
        Assert.AreEqual(HttpStatusCode.NotFound, (await Http.GetAsync($"/ApiKeys/Usage/{adminKeyId}")).StatusCode);
        Assert.AreEqual(HttpStatusCode.NotFound, (await Http.GetAsync($"/ApiKeys/Edit/{adminKeyId}")).StatusCode);
        Assert.AreEqual(HttpStatusCode.NotFound, (await Http.GetAsync($"/ApiKeys/Delete/{adminKeyId}")).StatusCode);
        var crossRevoke = await PostForm($"/ApiKeys/Revoke/{adminKeyId}", new Dictionary<string, string>(), tokenUrl: "/ApiKeys/Create");
        Assert.AreEqual(HttpStatusCode.NotFound, crossRevoke.StatusCode);

        // Admin's key still works.
        using var adminApi = CreateBearerClient(adminKey);
        Assert.AreEqual(HttpStatusCode.OK, (await adminApi.GetAsync("/api/v1/whoami")).StatusCode);

        // User B can create and revoke their own key via Revoke alias.
        var (userBKeyId, userBKey) = await CreateApiKeyViaUiAsync("User B Key", 7);
        var revokeSelf = await PostForm($"/ApiKeys/Revoke/{userBKeyId}", new Dictionary<string, string>(), tokenUrl: "/ApiKeys/Create");
        AssertRedirect(revokeSelf, "/ApiKeys");

        using var userBApi = CreateBearerClient(userBKey);
        Assert.AreEqual(HttpStatusCode.Unauthorized, (await userBApi.GetAsync("/api/v1/whoami")).StatusCode);
    }

    [TestMethod]
    public async Task InvalidExpiredAndLockedOutKeysReturnJson401WithoutRedirect()
    {
        // Missing header
        using var anonymous = CreateBearerClient(null);
        var missingRes = await anonymous.GetAsync("/api/v1/whoami");
        Assert.AreEqual(HttpStatusCode.Unauthorized, missingRes.StatusCode);
        Assert.AreEqual("no-store", missingRes.Headers.CacheControl?.ToString());
        Assert.AreEqual(Code.WrongKey, JsonConvert.DeserializeObject<AiurResponse>(await missingRes.Content.ReadAsStringAsync())!.Code);

        // Wrong prefix / malformed token
        using var malformed = CreateBearerClient("empl_not-hex");
        var malformedRes = await malformed.GetAsync("/api/v1/whoami");
        Assert.AreEqual(HttpStatusCode.Unauthorized, malformedRes.StatusCode);

        // Expired key
        await LoginAsAdmin();
        var (expiredKeyId, expiredKey) = await CreateApiKeyViaUiAsync("Expiring Key", 1);
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var entity = await db.PersonalApiKeys.SingleAsync(k => k.Id == expiredKeyId);
            entity.ExpirationTime = DateTime.UtcNow.AddMinutes(-5);
            await db.SaveChangesAsync();
        }

        using var expiredClient = CreateBearerClient(expiredKey);
        var expiredRes = await expiredClient.GetAsync("/api/v1/whoami");
        Assert.AreEqual(HttpStatusCode.Unauthorized, expiredRes.StatusCode);

        // Locked-out user
        var (lockedEmail, _) = await RegisterAndLoginAsync();
        var (_, lockedUserKey) = await CreateApiKeyViaUiAsync("Locked User Key", 30);
        using (var scope = Server.Services.CreateScope())
        {
            var userManager = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
            var user = await userManager.FindByEmailAsync(lockedEmail);
            await userManager.SetLockoutEnabledAsync(user!, true);
            await userManager.SetLockoutEndDateAsync(user!, DateTimeOffset.UtcNow.AddHours(1));
        }

        using var lockedClient = CreateBearerClient(lockedUserKey);
        var lockedRes = await lockedClient.GetAsync("/api/v1/whoami");
        Assert.AreEqual(HttpStatusCode.Unauthorized, lockedRes.StatusCode);
    }

    [TestMethod]
    public async Task ApiKeyDynamicallyInheritsLiveRoleAndPermissionChanges()
    {
        var (email, _) = await RegisterAndLoginAsync();
        var (_, rawKey) = await CreateApiKeyViaUiAsync("Dynamic Permission Key", 30);
        using var api = CreateBearerClient(rawKey);

        // Initially regular user has no CanManageLedger permission -> AiurProtocol Code.Unauthorized JSON (no redirect),
        // while avatar upload grant succeeds.
        var avatarRes = await api.PostAsJsonAsync("/api/v1/files/upload-grant", new FileUploadGrantRequest { Purpose = "avatar" });
        Assert.AreEqual(HttpStatusCode.OK, avatarRes.StatusCode);

        var forbiddenRes = await api.PostAsJsonAsync("/api/v1/files/upload-grant", new FileUploadGrantRequest { Purpose = "ledger-invoice" });
        Assert.AreEqual(HttpStatusCode.Unauthorized, forbiddenRes.StatusCode);
        var forbiddenPayload = JsonConvert.DeserializeObject<AiurResponse>(await forbiddenRes.Content.ReadAsStringAsync())!;
        Assert.AreEqual(Code.Unauthorized, forbiddenPayload.Code);

        // Unsupported purpose returns 400 InvalidInput.
        var badPurpose = await api.PostAsJsonAsync("/api/v1/files/upload-grant", new FileUploadGrantRequest { Purpose = "nonexistent-purpose" });
        Assert.AreEqual(HttpStatusCode.BadRequest, badPurpose.StatusCode);
        Assert.AreEqual(Code.InvalidInput, JsonConvert.DeserializeObject<AiurResponse>(await badPurpose.Content.ReadAsStringAsync())!.Code);

        // Grant a role with CanManageLedger WITHOUT rotating the API key.
        var roleName = $"LedgerTestRole-{Guid.NewGuid():N}";
        using (var scope = Server!.Services.CreateScope())
        {
            var roleManager = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
            var userManager = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
            var role = new IdentityRole(roleName);
            await roleManager.CreateAsync(role);
            await roleManager.AddClaimAsync(role, new Claim(AppPermissions.Type, AppPermissionNames.CanManageLedger));
            var user = await userManager.FindByEmailAsync(email);
            await userManager.AddToRoleAsync(user!, roleName);
        }

        // Same API key immediately inherits CanManageLedger!
        var grantedRes = await api.PostAsJsonAsync("/api/v1/files/upload-grant", new FileUploadGrantRequest { Purpose = "ledger-invoice" });
        Assert.AreEqual(HttpStatusCode.OK, grantedRes.StatusCode);
        var grant = JsonConvert.DeserializeObject<FileUploadGrantResponse>(await grantedRes.Content.ReadAsStringAsync())!;
        Assert.AreEqual("ledger-invoice", grant.Purpose);
        Assert.IsTrue(grant.IsVault);
        StringAssert.StartsWith(grant.UploadUrl, "/upload-private/ledger-invoices?token=");

        var whoAmI = JsonConvert.DeserializeObject<WhoAmIResponse>(await (await api.GetAsync("/api/v1/whoami")).Content.ReadAsStringAsync())!;
        Assert.IsTrue(whoAmI.Roles.Contains(roleName));
        Assert.IsTrue(whoAmI.Permissions.Contains(AppPermissionNames.CanManageLedger));

        // Remove the role -> same API key immediately loses CanManageLedger!
        using (var scope = Server.Services.CreateScope())
        {
            var userManager = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
            var user = await userManager.FindByEmailAsync(email);
            await userManager.RemoveFromRoleAsync(user!, roleName);
        }

        var revokedPermRes = await api.PostAsJsonAsync("/api/v1/files/upload-grant", new FileUploadGrantRequest { Purpose = "ledger-invoice" });
        Assert.AreEqual(HttpStatusCode.Unauthorized, revokedPermRes.StatusCode);
        Assert.AreEqual(Code.Unauthorized, JsonConvert.DeserializeObject<AiurResponse>(await revokedPermRes.Content.ReadAsStringAsync())!.Code);
    }
}
