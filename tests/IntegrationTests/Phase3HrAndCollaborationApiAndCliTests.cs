using System.Globalization;
using System.Text;
using Aiursoft.AiurProtocol.Exceptions;
using Aiursoft.AiurProtocol.Models;
using Aiursoft.EmployeeCenter.Authorization;
using Aiursoft.EmployeeCenter.Client;
using Aiursoft.EmployeeCenter.Configuration;
using Aiursoft.EmployeeCenter.SDK;
using Aiursoft.EmployeeCenter.SDK.Models;
using AngleSharp.Html.Parser;
using Newtonsoft.Json.Linq;

namespace Aiursoft.EmployeeCenter.Tests.IntegrationTests;

[TestClass]
public class Phase3HrAndCollaborationApiAndCliTests : TestBase
{
    private string _tempDir = null!;

    [TestInitialize]
    public void CreateTempWorkspace()
    {
        _tempDir = Directory.CreateTempSubdirectory("EmplPhase3Tests-").FullName;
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

    private async Task<(string UserId, string Email, string ApiKey)> RegisterUserWithApiKeyAsync(
        string keyName,
        params string[] permissions)
    {
        var (email, _) = await RegisterAndLoginAsync();
        var apiKey = await CreateCurrentUserApiKeyAsync(keyName);

        using var scope = Server!.Services.CreateScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
        var roleManager = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
        var user = (await userManager.FindByEmailAsync(email))!;

        if (permissions.Length > 0)
        {
            var roleName = $"Phase3Role-{Guid.NewGuid():N}";
            var role = new IdentityRole(roleName);
            await roleManager.CreateAsync(role);
            foreach (var perm in permissions)
            {
                await roleManager.AddClaimAsync(role, new Claim(AppPermissions.Type, perm));
            }

            await userManager.AddToRoleAsync(user, roleName);
        }

        return (user.Id, email, apiKey);
    }

    private static DateTime FindWorkingDayInCurrentYear(int preferredMinDaysAhead, DateTime? exclude = null)
    {
        var today = DateTime.UtcNow.Date;
        var yearEnd = new DateTime(today.Year, 12, 31);
        var minDate = today.AddDays(-7);

        for (var candidate = today.AddDays(preferredMinDaysAhead); candidate <= yearEnd; candidate = candidate.AddDays(1))
        {
            if (candidate.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday) && candidate != exclude)
            {
                return candidate;
            }
        }

        for (var candidate = today; candidate <= yearEnd; candidate = candidate.AddDays(1))
        {
            if (candidate.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday) && candidate != exclude)
            {
                return candidate;
            }
        }

        for (var candidate = today.AddDays(-1); candidate >= minDate; candidate = candidate.AddDays(-1))
        {
            if (candidate.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday) && candidate != exclude)
            {
                return candidate;
            }
        }

        return today;
    }

    private static DateTime? TryFindWithdrawableWorkingDayInCurrentYear(int preferredMinDaysAhead)
    {
        var today = DateTime.UtcNow.Date;
        var yearEnd = new DateTime(today.Year, 12, 31);

        for (var candidate = today.AddDays(preferredMinDaysAhead); candidate <= yearEnd; candidate = candidate.AddDays(1))
        {
            if (candidate.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday))
            {
                return candidate;
            }
        }

        for (var candidate = today.AddDays(2); candidate <= yearEnd; candidate = candidate.AddDays(1))
        {
            if (candidate.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday))
            {
                return candidate;
            }
        }

        return null;
    }

    [TestMethod]
    public async Task UsersRolesReportLineAndPromotionsEndToEnd()
    {
        await LoginAsAdmin();
        var adminKey = await CreateCurrentUserApiKeyAsync("Admin HR Key");
        var (_, _, readerKey) = await RegisterUserWithApiKeyAsync("User Reader Key", AppPermissionNames.CanReadUsers);
        var (empId, _, empKey) = await RegisterUserWithApiKeyAsync("Regular Emp Key");

        var adminEnv = CreateEnv(adminKey);
        var empEnv = CreateEnv(empKey);
        using var adminSdk = CreateSdkClient(adminKey).Provider;
        var adminClient = adminSdk.GetRequiredService<EmployeeCenterApiClient>();
        using var readerSdk = CreateSdkClient(readerKey).Provider;
        var readerClient = readerSdk.GetRequiredService<EmployeeCenterApiClient>();
        using var empSdk = CreateSdkClient(empKey).Provider;
        var empClient = empSdk.GetRequiredService<EmployeeCenterApiClient>();

        // 1. Role lifecycle & permissions catalog via CLI.
        var permsRes = await EmplCommandApp.Create(adminEnv).TestRunAsync(["role", "permissions", "--json"]);
        Assert.AreEqual(0, permsRes.ProgramReturn, permsRes.StdErr);
        var permsJson = JObject.Parse(permsRes.StdOut);
        Assert.IsTrue(permsJson["permissions"]!.Any(p => p.Value<string>("key") == AppPermissionNames.CanReadUsers));

        var roleName = $"HRSpec-{Guid.NewGuid():N}"[..20];
        var createRoleRes = await EmplCommandApp.Create(adminEnv).TestRunAsync([
            "role", "create",
            "--name", roleName,
            "--permission", AppPermissionNames.CanReadUsers,
            "--permission", AppPermissionNames.CanViewReportLine,
            "--json"
        ]);
        Assert.AreEqual(0, createRoleRes.ProgramReturn, createRoleRes.StdErr);
        var roleId = JObject.Parse(createRoleRes.StdOut)["role"]!.Value<string>("id")!;

        // Reject unknown permission key.
        var badPermEx = await Assert.ThrowsExactlyAsync<AiurBadApiInputException>(() =>
            adminClient.CreateRoleAsync(new SaveRoleRequest
            {
                Name = "InvalidPermRole",
                Permissions = ["NotARealPermissionKey"]
            }));
        Assert.AreEqual(Code.InvalidInput, badPermEx.Response.Code);

        // Update role permissions via CLI.
        var updateRoleRes = await EmplCommandApp.Create(adminEnv).TestRunAsync([
            "role", "update", "--id", roleId, "--permission", AppPermissionNames.CanReadUsers, "--json"
        ]);
        Assert.AreEqual(0, updateRoleRes.ProgramReturn, updateRoleRes.StdErr);
        var updatedRolePerms = JObject.Parse(updateRoleRes.StdOut)["role"]!["permissions"]!.Values<string>().ToList();
        CollectionAssert.AreEquivalent(new[] { AppPermissionNames.CanReadUsers }, updatedRolePerms);

        // 2. Create manager & report user via CLI.
        var mgrUserName = $"mgr_{Guid.NewGuid():N}"[..16];
        var createMgrRes = await EmplCommandApp.Create(adminEnv).TestRunAsync([
            "user", "create",
            "--username", mgrUserName,
            "--display-name", "Manager Alice",
            "--email", $"{mgrUserName}@example.com",
            "--password", "Pass@123456!",
            "--job-level", "M1",
            "--title", "Engineering Manager",
            "--base-salary", "30000",
            "--bank-name", "HSBC",
            "--bank-account", "622200001111",
            "--json"
        ]);
        Assert.AreEqual(0, createMgrRes.ProgramReturn, createMgrRes.StdErr);
        var mgrId = JObject.Parse(createMgrRes.StdOut)["user"]!.Value<string>("id")!;

        // Update emp to report to mgr and verify sensitive fields masked for read-only user.
        var updateEmpRes = await EmplCommandApp.Create(adminEnv).TestRunAsync([
            "user", "update",
            "--id", empId,
            "--display-name", "Regular Employee",
            "--manager-id", mgrId,
            "--job-level", "P5",
            "--title", "Software Engineer",
            "--base-salary", "18000",
            "--bank-name", "CMB",
            "--bank-account", "622588889999",
            "--json"
        ]);
        Assert.AreEqual(0, updateEmpRes.ProgramReturn, updateEmpRes.StdErr);

        var readerList = await readerClient.ListUsersAsync();
        var maskedSummary = readerList.Users.Single(u => u.Id == empId);
        Assert.IsNull(maskedSummary.BaseSalary);
        Assert.IsNull(maskedSummary.BankAccount);

        var readerDetail = await readerClient.GetUserAsync(empId);
        Assert.IsNull(readerDetail.User.BaseSalary);
        Assert.IsNull(readerDetail.User.BankAccount);

        var adminDetail = await adminClient.GetUserAsync(empId);
        Assert.AreEqual(18000m, adminDetail.User.BaseSalary);
        Assert.AreEqual("622588889999", adminDetail.User.BankAccount);
        Assert.IsTrue(adminDetail.User.BankCardChangeLogs.Count >= 1);

        // Circular manager cycle rejected: setting mgr's manager to empId must fail.
        var mgrDetail = (await adminClient.GetUserAsync(mgrId)).User;
        var cycleEx = await Assert.ThrowsExactlyAsync<AiurBadApiInputException>(() =>
            adminClient.UpdateUserAsync(mgrId, new UpdateUserRequest
            {
                UserName = mgrDetail.UserName,
                DisplayName = mgrDetail.DisplayName,
                Email = mgrDetail.Email!,
                BaseSalary = mgrDetail.BaseSalary ?? 0m,
                ManagerId = empId
            }));
        Assert.AreEqual(Code.InvalidInput, cycleEx.Response.Code);

        // Self-delete rejected.
        var me = await adminClient.WhoAmIAsync();
        var selfDelEx = await Assert.ThrowsExactlyAsync<AiurBadApiInputException>(() =>
            adminClient.DeleteUserAsync(me.UserId));
        Assert.AreEqual(Code.InvalidInput, selfDelEx.Response.Code);

        // 3. Employee self-profile update records BankCardChangeLog.
        var profileRes = await EmplCommandApp.Create(empEnv).TestRunAsync([
            "user", "update-profile",
            "--phone", "+1-555-0199",
            "--bank-name", "ICBC",
            "--bank-account", "622202020202",
            "--bank-account-name", "Emp Legal",
            "--json"
        ]);
        Assert.AreEqual(0, profileRes.ProgramReturn, profileRes.StdErr);
        var empAfterProfile = await adminClient.GetUserAsync(empId);
        Assert.AreEqual("+1-555-0199", empAfterProfile.User.PhoneNumber);
        Assert.AreEqual("622202020202", empAfterProfile.User.BankAccount);
        Assert.IsTrue(empAfterProfile.User.BankCardChangeLogs.Any(l => l.NewBankCardNumber == "622202020202"));

        // 4. Reporting line (self allowed, other blocked without CanViewReportLine, admin allowed).
        var selfLine = await empClient.GetReportLineAsync();
        Assert.AreEqual(empId, selfLine.TargetUser.Id);
        Assert.AreEqual(1, selfLine.ManagerChain.Count);
        Assert.AreEqual(mgrId, selfLine.ManagerChain[0].Id);

        var otherLineEx = await Assert.ThrowsExactlyAsync<AiurUnexpectedServerResponseException>(() =>
            empClient.GetReportLineAsync(mgrId));
        Assert.AreEqual(Code.Unauthorized, otherLineEx.Response.Code);

        var mgrLineRes = await EmplCommandApp.Create(adminEnv).TestRunAsync([
            "user", "report-line", "--user-id", mgrId, "--json"
        ]);
        Assert.AreEqual(0, mgrLineRes.ProgramReturn, mgrLineRes.StdErr);
        var mgrLineJson = JObject.Parse(mgrLineRes.StdOut);
        Assert.IsTrue(mgrLineJson["subordinates"]!.Any(s => s.Value<string>("id") == empId));

        // 5. Assign role & record promotion via CLI; verify user JobLevel/Title synced.
        var setRolesRes = await EmplCommandApp.Create(adminEnv).TestRunAsync([
            "user", "set-roles", "--id", empId, "--role", roleName, "--json"
        ]);
        Assert.AreEqual(0, setRolesRes.ProgramReturn, setRolesRes.StdErr);
        Assert.IsTrue(JObject.Parse(setRolesRes.StdOut)["user"]!["roles"]!.Values<string>().Contains(roleName));

        var promoteRes = await EmplCommandApp.Create(adminEnv).TestRunAsync([
            "user", "promote",
            "--user-id", empId,
            "--job-level", "P6",
            "--title", "Senior Software Engineer",
            "--json"
        ]);
        Assert.AreEqual(0, promoteRes.ProgramReturn, promoteRes.StdErr);
        var promotedUser = (await adminClient.GetUserAsync(empId)).User;
        Assert.AreEqual("P6", promotedUser.JobLevel);
        Assert.AreEqual("Senior Software Engineer", promotedUser.Title);

        var promosRes = await EmplCommandApp.Create(adminEnv).TestRunAsync(["user", "promotions", "--take", "20", "--json"]);
        Assert.AreEqual(0, promosRes.ProgramReturn, promosRes.StdErr);
        Assert.IsTrue(JObject.Parse(promosRes.StdOut)["histories"]!.Any(h =>
            h.Value<string>("userId") == empId && h.Value<string>("newJobLevel") == "P6"));

        // 6. Search users & cleanup temporary user/role.
        var searchRes = await EmplCommandApp.Create(empEnv).TestRunAsync(["user", "search", "--query", "Manager Alice", "--json"]);
        Assert.AreEqual(0, searchRes.ProgramReturn, searchRes.StdErr);
        Assert.IsTrue(JObject.Parse(searchRes.StdOut)["users"]!.Any(u => u.Value<string>("id") == mgrId));

        // Clear manager before deleting mgrId.
        var clearMgrRes = await EmplCommandApp.Create(adminEnv).TestRunAsync([
            "user", "update", "--id", empId, "--clear-manager", "--json"
        ]);
        Assert.AreEqual(0, clearMgrRes.ProgramReturn, clearMgrRes.StdErr);

        var delMgrRes = await EmplCommandApp.Create(adminEnv).TestRunAsync(["user", "delete", "--id", mgrId, "--json"]);
        Assert.AreEqual(0, delMgrRes.ProgramReturn, delMgrRes.StdErr);

        var delRoleRes = await EmplCommandApp.Create(adminEnv).TestRunAsync(["role", "delete", "--id", roleId, "--json"]);
        Assert.AreEqual(0, delRoleRes.ProgramReturn, delRoleRes.StdErr);
    }

    [TestMethod]
    public async Task LeavesBalanceApplyWithdrawApprovalTeamCalendarAndHolidaysEndToEnd()
    {
        await LoginAsAdmin();
        var adminKey = await CreateCurrentUserApiKeyAsync("Admin Leave Key");
        var (managerId, _, managerKey) = await RegisterUserWithApiKeyAsync("Manager Leave Key");
        var (subId, _, subKey) = await RegisterUserWithApiKeyAsync("Subordinate Leave Key");
        var (_, _, outsiderKey) = await RegisterUserWithApiKeyAsync("Outsider Leave Key");

        // Link subordinate -> manager.
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var sub = await db.Users.SingleAsync(u => u.Id == subId);
            sub.ManagerId = managerId;
            await db.SaveChangesAsync();
        }

        var adminEnv = CreateEnv(adminKey);
        var managerEnv = CreateEnv(managerKey);
        var subEnv = CreateEnv(subKey);

        using var subSdk = CreateSdkClient(subKey).Provider;
        var subClient = subSdk.GetRequiredService<EmployeeCenterApiClient>();
        using var outsiderSdk = CreateSdkClient(outsiderKey).Provider;
        var outsiderClient = outsiderSdk.GetRequiredService<EmployeeCenterApiClient>();

        // 1. Check initial balance.
        var initialRes = await EmplCommandApp.Create(subEnv).TestRunAsync(["leave", "mine", "--json"]);
        Assert.AreEqual(0, initialRes.ProgramReturn, initialRes.StdErr);
        var initialRemaining = JObject.Parse(initialRes.StdOut)["balance"]!.Value<decimal>("remainingAnnualLeave");
        Assert.IsTrue(initialRemaining >= 2m, $"Expected >= 2 annual leave days, got {initialRemaining}");

        // 2. Apply for a working day within the current year (leaving a >24h future day available for withdrawal when possible).
        var leaveDay2 = TryFindWithdrawableWorkingDayInCurrentYear(preferredMinDaysAhead: 8);
        var leaveDay1 = FindWorkingDayInCurrentYear(preferredMinDaysAhead: 3, exclude: leaveDay2);
        var leaveDay1Str = leaveDay1.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        var applyRes = await EmplCommandApp.Create(subEnv).TestRunAsync([
            "leave", "apply",
            "--type", "AnnualLeave",
            "--start", leaveDay1Str,
            "--end", leaveDay1Str,
            "--reason", "Personal errands",
            "--json"
        ]);
        Assert.AreEqual(0, applyRes.ProgramReturn, applyRes.StdErr);
        var leave1Json = JObject.Parse(applyRes.StdOut)["leave"]!;
        var leave1Id = leave1Json.Value<int>("id");
        Assert.AreEqual("Pending", leave1Json.Value<string>("status"));
        Assert.AreEqual(1m, leave1Json.Value<decimal>("totalDays"));

        // Balance immediately reflects pending leave.
        var afterApply = await subClient.GetMyLeavesAsync();
        Assert.AreEqual(initialRemaining - 1m, afterApply.Balance.RemainingAnnualLeave);

        // Overlapping pending leave is rejected.
        var overlapEx = await Assert.ThrowsExactlyAsync<AiurBadApiInputException>(() =>
            subClient.ApplyLeaveAsync(new ApplyLeaveRequest
            {
                LeaveType = "AnnualLeave",
                StartDate = leaveDay1,
                EndDate = leaveDay1,
                Reason = "Duplicate"
            }));
        Assert.AreEqual(Code.InvalidInput, overlapEx.Response.Code);

        // Cross-year leave is rejected.
        var crossYearEx = await Assert.ThrowsExactlyAsync<AiurBadApiInputException>(() =>
            subClient.ApplyLeaveAsync(new ApplyLeaveRequest
            {
                LeaveType = "AnnualLeave",
                StartDate = new DateTime(DateTime.UtcNow.Year + 1, 1, 5),
                EndDate = new DateTime(DateTime.UtcNow.Year + 1, 1, 6),
                Reason = "Next year"
            }));
        Assert.AreEqual(Code.InvalidInput, crossYearEx.Response.Code);

        // Self-approval strictly blocked.
        var selfApproveEx = await Assert.ThrowsExactlyAsync<AiurBadApiInputException>(() =>
            subClient.ReviewLeaveAsync(leave1Id, approved: true));
        Assert.AreEqual(Code.InvalidInput, selfApproveEx.Response.Code);

        // Unrelated outsider cannot approve.
        var outsiderEx = await Assert.ThrowsExactlyAsync<AiurUnexpectedServerResponseException>(() =>
            outsiderClient.ReviewLeaveAsync(leave1Id, approved: true));
        Assert.AreEqual(Code.Unauthorized, outsiderEx.Response.Code);

        // 3. Manager sees subordinate leave in incoming & approves via CLI.
        var incomingRes = await EmplCommandApp.Create(managerEnv).TestRunAsync(["leave", "incoming", "--json"]);
        Assert.AreEqual(0, incomingRes.ProgramReturn, incomingRes.StdErr);
        Assert.IsTrue(JObject.Parse(incomingRes.StdOut)["pending"]!.Any(l => l.Value<int>("id") == leave1Id));

        var approveRes = await EmplCommandApp.Create(managerEnv).TestRunAsync([
            "leave", "review", "--id", leave1Id.ToString(CultureInfo.InvariantCulture), "--approve", "--json"
        ]);
        Assert.AreEqual(0, approveRes.ProgramReturn, approveRes.StdErr);
        Assert.AreEqual("Approved", JObject.Parse(approveRes.StdOut)["leave"]!.Value<string>("status"));

        // Appears in manager's team calendar and admin's searched calendar.
        var teamCalRes = await EmplCommandApp.Create(managerEnv).TestRunAsync(["leave", "team-calendar", "--json"]);
        Assert.AreEqual(0, teamCalRes.ProgramReturn, teamCalRes.StdErr);
        Assert.IsTrue(JObject.Parse(teamCalRes.StdOut)["teamLeaves"]!.Any(l => l.Value<int>("id") == leave1Id));

        var adminSearchCalRes = await EmplCommandApp.Create(adminEnv).TestRunAsync([
            "leave", "team-calendar", "--search-user-id", subId, "--json"
        ]);
        Assert.AreEqual(0, adminSearchCalRes.ProgramReturn, adminSearchCalRes.StdErr);
        Assert.IsTrue(JObject.Parse(adminSearchCalRes.StdOut)["searchedUserLeaves"]!.Any(l => l.Value<int>("id") == leave1Id));

        // 4. Apply for a second future day & withdraw (>24h) refunds balance.
        int leave2Id;
        if (leaveDay2.HasValue)
        {
            var leave2 = (await subClient.ApplyLeaveAsync(new ApplyLeaveRequest
            {
                LeaveType = "AnnualLeave",
                StartDate = leaveDay2.Value,
                EndDate = leaveDay2.Value,
                Reason = "Will withdraw"
            })).Leave;
            leave2Id = leave2.Id;
        }
        else
        {
            // On Dec 30-31 no working day > 24h ahead remains in the current year, so seed a >24h pending leave directly.
            using var scope = Server!.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var futureDate = DateTime.UtcNow.Date.AddDays(5);
            var seeded = new LeaveApplication
            {
                UserId = subId,
                LeaveType = LeaveType.AnnualLeave,
                StartDate = futureDate,
                EndDate = futureDate,
                TotalDays = 1m,
                Reason = "Will withdraw",
                IsPending = true,
                IsApproved = false
            };
            db.LeaveApplications.Add(seeded);
            await db.SaveChangesAsync();
            leave2Id = seeded.Id;
        }

        var withdrawRes = await EmplCommandApp.Create(subEnv).TestRunAsync([
            "leave", "withdraw", "--id", leave2Id.ToString(CultureInfo.InvariantCulture), "--json"
        ]);
        Assert.AreEqual(0, withdrawRes.ProgramReturn, withdrawRes.StdErr);
        Assert.AreEqual("Withdrawn", JObject.Parse(withdrawRes.StdOut)["leave"]!.Value<string>("status"));

        var afterWithdraw = await subClient.GetMyLeavesAsync();
        Assert.AreEqual(initialRemaining - 1m, afterWithdraw.Balance.RemainingAnnualLeave);

        // 5. Withdraw within 24 hours is blocked.
        int imminentLeaveId;
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var imminent = new LeaveApplication
            {
                UserId = subId,
                LeaveType = LeaveType.SickLeave,
                StartDate = DateTime.UtcNow.Date,
                EndDate = DateTime.UtcNow.Date,
                TotalDays = 1m,
                Reason = "Same day sick",
                IsPending = true,
                IsApproved = false
            };
            db.LeaveApplications.Add(imminent);
            await db.SaveChangesAsync();
            imminentLeaveId = imminent.Id;
        }

        var within24Ex = await Assert.ThrowsExactlyAsync<AiurBadApiInputException>(() =>
            subClient.WithdrawLeaveAsync(imminentLeaveId));
        Assert.AreEqual(Code.InvalidInput, within24Ex.Response.Code);

        // 6. Holidays endpoint works via CLI.
        var year = DateTime.UtcNow.Year.ToString(CultureInfo.InvariantCulture);
        var holidaysRes = await EmplCommandApp.Create(subEnv).TestRunAsync([
            "leave", "holidays", "--start", $"{year}-01-01", "--end", $"{year}-12-31", "--json"
        ]);
        Assert.AreEqual(0, holidaysRes.ProgramReturn, holidaysRes.StdErr);
        Assert.IsNotNull(JObject.Parse(holidaysRes.StdOut)["holidays"]);
    }

    [TestMethod]
    public async Task ContractsFoldersVaultUploadVisibilityAuditLogAndOcrEndToEnd()
    {
        await LoginAsAdmin();
        var adminKey = await CreateCurrentUserApiKeyAsync("Admin Contract Key");
        var (_, _, empKey) = await RegisterUserWithApiKeyAsync("Employee Contract Key");

        var adminEnv = CreateEnv(adminKey);
        var empEnv = CreateEnv(empKey);
        using var adminSdk = CreateSdkClient(adminKey).Provider;
        var adminClient = adminSdk.GetRequiredService<EmployeeCenterApiClient>();
        using var empSdk = CreateSdkClient(empKey).Provider;
        var empClient = empSdk.GetRequiredService<EmployeeCenterApiClient>();

        // 1. Folder CRUD, duplicate name conflict, cycle prevention, non-empty delete protection.
        var rootFolderRes = await EmplCommandApp.Create(adminEnv).TestRunAsync([
            "contract", "folder", "create", "--name", "Legal2026", "--json"
        ]);
        Assert.AreEqual(0, rootFolderRes.ProgramReturn, rootFolderRes.StdErr);
        var rootFolderId = JObject.Parse(rootFolderRes.StdOut)["folder"]!.Value<int>("id");

        var dupEx = await Assert.ThrowsExactlyAsync<AiurUnexpectedServerResponseException>(() =>
            adminClient.CreateContractFolderAsync(new SaveContractFolderRequest { Name = "Legal2026" }));
        Assert.AreEqual(Code.Conflict, dupEx.Response.Code);

        var childFolderRes = await EmplCommandApp.Create(adminEnv).TestRunAsync([
            "contract", "folder", "create",
            "--name", "Vendors",
            "--parent-id", rootFolderId.ToString(CultureInfo.InvariantCulture),
            "--json"
        ]);
        Assert.AreEqual(0, childFolderRes.ProgramReturn, childFolderRes.StdErr);
        var childFolderId = JObject.Parse(childFolderRes.StdOut)["folder"]!.Value<int>("id");

        // Moving parent into child creates a cycle -> InvalidInput.
        var cycleEx = await Assert.ThrowsExactlyAsync<AiurBadApiInputException>(() =>
            adminClient.UpdateContractFolderAsync(rootFolderId, new SaveContractFolderRequest
            {
                Name = "Legal2026",
                ParentFolderId = childFolderId
            }));
        Assert.AreEqual(Code.InvalidInput, cycleEx.Response.Code);

        // Deleting non-empty parent folder -> Conflict.
        var nonEmptyEx = await Assert.ThrowsExactlyAsync<AiurUnexpectedServerResponseException>(() =>
            adminClient.DeleteContractFolderAsync(rootFolderId));
        Assert.AreEqual(Code.Conflict, nonEmptyEx.Response.Code);

        // 2. Upload & create public and private contracts via CLI (--file uploads to Vault purpose=contract).
        var pdf1 = Path.Combine(_tempDir, "public-msa.pdf");
        var pdf2 = Path.Combine(_tempDir, "private-nda.pdf");
        var pdf3 = Path.Combine(_tempDir, "private-nda-v2.pdf");
        await File.WriteAllBytesAsync(pdf1, Encoding.UTF8.GetBytes("%PDF-1.4 public msa"));
        await File.WriteAllBytesAsync(pdf2, Encoding.UTF8.GetBytes("%PDF-1.4 private nda"));
        await File.WriteAllBytesAsync(pdf3, Encoding.UTF8.GetBytes("%PDF-1.4 private nda v2"));

        var pubRes = await EmplCommandApp.Create(adminEnv).TestRunAsync([
            "contract", "create",
            "--name", "Public Cloud MSA",
            "--file", pdf1,
            "--status", "Active",
            "--public",
            "--folder-id", childFolderId.ToString(CultureInfo.InvariantCulture),
            "--json"
        ]);
        Assert.AreEqual(0, pubRes.ProgramReturn, pubRes.StdErr);
        var pubContract = JObject.Parse(pubRes.StdOut)["contract"]!;
        var pubId = pubContract.Value<int>("id");

        var privRes = await EmplCommandApp.Create(adminEnv).TestRunAsync([
            "contract", "create",
            "--name", "Confidential Executive NDA",
            "--file", pdf2,
            "--status", "PendingSignature",
            "--folder-id", childFolderId.ToString(CultureInfo.InvariantCulture),
            "--json"
        ]);
        Assert.AreEqual(0, privRes.ProgramReturn, privRes.StdErr);
        var privContract = JObject.Parse(privRes.StdOut)["contract"]!;
        var privId = privContract.Value<int>("id");
        var privHistoryKey = privContract.Value<string>("historyKey")!;

        // 3. Regular employee sees only public contract and cannot view private contract or history.
        var empListRes = await EmplCommandApp.Create(empEnv).TestRunAsync([
            "contract", "list", "--folder-id", childFolderId.ToString(CultureInfo.InvariantCulture), "--json"
        ]);
        Assert.AreEqual(0, empListRes.ProgramReturn, empListRes.StdErr);
        var empContracts = JObject.Parse(empListRes.StdOut)["contracts"]!;
        Assert.IsTrue(empContracts.Any(c => c.Value<int>("id") == pubId));
        Assert.IsFalse(empContracts.Any(c => c.Value<int>("id") == privId));

        var privGetEx = await Assert.ThrowsExactlyAsync<AiurUnexpectedServerResponseException>(() =>
            empClient.GetContractAsync(privId));
        Assert.AreEqual(Code.NotFound, privGetEx.Response.Code);

        var empHistoryEx = await Assert.ThrowsExactlyAsync<AiurUnexpectedServerResponseException>(() =>
            empClient.GetContractHistoryAsync());
        Assert.AreEqual(Code.Unauthorized, empHistoryEx.Response.Code);

        // 4. Verify audit log actor attribution (must not be "System").
        var histRes = await EmplCommandApp.Create(adminEnv).TestRunAsync([
            "contract", "history", "--contract-key", privHistoryKey, "--json"
        ]);
        Assert.AreEqual(0, histRes.ProgramReturn, histRes.StdErr);
        var logs = JObject.Parse(histRes.StdOut)["logs"]!;
        Assert.IsTrue(logs.Any());
        Assert.IsTrue(logs.All(l => !string.Equals(l.Value<string>("userName"), "System", StringComparison.Ordinal)));

        // 5. Update contract file (invalidates OCR), move to root, inspect & reset OCR.
        var updRes = await EmplCommandApp.Create(adminEnv).TestRunAsync([
            "contract", "update",
            "--id", privId.ToString(CultureInfo.InvariantCulture),
            "--status", "Active",
            "--file", pdf3,
            "--json"
        ]);
        Assert.AreEqual(0, updRes.ProgramReturn, updRes.StdErr);
        Assert.AreEqual("Active", JObject.Parse(updRes.StdOut)["contract"]!.Value<string>("status"));

        var moveRes = await EmplCommandApp.Create(adminEnv).TestRunAsync([
            "contract", "move", "--id", privId.ToString(CultureInfo.InvariantCulture), "--json"
        ]);
        Assert.AreEqual(0, moveRes.ProgramReturn, moveRes.StdErr);
        Assert.IsNull(JObject.Parse(moveRes.StdOut)["contract"]!["folderId"]!.Value<int?>());

        var ocrRes = await EmplCommandApp.Create(adminEnv).TestRunAsync([
            "contract", "ocr", "--id", privId.ToString(CultureInfo.InvariantCulture), "--json"
        ]);
        Assert.AreEqual(0, ocrRes.ProgramReturn, ocrRes.StdErr);

        var resetOcrRes = await EmplCommandApp.Create(adminEnv).TestRunAsync([
            "contract", "reset-ocr", "--id", privId.ToString(CultureInfo.InvariantCulture), "--json"
        ]);
        Assert.AreEqual(0, resetOcrRes.ProgramReturn, resetOcrRes.StdErr);

        // 6. Delete contracts and now-empty folders.
        Assert.AreEqual(0, (await EmplCommandApp.Create(adminEnv).TestRunAsync(["contract", "delete", "--id", pubId.ToString(CultureInfo.InvariantCulture), "--json"])).ProgramReturn);
        Assert.AreEqual(0, (await EmplCommandApp.Create(adminEnv).TestRunAsync(["contract", "delete", "--id", privId.ToString(CultureInfo.InvariantCulture), "--json"])).ProgramReturn);
        Assert.AreEqual(0, (await EmplCommandApp.Create(adminEnv).TestRunAsync(["contract", "folder", "delete", "--id", childFolderId.ToString(CultureInfo.InvariantCulture), "--json"])).ProgramReturn);
        Assert.AreEqual(0, (await EmplCommandApp.Create(adminEnv).TestRunAsync(["contract", "folder", "delete", "--id", rootFolderId.ToString(CultureInfo.InvariantCulture), "--json"])).ProgramReturn);
    }

    [TestMethod]
    public async Task WeeklyReportsSundayAlignmentAppendEditWindowForceProjectAndNotepadEndToEnd()
    {
        await LoginAsAdmin();
        var adminKey = await CreateCurrentUserApiKeyAsync("Admin Report Key");
        var (empId, _, empKey) = await RegisterUserWithApiKeyAsync("Emp Report Key", AppPermissionNames.CanCreateWeeklyReport);
        var (otherId, _, _) = await RegisterUserWithApiKeyAsync("Other Report User");

        // Seed an approved requirement for project association tests.
        int requirementId;
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var req = new Requirement
            {
                Title = "Phase 3 CLI Initiative",
                Content = "Implement HR and collaboration endpoints",
                SubmitterId = empId,
                Status = RequirementStatus.Approved,
                CreationTime = DateTime.UtcNow
            };
            db.Requirements.Add(req);
            await db.SaveChangesAsync();
            requirementId = req.Id;
        }

        var adminEnv = CreateEnv(adminKey);
        var empEnv = CreateEnv(empKey);
        using var empSdk = CreateSdkClient(empKey).Provider;
        var empClient = empSdk.GetRequiredService<EmployeeCenterApiClient>();
        using var adminSdk = CreateSdkClient(adminKey).Provider;
        var adminClient = adminSdk.GetRequiredService<EmployeeCenterApiClient>();

        // 1. Available weeks + create current week report via CLI.
        var availRes = await EmplCommandApp.Create(empEnv).TestRunAsync(["report", "available-weeks", "--json"]);
        Assert.AreEqual(0, availRes.ProgramReturn, availRes.StdErr);
        Assert.AreEqual(50, JObject.Parse(availRes.StdOut)["weeks"]!.Count());

        var createRes = await EmplCommandApp.Create(empEnv).TestRunAsync([
            "report", "create",
            "--content", "Shipped Users and Roles API",
            "--req", $"{requirementId.ToString(CultureInfo.InvariantCulture)}:16",
            "--json"
        ]);
        Assert.AreEqual(0, createRes.ProgramReturn, createRes.StdErr);
        var createdJson = JObject.Parse(createRes.StdOut);
        Assert.IsFalse(createdJson.Value<bool>("appended"));
        var reportId = createdJson["report"]!.Value<int>("id");
        var weekStart = createdJson["report"]!.Value<DateTime>("weekStartDate");
        Assert.AreEqual(DayOfWeek.Sunday, weekStart.DayOfWeek);
        Assert.AreEqual(weekStart.AddDays(6), createdJson["report"]!.Value<DateTime>("weekEndDate"));

        // 2. Submitting again in the same week (using Wednesday inside the same week) aligns to Sunday and appends!
        var midWeekDate = weekStart.AddDays(3).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var appendRes = await EmplCommandApp.Create(empEnv).TestRunAsync([
            "report", "create",
            "--content", "Shipped Leave and Contract CLI",
            "--week", midWeekDate,
            "--req", $"{requirementId.ToString(CultureInfo.InvariantCulture)}:8",
            "--json"
        ]);
        Assert.AreEqual(0, appendRes.ProgramReturn, appendRes.StdErr);
        var appendedJson = JObject.Parse(appendRes.StdOut);
        Assert.IsTrue(appendedJson.Value<bool>("appended"));
        Assert.AreEqual(reportId, appendedJson["report"]!.Value<int>("id"));
        var combinedContent = appendedJson["report"]!.Value<string>("content")!;
        StringAssert.Contains(combinedContent, "Shipped Users and Roles API");
        StringAssert.Contains(combinedContent, "Shipped Leave and Contract CLI");

        // 3. Edit own recent report succeeds via CLI.
        var editRes = await EmplCommandApp.Create(empEnv).TestRunAsync([
            "report", "update",
            "--id", reportId.ToString(CultureInfo.InvariantCulture),
            "--content", "Consolidated Phase 3 weekly report",
            "--json"
        ]);
        Assert.AreEqual(0, editRes.ProgramReturn, editRes.StdErr);
        Assert.AreEqual("Consolidated Phase 3 weekly report", JObject.Parse(editRes.StdOut)["report"]!.Value<string>("content"));

        // 4. 28-day edit window: owner blocked on old report, admin (CanManageAnyoneWeeklyReport) allowed.
        int oldReportId;
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var oldWeek = weekStart.AddDays(-35);
            var oldReport = new WeeklyReport
            {
                UserId = empId,
                Content = "Historical report",
                WeekStartDate = oldWeek,
                CreateTime = DateTime.UtcNow.AddDays(-35)
            };
            db.WeeklyReports.Add(oldReport);
            await db.SaveChangesAsync();
            oldReportId = oldReport.Id;
        }

        var oldEditEx = await Assert.ThrowsExactlyAsync<AiurBadApiInputException>(() =>
            empClient.UpdateWeeklyReportAsync(oldReportId, new UpdateWeeklyReportRequest
            {
                Content = "Owner late edit"
            }));
        Assert.AreEqual(Code.InvalidInput, oldEditEx.Response.Code);

        var adminOldEdit = await adminClient.UpdateWeeklyReportAsync(oldReportId, new UpdateWeeklyReportRequest
        {
            Content = "Admin corrected historical report"
        });
        Assert.AreEqual("Admin corrected historical report", adminOldEdit.Report.Content);

        // 5. On-behalf-of: employee blocked, admin succeeds.
        var behalfEx = await Assert.ThrowsExactlyAsync<AiurUnexpectedServerResponseException>(() =>
            empClient.CreateWeeklyReportAsync(new CreateWeeklyReportRequest
            {
                Content = "Unauthorized behalf",
                OnBehalfOfUserId = otherId
            }));
        Assert.AreEqual(Code.Unauthorized, behalfEx.Response.Code);

        var prevWeek = weekStart.AddDays(-7).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var adminBehalfRes = await EmplCommandApp.Create(adminEnv).TestRunAsync([
            "report", "create",
            "--content", "Submitted on behalf by admin",
            "--week", prevWeek,
            "--on-behalf-of", otherId,
            "--json"
        ]);
        Assert.AreEqual(0, adminBehalfRes.ProgramReturn, adminBehalfRes.StdErr);
        Assert.AreEqual(otherId, JObject.Parse(adminBehalfRes.StdOut)["report"]!.Value<string>("userId"));

        // 6. ForceProjectAssociation enforcement.
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var setting = await db.GlobalSettings.FirstOrDefaultAsync(s => s.Key == SettingsMap.ForceProjectAssociation);
            if (setting == null)
            {
                db.GlobalSettings.Add(new GlobalSetting { Key = SettingsMap.ForceProjectAssociation, Value = "True" });
            }
            else
            {
                setting.Value = "True";
            }

            await db.SaveChangesAsync();
        }

        try
        {
            var missingReqEx = await Assert.ThrowsExactlyAsync<AiurBadApiInputException>(() =>
                empClient.CreateWeeklyReportAsync(new CreateWeeklyReportRequest
                {
                    Content = "No project attached",
                    WeekStartDate = weekStart.AddDays(-14)
                }));
            Assert.AreEqual(Code.InvalidInput, missingReqEx.Response.Code);

            var unknownReqEx = await Assert.ThrowsExactlyAsync<AiurBadApiInputException>(() =>
                empClient.CreateWeeklyReportAsync(new CreateWeeklyReportRequest
                {
                    Content = "Bad project id",
                    WeekStartDate = weekStart.AddDays(-14),
                    Requirements = [new WeeklyReportRequirementInput { RequirementId = 999999, Hours = 4 }]
                }));
            Assert.AreEqual(Code.InvalidInput, unknownReqEx.Response.Code);

            var withReq = await empClient.CreateWeeklyReportAsync(new CreateWeeklyReportRequest
            {
                Content = "Valid project attached",
                WeekStartDate = weekStart.AddDays(-14),
                Requirements = [new WeeklyReportRequirementInput { RequirementId = requirementId, Hours = 12 }]
            });
            Assert.AreEqual(1, withReq.Report.Requirements.Count);
        }
        finally
        {
            using var scope = Server!.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var setting = await db.GlobalSettings.FirstOrDefaultAsync(s => s.Key == SettingsMap.ForceProjectAssociation);
            if (setting != null)
            {
                setting.Value = "False";
                await db.SaveChangesAsync();
            }
        }

        // 7. Personal notepad read/write & report delete via CLI.
        var noteSetRes = await EmplCommandApp.Create(empEnv).TestRunAsync([
            "report", "notepad-set", "--content", "Remember to demo empl CLI", "--json"
        ]);
        Assert.AreEqual(0, noteSetRes.ProgramReturn, noteSetRes.StdErr);

        var noteGetRes = await EmplCommandApp.Create(empEnv).TestRunAsync(["report", "notepad-get", "--json"]);
        Assert.AreEqual(0, noteGetRes.ProgramReturn, noteGetRes.StdErr);
        Assert.AreEqual("Remember to demo empl CLI", JObject.Parse(noteGetRes.StdOut).Value<string>("content"));

        var delRes = await EmplCommandApp.Create(empEnv).TestRunAsync([
            "report", "delete", "--id", reportId.ToString(CultureInfo.InvariantCulture), "--json"
        ]);
        Assert.AreEqual(0, delRes.ProgramReturn, delRes.StdErr);
    }

    private sealed class StaticTokenProvider(string token) : IEmployeeCenterAccessTokenProvider
    {
        public ValueTask<string?> GetAccessTokenAsync(CancellationToken cancellationToken = default) =>
            ValueTask.FromResult<string?>(token);
    }
}
