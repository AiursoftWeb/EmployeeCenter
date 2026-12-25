namespace Aiursoft.EmployeeCenter.Tests.IntegrationTests;

[TestClass]
public class UsersControllerTests : TestBase
{
    [TestMethod]
    public async Task TestUsersWorkflow()
    {
        await LoginAsAdmin();

        // 1. Index
        var indexResponse = await Http.GetAsync("/Users/Index");
        indexResponse.EnsureSuccessStatusCode();
        var indexHtml = await indexResponse.Content.ReadAsStringAsync();
        Assert.Contains("admin", indexHtml);

        // 2. Create
        var userName = "testuser-" + Guid.NewGuid();
        var email = userName + "@aiursoft.com";
        var createResponse = await PostForm("/Users/Create", new Dictionary<string, string>
        {
            { "UserName", userName },
            { "DisplayName", "Test User" },
            { "Email", email },
            { "Password", "TestPassword123" }
        });
        AssertRedirect(createResponse, "/Users/Details/", exact: false);
        var userId = createResponse.Headers.Location?.OriginalString.Split("/").Last();
        Assert.IsNotNull(userId);

        // 3. Details
        var detailsResponse = await Http.GetAsync($"/Users/Details/{userId}");
        detailsResponse.EnsureSuccessStatusCode();
        var detailsHtml = await detailsResponse.Content.ReadAsStringAsync();
        Assert.Contains(userName, detailsHtml);

        // 4. Edit (GET)
        var editPageResponse = await Http.GetAsync($"/Users/Edit/{userId}");
        editPageResponse.EnsureSuccessStatusCode();

        // 5. Edit (POST)
        var newDisplayName = "Updated Test User";
        var editResponse = await PostForm($"/Users/Edit/{userId}", new Dictionary<string, string>
        {
            { "Id", userId },
            { "UserName", userName },
            { "Email", email },
            { "DisplayName", newDisplayName },
            { "AvatarUrl", User.DefaultAvatarPath }
        });
        AssertRedirect(editResponse, "/Users/Details/", exact: false);

        // 6. ManageRoles (POST)
        var manageRolesResponse = await PostForm($"/Users/ManageRoles/{userId}", new Dictionary<string, string>
        {
            { "id", userId },
            { "AllRoles[0].RoleName", "Administrators" },
            { "AllRoles[0].IsSelected", "true" }
        });
        AssertRedirect(manageRolesResponse, "/Users/Details/", exact: false);

        // 7. Delete (GET)
        var deletePageResponse = await Http.GetAsync($"/Users/Delete/{userId}");
        deletePageResponse.EnsureSuccessStatusCode();

        // 8. Delete (POST)
        var deleteResponse = await PostForm($"/Users/Delete/{userId}", new Dictionary<string, string>
        {
            { "id", userId }
        });
        AssertRedirect(deleteResponse, "/Users");
    }

    [TestMethod]
    public async Task FrozenLegacyReimbursementSubmitterCannotBeDeleted()
    {
        await LoginAsAdmin();
        string userId;
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var settings = scope.ServiceProvider.GetRequiredService<Aiursoft.EmployeeCenter.Services.GlobalSettingsService>();
            var userManager = scope.ServiceProvider.GetRequiredService<Microsoft.AspNetCore.Identity.UserManager<User>>();
            var user = new User { UserName = $"frozen-{Guid.NewGuid():N}", Email = $"frozen-{Guid.NewGuid():N}@example.com", DisplayName = "Frozen Legacy Owner", AvatarRelativePath = User.DefaultAvatarPath };
            Assert.IsTrue((await userManager.CreateAsync(user, "Test-Password-123")).Succeeded);
            userId = user.Id;
            db.Reimbursements.Add(new Reimbursement
            {
                SubmitterId = user.Id, ExpenseTime = DateTime.UtcNow.Date, Purpose = "Preserve source",
                Amount = 10m, Currency = "CNY", Category = "Travel", Status = ReimbursementStatus.Draft
            });
            await db.SaveChangesAsync();
            await settings.UpdateSettingAsync(Aiursoft.EmployeeCenter.Configuration.SettingsMap.LegacyReimbursementWritesEnabled, "False");
        }
        var response = await PostForm($"/Users/Delete/{userId}", new Dictionary<string, string> { ["id"] = userId }, $"/Users/Delete/{userId}");
        Assert.AreEqual(HttpStatusCode.Conflict, response.StatusCode);
        using var verifyScope = Server.Services.CreateScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
        Assert.IsTrue(await verifyDb.Users.AnyAsync(user => user.Id == userId));
        Assert.IsTrue(await verifyDb.Reimbursements.AnyAsync(item => item.SubmitterId == userId));
    }

    [TestMethod]
    public async Task TestDetailsNotFound()
    {
        await LoginAsAdmin();
        var response = await Http.GetAsync("/Users/Details/invalid-id");
        Assert.AreEqual(HttpStatusCode.NotFound, response.StatusCode);
    }

    [TestMethod]
    public async Task TestEditNotFound()
    {
        await LoginAsAdmin();
        var response = await Http.GetAsync("/Users/Edit/invalid-id");
        Assert.AreEqual(HttpStatusCode.NotFound, response.StatusCode);
    }

    [TestMethod]
    public async Task TestDeleteNotFound()
    {
        await LoginAsAdmin();
        var response = await Http.GetAsync("/Users/Delete/invalid-id");
        Assert.AreEqual(HttpStatusCode.NotFound, response.StatusCode);
    }
}
