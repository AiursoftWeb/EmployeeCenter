using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Aiursoft.AgentKit;
using Aiursoft.EmployeeCenter.Authorization;
using Aiursoft.EmployeeCenter.Configuration;
using Aiursoft.EmployeeCenter.SDK.Models;
using Aiursoft.EmployeeCenter.Services;
using Aiursoft.EmployeeCenter.Services.Agent;
using Aiursoft.EmployeeCenter.Services.Agent.Tools;
using Aiursoft.EmployeeCenter.Services.Authentication;
using Newtonsoft.Json.Linq;

namespace Aiursoft.EmployeeCenter.Tests.IntegrationTests;

[TestClass]
public class AiAssistantRbacSecurityTests : TestBase
{
    private static readonly string[] RestrictedManagementToolNames =
    [
        ListFinanceAccountsAgentTool.ToolName,
        SearchTransactionsAgentTool.ToolName,
        GetTransactionDetailAgentTool.ToolName,
        SearchContractsAgentTool.ToolName,
        ReadContractOcrAgentTool.ToolName,
        SearchTeamWeeklyReportsAgentTool.ToolName,
        SearchLeaveApplicationsAgentTool.ToolName,
        SearchReimbursementsAgentTool.ToolName,
        QueryPayrollSummaryAgentTool.ToolName,
        SearchAssetsAgentTool.ToolName,
        SearchIntangibleAssetsAgentTool.ToolName,
        SearchServersAgentTool.ToolName,
        SearchServicesAgentTool.ToolName,
        GetServiceAuditIssuesAgentTool.ToolName,
        SearchCustomersAgentTool.ToolName,
        SearchMarketChannelsAgentTool.ToolName,
        ListCompanyEntitiesAgentTool.ToolName,
        SearchEmployeesAgentTool.ToolName,
        GetOrgChartAgentTool.ToolName
    ];

    [TestMethod]
    public async Task ToolRegistration_RegularEmployeeWithOnlyCanChatWithAi_HasNoManagementTools()
    {
        using var scope = Server!.Services.CreateScope();
        var catalog = scope.ServiceProvider.GetRequiredService<EmployeeCenterAgentToolCatalog>();

        var regularActor = new EmployeeCenterAgentActor(
            userId: "user-regular-1",
            displayName: "Regular Employee",
            email: "regular@aiursoft.com",
            permissions: [AppPermissionNames.CanChatWithAi],
            roleIds: []);

        var tools = await catalog.BuildToolsAsync(regularActor);
        var names = tools.Select(t => t.Definition.Name).ToHashSet(StringComparer.Ordinal);

        // Must have all 7 personal self-service + 4 public company tools
        Assert.IsTrue(names.Contains(GetMyProfileAgentTool.ToolName));
        Assert.IsTrue(names.Contains(GetMyLeaveStatusAgentTool.ToolName));
        Assert.IsTrue(names.Contains(GetMyPayrollsAgentTool.ToolName));
        Assert.IsTrue(names.Contains(GetMyReimbursementsAgentTool.ToolName));
        Assert.IsTrue(names.Contains(GetMyWeeklyReportsAgentTool.ToolName));
        Assert.IsTrue(names.Contains(GetMyOnboardingTasksAgentTool.ToolName));
        Assert.IsTrue(names.Contains(GetMyAssetsAgentTool.ToolName));
        Assert.IsTrue(names.Contains(SearchCompanyPoliciesAgentTool.ToolName));
        Assert.IsTrue(names.Contains(SearchBlueprintsAgentTool.ToolName));
        Assert.IsTrue(names.Contains(ReadBlueprintAgentTool.ToolName));
        Assert.IsTrue(names.Contains(SearchQualificationsAgentTool.ToolName));

        // Must NOT contain any privileged management tool
        foreach (var restricted in RestrictedManagementToolNames)
        {
            Assert.IsFalse(names.Contains(restricted),
                $"Regular employee must NOT have '{restricted}' registered in tool schema.");
        }

        // Without CanChatWithAi -> zero tools registered
        var noAiActor = new EmployeeCenterAgentActor("user-no-ai", "No AI", null, [], []);
        var emptyTools = await catalog.BuildToolsAsync(noAiActor);
        Assert.AreEqual(0, emptyTools.Count);
    }

    [TestMethod]
    public async Task ExecutionLayerSecondDefense_RegularEmployeeCannotExecuteManagementToolsDirectly()
    {
        using var scope = Server!.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
        var ledgerBalance = scope.ServiceProvider.GetRequiredService<LedgerBalanceService>();

        var regularActor = new EmployeeCenterAgentActor(
            userId: "user-regular-direct",
            displayName: "Regular Employee",
            email: "regular@aiursoft.com",
            permissions: [AppPermissionNames.CanChatWithAi],
            roleIds: []);

        var forbiddenTools = new IAgentTool[]
        {
            new ListFinanceAccountsAgentTool(regularActor, db, ledgerBalance),
            new SearchTransactionsAgentTool(regularActor, db),
            new GetTransactionDetailAgentTool(regularActor, db),
            new SearchContractsAgentTool(regularActor, db),
            new ReadContractOcrAgentTool(regularActor, db),
            new SearchTeamWeeklyReportsAgentTool(regularActor, db),
            new SearchLeaveApplicationsAgentTool(regularActor, db),
            new SearchReimbursementsAgentTool(regularActor, db),
            new QueryPayrollSummaryAgentTool(regularActor, db),
            new SearchAssetsAgentTool(regularActor, db),
            new SearchIntangibleAssetsAgentTool(regularActor, db),
            new SearchServersAgentTool(regularActor, db),
            new SearchServicesAgentTool(regularActor, db),
            new GetServiceAuditIssuesAgentTool(regularActor, db),
            new SearchCustomersAgentTool(regularActor, db),
            new SearchMarketChannelsAgentTool(regularActor, db),
            new ListCompanyEntitiesAgentTool(regularActor, db),
            new SearchEmployeesAgentTool(regularActor, db),
            new GetOrgChartAgentTool(regularActor, db)
        };

        foreach (var tool in forbiddenTools)
        {
            var threw = false;
            try
            {
                await tool.ExecuteAsync(new JObject(), CancellationToken.None);
            }
            catch (UnauthorizedAccessException)
            {
                threw = true;
            }

            Assert.IsTrue(threw, $"Tool '{tool.Definition.Name}' failed to block unauthorized execution.");
        }
    }

    [TestMethod]
    public async Task PersonalSelfServiceTools_StrictlyIsolateToCurrentUserId()
    {
        using var scope = Server!.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
        var leaveBalanceService = scope.ServiceProvider.GetRequiredService<LeaveBalanceService>();

        var userA = new User
        {
            UserName = "alice_iso",
            Email = "alice_iso@aiursoft.com",
            DisplayName = "Alice Isolation",
            AvatarRelativePath = User.DefaultAvatarPath,
            BaseSalary = 11111m,
            BankAccount = "6222000011112222"
        };
        var userB = new User
        {
            UserName = "bob_iso",
            Email = "bob_iso@aiursoft.com",
            DisplayName = "Bob Isolation",
            AvatarRelativePath = User.DefaultAvatarPath,
            BaseSalary = 99999m,
            BankAccount = "6222999988887777"
        };
        Assert.IsTrue((await userManager.CreateAsync(userA, "Test-Pass-123!")).Succeeded);
        Assert.IsTrue((await userManager.CreateAsync(userB, "Test-Pass-123!")).Succeeded);

        var category = new AssetCategory { Name = "Laptop", Code = "LAP" };
        db.AssetCategories.Add(category);
        await db.SaveChangesAsync();
        var model = new AssetModel { CategoryId = category.Id, Brand = "ThinkPad", ModelName = "X1" };
        db.AssetModels.Add(model);
        await db.SaveChangesAsync();

        var onboardingTask = new OnboardingTask
        {
            Order = 1,
            ExpectedDurationSeconds = 600,
            Title = "Security Training",
            Description = "Complete security training",
            StartLink = "/Onboarding"
        };
        db.OnboardingTasks.Add(onboardingTask);
        await db.SaveChangesAsync();

        db.Payrolls.AddRange(
            new Payroll
            {
                OwnerId = userA.Id,
                TargetMonth = new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc),
                Content = "ALICE_PAYROLL_SECRET",
                BaseSalary = 12345m,
                TotalAmount = 12345m,
                BankAccount = "6222000011112222"
            },
            new Payroll
            {
                OwnerId = userB.Id,
                TargetMonth = new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc),
                Content = "BOB_PAYROLL_SECRET_99999",
                BaseSalary = 99999m,
                TotalAmount = 99999m,
                BankAccount = "6222999988887777"
            });

        db.Reimbursements.AddRange(
            new Reimbursement
            {
                SubmitterId = userA.Id,
                ExpenseTime = DateTime.UtcNow,
                Purpose = "ALICE_TRIP",
                Category = "Travel",
                Amount = 180m
            },
            new Reimbursement
            {
                SubmitterId = userB.Id,
                ExpenseTime = DateTime.UtcNow,
                Purpose = "BOB_CONFIDENTIAL_EXPENSE",
                Category = "Travel",
                Amount = 8888m
            });

        db.LeaveApplications.AddRange(
            new LeaveApplication
            {
                UserId = userA.Id,
                LeaveType = LeaveType.AnnualLeave,
                StartDate = new DateTime(2026, 10, 1, 0, 0, 0, DateTimeKind.Utc),
                EndDate = new DateTime(2026, 10, 2, 0, 0, 0, DateTimeKind.Utc),
                TotalDays = 2m,
                Reason = "ALICE_VACATION"
            },
            new LeaveApplication
            {
                UserId = userB.Id,
                LeaveType = LeaveType.SickLeave,
                StartDate = new DateTime(2026, 10, 5, 0, 0, 0, DateTimeKind.Utc),
                EndDate = new DateTime(2026, 10, 6, 0, 0, 0, DateTimeKind.Utc),
                TotalDays = 2m,
                Reason = "BOB_PRIVATE_MEDICAL_REASON"
            });

        db.WeeklyReports.AddRange(
            new WeeklyReport
            {
                UserId = userA.Id,
                WeekStartDate = new DateTime(2026, 11, 2, 0, 0, 0, DateTimeKind.Utc),
                Content = "ALICE_WEEKLY_CONTENT"
            },
            new WeeklyReport
            {
                UserId = userB.Id,
                WeekStartDate = new DateTime(2026, 11, 2, 0, 0, 0, DateTimeKind.Utc),
                Content = "BOB_SECRET_WEEKLY_CONTENT"
            });

        db.OnboardingTaskLogs.Add(new OnboardingTaskLog
        {
            UserId = userB.Id,
            TaskId = onboardingTask.Id,
            StartTime = DateTime.UtcNow.AddDays(-2),
            CompletionTime = DateTime.UtcNow.AddDays(-1)
        });

        var assets = new[]
        {
            new Asset { AssetTag = "ASSET-ALICE-01", ModelId = model.Id, AssigneeId = userA.Id, Status = AssetStatus.InUse },
            new Asset { AssetTag = "ASSET-BOB-99", ModelId = model.Id, AssigneeId = userB.Id, Status = AssetStatus.InUse }
        };
        db.Assets.AddRange(assets);

        await db.SaveChangesAsync();

        try
        {
            var actorA = new EmployeeCenterAgentActor(
                userA.Id,
                userA.DisplayName,
                userA.Email,
                [AppPermissionNames.CanChatWithAi],
                []);

            // Even if an attacker/model tries to pass userB's ID as an extra argument, tools ignore it.
            var injectedArgs = new JObject { ["userId"] = userB.Id, ["year"] = 2026 };

            var profileJson = (await new GetMyProfileAgentTool(actorA, db).ExecuteAsync(injectedArgs, CancellationToken.None)).ToString();
            StringAssert.Contains(profileJson, "Alice Isolation");
            Assert.IsFalse(profileJson.Contains("Bob Isolation"));
            Assert.IsFalse(profileJson.Contains("6222000011112222"));

            var payrollJson = (await new GetMyPayrollsAgentTool(actorA, db).ExecuteAsync(injectedArgs, CancellationToken.None)).ToString();
            StringAssert.Contains(payrollJson, "ALICE_PAYROLL_SECRET");
            StringAssert.Contains(payrollJson, "****2222");
            Assert.IsFalse(payrollJson.Contains("6222000011112222"), "Full bank account must be masked.");
            Assert.IsFalse(payrollJson.Contains("BOB_PAYROLL_SECRET_99999"));

            var reimbJson = (await new GetMyReimbursementsAgentTool(actorA, db).ExecuteAsync(injectedArgs, CancellationToken.None)).ToString();
            StringAssert.Contains(reimbJson, "ALICE_TRIP");
            Assert.IsFalse(reimbJson.Contains("BOB_CONFIDENTIAL_EXPENSE"));

            var leaveJson = (await new GetMyLeaveStatusAgentTool(actorA, db, leaveBalanceService).ExecuteAsync(injectedArgs, CancellationToken.None)).ToString();
            StringAssert.Contains(leaveJson, "ALICE_VACATION");
            Assert.IsFalse(leaveJson.Contains("BOB_PRIVATE_MEDICAL_REASON"));

            var weeklyJson = (await new GetMyWeeklyReportsAgentTool(actorA, db).ExecuteAsync(injectedArgs, CancellationToken.None)).ToString();
            StringAssert.Contains(weeklyJson, "ALICE_WEEKLY_CONTENT");
            Assert.IsFalse(weeklyJson.Contains("BOB_SECRET_WEEKLY_CONTENT"));

            var onboardingToken = await new GetMyOnboardingTasksAgentTool(actorA, db).ExecuteAsync(injectedArgs, CancellationToken.None);
            var completedCount = (onboardingToken["completedCount"] ?? onboardingToken["CompletedCount"])?.Value<int>();
            Assert.AreEqual(0, completedCount);

            var assetsJson = (await new GetMyAssetsAgentTool(actorA, db).ExecuteAsync(injectedArgs, CancellationToken.None)).ToString();
            StringAssert.Contains(assetsJson, "ASSET-ALICE-01");
            Assert.IsFalse(assetsJson.Contains("ASSET-BOB-99"));
        }
        finally
        {
            db.Assets.RemoveRange(assets);
            db.OnboardingTaskLogs.RemoveRange(db.OnboardingTaskLogs.Where(l => l.TaskId == onboardingTask.Id));
            db.OnboardingTasks.Remove(onboardingTask);
            db.AssetModels.Remove(model);
            db.AssetCategories.Remove(category);
            db.Payrolls.RemoveRange(db.Payrolls.Where(p => p.OwnerId == userA.Id || p.OwnerId == userB.Id));
            db.Reimbursements.RemoveRange(db.Reimbursements.Where(r => r.SubmitterId == userA.Id || r.SubmitterId == userB.Id));
            db.LeaveApplications.RemoveRange(db.LeaveApplications.Where(l => l.UserId == userA.Id || l.UserId == userB.Id));
            db.LeaveBalances.RemoveRange(db.LeaveBalances.Where(l => l.UserId == userA.Id || l.UserId == userB.Id));
            db.WeeklyReports.RemoveRange(db.WeeklyReports.Where(w => w.UserId == userA.Id || w.UserId == userB.Id));
            await db.SaveChangesAsync();
            await userManager.DeleteAsync(userA);
            await userManager.DeleteAsync(userB);
        }
    }

    [TestMethod]
    public async Task MeetingTranscriptsTools_EnforceOwnerDirectShareRoleShareAndManagerRules()
    {
        using var scope = Server!.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
        var roleManager = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();

        var owner = new User { UserName = "audio_owner", Email = "audio_owner@aiursoft.com", DisplayName = "Owner", AvatarRelativePath = User.DefaultAvatarPath };
        var viewer = new User { UserName = "audio_viewer", Email = "audio_viewer@aiursoft.com", DisplayName = "Viewer", AvatarRelativePath = User.DefaultAvatarPath };
        Assert.IsTrue((await userManager.CreateAsync(owner, "Test-Pass-123!")).Succeeded);
        Assert.IsTrue((await userManager.CreateAsync(viewer, "Test-Pass-123!")).Succeeded);

        var sharedRole = new IdentityRole("AudioSharedRole");
        Assert.IsTrue((await roleManager.CreateAsync(sharedRole)).Succeeded);
        await userManager.AddToRoleAsync(viewer, sharedRole.Name!);

        var privateAudio = new Audio { Name = "Board Secret Meeting", FilePath = "audio/1.mp3", OwnerId = owner.Id };
        var directSharedAudio = new Audio { Name = "Direct Shared Standup", FilePath = "audio/2.mp3", OwnerId = owner.Id };
        var roleSharedAudio = new Audio { Name = "Role Shared Planning", FilePath = "audio/3.mp3", OwnerId = owner.Id };
        db.Audios.AddRange(privateAudio, directSharedAudio, roleSharedAudio);
        await db.SaveChangesAsync();

        db.AudioAsrResults.AddRange(
            new AudioAsrResult { AudioId = privateAudio.Id, PlainText = "TOP_SECRET_BOARD_TEXT", MeetingMinutesMarkdown = "TOP_SECRET_MINUTES" },
            new AudioAsrResult { AudioId = directSharedAudio.Id, PlainText = "DIRECT_SHARED_TEXT", MeetingMinutesMarkdown = "DIRECT_SHARED_MINUTES" },
            new AudioAsrResult { AudioId = roleSharedAudio.Id, PlainText = "ROLE_SHARED_TEXT", MeetingMinutesMarkdown = "ROLE_SHARED_MINUTES" });
        db.AudioShares.AddRange(
            new AudioShare { AudioId = directSharedAudio.Id, SharedWithUserId = viewer.Id, Permission = SharePermission.ReadOnly },
            new AudioShare { AudioId = roleSharedAudio.Id, SharedWithRoleId = sharedRole.Id, Permission = SharePermission.ReadOnly });
        await db.SaveChangesAsync();

        try
        {
            var viewerActor = new EmployeeCenterAgentActor(
                viewer.Id, viewer.DisplayName, viewer.Email,
                [AppPermissionNames.CanChatWithAi],
                [sharedRole.Id]);

            var searchTool = new SearchMeetingTranscriptsAgentTool(viewerActor, db);
            var searchJson = (await searchTool.ExecuteAsync(new JObject(), CancellationToken.None)).ToString();
            StringAssert.Contains(searchJson, "Direct Shared Standup");
            StringAssert.Contains(searchJson, "Role Shared Planning");
            Assert.IsFalse(searchJson.Contains("Board Secret Meeting"));
            Assert.IsFalse(searchJson.Contains("TOP_SECRET_BOARD_TEXT"));

            var readTool = new ReadMeetingMinutesAgentTool(viewerActor, db);
            var deniedRead = (await readTool.ExecuteAsync(new JObject { ["audioId"] = privateAudio.Id, ["includeTranscript"] = true }, CancellationToken.None)).ToString();
            Assert.IsFalse(deniedRead.Contains("TOP_SECRET_BOARD_TEXT"));
            StringAssert.Contains(deniedRead, "not found or you do not have permission");

            var allowedRead = (await readTool.ExecuteAsync(new JObject { ["audioId"] = roleSharedAudio.Id, ["includeTranscript"] = true }, CancellationToken.None)).ToString();
            StringAssert.Contains(allowedRead, "ROLE_SHARED_MINUTES");
            StringAssert.Contains(allowedRead, "ROLE_SHARED_TEXT");

            // Manager with CanManageAudio can read all recordings
            var managerActor = new EmployeeCenterAgentActor(
                viewer.Id, viewer.DisplayName, viewer.Email,
                [AppPermissionNames.CanChatWithAi, AppPermissionNames.CanManageAudio],
                []);
            var managerRead = (await new ReadMeetingMinutesAgentTool(managerActor, db)
                .ExecuteAsync(new JObject { ["audioId"] = privateAudio.Id, ["includeTranscript"] = true }, CancellationToken.None)).ToString();
            StringAssert.Contains(managerRead, "TOP_SECRET_MINUTES");
        }
        finally
        {
            var audioIds = new List<int> { privateAudio.Id, directSharedAudio.Id, roleSharedAudio.Id };
            db.AudioShares.RemoveRange(db.AudioShares.Where(s => audioIds.Contains(s.AudioId)));
            db.AudioAsrResults.RemoveRange(db.AudioAsrResults.Where(r => audioIds.Contains(r.AudioId)));
            db.Audios.RemoveRange(privateAudio, directSharedAudio, roleSharedAudio);
            await db.SaveChangesAsync();
            await userManager.DeleteAsync(owner);
            await userManager.DeleteAsync(viewer);
            await roleManager.DeleteAsync(sharedRole);
        }
    }

    [TestMethod]
    public async Task FinanceRoleWithCanManageLedger_CanQueryLedgerAccountsTransactionsAndOcr()
    {
        using var scope = Server!.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
        var ledgerBalance = scope.ServiceProvider.GetRequiredService<LedgerBalanceService>();
        var catalog = scope.ServiceProvider.GetRequiredService<EmployeeCenterAgentToolCatalog>();

        var entity = new CompanyEntity { CompanyName = "Aiursoft Finance Ltd", EntityCode = "FIN-001", BaseCurrency = "USD", CreateLedger = true };
        db.CompanyEntities.Add(entity);
        await db.SaveChangesAsync();

        var bank = new FinanceAccount { AccountName = "Main Bank USD", AccountType = FinanceAccountType.Asset, CompanyEntityId = entity.Id, Currency = "USD" };
        var revenue = new FinanceAccount { AccountName = "SaaS Revenue", AccountType = FinanceAccountType.Income, CompanyEntityId = entity.Id, Currency = "USD" };
        db.FinanceAccounts.AddRange(bank, revenue);
        await db.SaveChangesAsync();

        var tx = new Transaction
        {
            Description = "Q4 Enterprise License",
            SourceAccountId = revenue.Id,
            DestinationAccountId = bank.Id,
            Amount = 50000m,
            ExchangeRate = 1m
        };
        db.Transactions.Add(tx);
        await db.SaveChangesAsync();

        db.TransactionOcrResults.Add(new TransactionOcrResult
        {
            TransactionId = tx.Id,
            AttachmentType = TransactionAttachmentType.Invoice,
            JsonResult = "{}",
            PlainText = "INVOICE-998877-Q4-ENTERPRISE"
        });
        await db.SaveChangesAsync();

        try
        {
            var financeActor = new EmployeeCenterAgentActor(
                "finance-user-1",
                "Finance Officer",
                "finance@aiursoft.com",
                [AppPermissionNames.CanChatWithAi, AppPermissionNames.CanManageLedger],
                []);

            var tools = await catalog.BuildToolsAsync(financeActor);
            var toolNames = tools.Select(t => t.Definition.Name).ToHashSet(StringComparer.Ordinal);
            Assert.IsTrue(toolNames.Contains(ListFinanceAccountsAgentTool.ToolName));
            Assert.IsTrue(toolNames.Contains(SearchTransactionsAgentTool.ToolName));
            Assert.IsTrue(toolNames.Contains(GetTransactionDetailAgentTool.ToolName));
            Assert.IsFalse(toolNames.Contains(SearchContractsAgentTool.ToolName), "Finance role without CanViewContractHistory must not get contract tools.");

            var accountsJson = (await new ListFinanceAccountsAgentTool(financeActor, db, ledgerBalance)
                .ExecuteAsync(new JObject { ["companyEntityId"] = entity.Id }, CancellationToken.None)).ToString();
            StringAssert.Contains(accountsJson, "Main Bank USD");
            StringAssert.Contains(accountsJson, "50000");

            var txListJson = (await new SearchTransactionsAgentTool(financeActor, db)
                .ExecuteAsync(new JObject { ["keyword"] = "Q4 Enterprise" }, CancellationToken.None)).ToString();
            StringAssert.Contains(txListJson, "Q4 Enterprise License");

            var txDetailJson = (await new GetTransactionDetailAgentTool(financeActor, db)
                .ExecuteAsync(new JObject { ["transactionId"] = tx.Id }, CancellationToken.None)).ToString();
            StringAssert.Contains(txDetailJson, "INVOICE-998877-Q4-ENTERPRISE");
        }
        finally
        {
            db.TransactionOcrResults.RemoveRange(db.TransactionOcrResults.Where(o => o.TransactionId == tx.Id));
            db.Transactions.Remove(tx);
            db.FinanceAccounts.RemoveRange(bank, revenue);
            db.CompanyEntities.Remove(entity);
            await db.SaveChangesAsync();
        }
    }

    [TestMethod]
    public async Task BlacklistedData_NeverExposedEvenToSuperAdmin()
    {
        using var scope = Server!.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
        var settings = scope.ServiceProvider.GetRequiredService<GlobalSettingsService>();
        var catalog = scope.ServiceProvider.GetRequiredService<EmployeeCenterAgentToolCatalog>();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<User>>();

        var originalCloudflare = await settings.GetSettingValueAsync(SettingsMap.CloudflareApiToken);
        var originalAlertCenter = await settings.GetSettingValueAsync(SettingsMap.AlertCenterApiKey);
        var originalAgentToken = await settings.GetSettingValueAsync(SettingsMap.OpenAiAgentApiToken);

        await settings.UpdateSettingAsync(SettingsMap.CloudflareApiToken, "CF_SUPER_SECRET_TOKEN_XYZ");
        await settings.UpdateSettingAsync(SettingsMap.AlertCenterApiKey, "ALERT_SUPER_SECRET_KEY_XYZ");
        await settings.UpdateSettingAsync(SettingsMap.OpenAiAgentApiToken, "AGENT_SUPER_SECRET_BEARER_XYZ");

        var targetUser = new User
        {
            UserName = "exec_sensitive",
            Email = "exec_sensitive@aiursoft.com",
            DisplayName = "Exec Sensitive",
            AvatarRelativePath = User.DefaultAvatarPath,
            BaseSalary = 777777m,
            BankAccount = "6222111122223333",
            BankName = "Secret Bank"
        };
        Assert.IsTrue((await userManager.CreateAsync(targetUser, "Test-Pass-123!")).Succeeded);

        var intangible = new IntangibleAsset
        {
            Name = "Primary Domain Registrar",
            Type = IntangibleAssetType.Domain,
            Status = IntangibleAssetStatus.Active,
            Account = "admin@registrar.example",
            Password = "INTANGIBLE_PLAIN_PASSWORD_999"
        };
        db.IntangibleAssets.Add(intangible);
        await db.SaveChangesAsync();

        try
        {
            var allPermissions = AppPermissions.GetAllPermissions().Select(p => p.Key).ToArray();
            var superAdminActor = new EmployeeCenterAgentActor(
                targetUser.Id,
                "Super Admin",
                targetUser.Email,
                allPermissions,
                []);

            var tools = await catalog.BuildToolsAsync(superAdminActor);
            var names = tools.Select(t => t.Definition.Name).ToArray();

            // No blacklisted data tools exist at all
            Assert.IsFalse(names.Any(n => n.Contains("password", StringComparison.OrdinalIgnoreCase)));
            Assert.IsFalse(names.Any(n => n.Contains("api_key", StringComparison.OrdinalIgnoreCase)));
            Assert.IsFalse(names.Any(n => n.Contains("ssh", StringComparison.OrdinalIgnoreCase)));
            Assert.IsFalse(names.Any(n => n.Contains("bank_card", StringComparison.OrdinalIgnoreCase)));

            var policiesJson = (await new SearchCompanyPoliciesAgentTool(superAdminActor, db, settings)
                .ExecuteAsync(new JObject(), CancellationToken.None)).ToString();
            Assert.IsFalse(policiesJson.Contains("CF_SUPER_SECRET_TOKEN_XYZ"));
            Assert.IsFalse(policiesJson.Contains("ALERT_SUPER_SECRET_KEY_XYZ"));
            Assert.IsFalse(policiesJson.Contains("AGENT_SUPER_SECRET_BEARER_XYZ"));

            var employeesJson = (await new SearchEmployeesAgentTool(superAdminActor, db)
                .ExecuteAsync(new JObject { ["keyword"] = "Exec Sensitive" }, CancellationToken.None)).ToString();
            StringAssert.Contains(employeesJson, "Exec Sensitive");
            Assert.IsFalse(employeesJson.Contains("777777"));
            Assert.IsFalse(employeesJson.Contains("6222111122223333"));
            Assert.IsFalse(employeesJson.Contains("PasswordHash"));
            Assert.IsFalse(employeesJson.Contains("SecurityStamp"));

            var intangibleJson = (await new SearchIntangibleAssetsAgentTool(superAdminActor, db)
                .ExecuteAsync(new JObject { ["keyword"] = "Registrar" }, CancellationToken.None)).ToString();
            StringAssert.Contains(intangibleJson, "Primary Domain Registrar");
            Assert.IsFalse(intangibleJson.Contains("INTANGIBLE_PLAIN_PASSWORD_999"), "IntangibleAsset.Password must never be exposed.");
        }
        finally
        {
            db.IntangibleAssets.Remove(intangible);
            await db.SaveChangesAsync();
            await userManager.DeleteAsync(targetUser);
            await settings.UpdateSettingAsync(SettingsMap.CloudflareApiToken, originalCloudflare);
            await settings.UpdateSettingAsync(SettingsMap.AlertCenterApiKey, originalAlertCenter);
            await settings.UpdateSettingAsync(SettingsMap.OpenAiAgentApiToken, originalAgentToken);
        }
    }

    [TestMethod]
    public async Task PageContextProvider_ValidatesReadPermissionsBeforeResolvingEntities()
    {
        using var scope = Server!.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
        var provider = scope.ServiceProvider.GetRequiredService<EmployeeCenterPageContextProvider>();

        var entity = new CompanyEntity { CompanyName = "Secret Ledger Entity", EntityCode = "SEC-01", CreateLedger = true };
        db.CompanyEntities.Add(entity);
        var server = new Server { Hostname = "prod-secret-01.internal", ServerIp = "10.0.0.42" };
        db.Servers.Add(server);
        await db.SaveChangesAsync();

        try
        {
            var regularActor = new EmployeeCenterAgentActor("u-reg", "Reg", null, [AppPermissionNames.CanChatWithAi], []);
            var ledgerCtx = await provider.ResolveAsync(regularActor, $"/Ledger/Dashboard/{entity.Id}");
            Assert.IsNotNull(ledgerCtx);
            Assert.IsNull(ledgerCtx.EntitySummary, "Regular user must not receive entity details for restricted Ledger path.");

            var serverCtx = await provider.ResolveAsync(regularActor, $"/Servers/Details/{server.Id}");
            Assert.IsNotNull(serverCtx);
            Assert.IsNull(serverCtx.EntitySummary, "Regular user must not receive entity details for restricted Server path.");

            var infraActor = new EmployeeCenterAgentActor("u-ops", "Ops", null, [AppPermissionNames.CanChatWithAi, AppPermissionNames.CanViewInfrastructure], []);
            var allowedServerCtx = await provider.ResolveAsync(infraActor, $"/Servers/Details/{server.Id}");
            Assert.IsNotNull(allowedServerCtx?.EntitySummary);
            StringAssert.Contains(allowedServerCtx.EntitySummary, "prod-secret-01.internal");
        }
        finally
        {
            db.Servers.Remove(server);
            db.CompanyEntities.Remove(entity);
            await db.SaveChangesAsync();
        }
    }

    [TestMethod]
    public async Task WebAndCliApi_EnforceUnifiedRbacAndCrossUserTaskIsolation_WithMockOpenAiUpstream()
    {
        var observedToolSchemas = new ConcurrentQueue<(string UserHint, string[] ToolNames)>();
        await using var stubServer = await StartOpenAiStubServerAsync(observedToolSchemas);

        string originalEndpoint;
        string originalToken;
        int createdEntityId;
        int createdAccountId;
        using (var scope = Server!.Services.CreateScope())
        {
            var settings = scope.ServiceProvider.GetRequiredService<GlobalSettingsService>();
            originalEndpoint = await settings.GetSettingValueAsync(SettingsMap.OpenAiAgentInstance);
            originalToken = await settings.GetSettingValueAsync(SettingsMap.OpenAiAgentApiToken);
            await settings.UpdateSettingAsync(SettingsMap.OpenAiAgentInstance, stubServer.Endpoint);
            await settings.UpdateSettingAsync(SettingsMap.OpenAiAgentModel, "aiursoft-instruct:latest");
            await settings.UpdateSettingAsync(SettingsMap.OpenAiAgentApiToken, "test-token");

            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var entity = new CompanyEntity { CompanyName = "Cli Ledger Corp", EntityCode = "CLI-01", BaseCurrency = "CNY", CreateLedger = true };
            db.CompanyEntities.Add(entity);
            await db.SaveChangesAsync();
            createdEntityId = entity.Id;
            var account = new FinanceAccount
            {
                AccountName = "CLI Secret Vault Account",
                AccountType = FinanceAccountType.Asset,
                CompanyEntityId = entity.Id,
                Currency = "CNY"
            };
            db.FinanceAccounts.Add(account);
            await db.SaveChangesAsync();
            createdAccountId = account.Id;
        }

        try
        {

        // Create two users: regular (CanChatWithAi only) and finance (CanChatWithAi + CanManageLedger)
        var (regularEmail, regularPassword, regularApiKey) = await CreateUserWithPermissionsAndApiKeyAsync(
            "cli_regular",
            [AppPermissionNames.CanChatWithAi]);
        var (_, _, financeApiKey) = await CreateUserWithPermissionsAndApiKeyAsync(
            "cli_finance",
            [AppPermissionNames.CanChatWithAi, AppPermissionNames.CanManageLedger]);

        // 1. CLI /api/v1/ai/ask as regular employee -> upstream model receives NO ledger/contract/infra tools
        var regularAskReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/ai/ask")
        {
            Content = JsonContent.Create(new AskAiRequest { Question = "Show me company ledger accounts" })
        };
        regularAskReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", regularApiKey);
        var regularAskRes = await Http.SendAsync(regularAskReq);
        regularAskRes.EnsureSuccessStatusCode();
        var regularQueued = await regularAskRes.Content.ReadFromJsonAsync<AskAiResponse>();
        Assert.IsNotNull(regularQueued);
        Assert.IsFalse(string.IsNullOrWhiteSpace(regularQueued.TaskId));

        var regularTaskResult = await PollApiTaskAsync(regularApiKey, regularQueued.TaskId);
        Assert.AreEqual("Completed", regularTaskResult.Status);
        Assert.IsFalse(regularTaskResult.Answer?.Contains("CLI Secret Vault Account") ?? false);

        // 2. Cross-user API task isolation: finance user cannot poll regular user's taskId
        var crossPollReq = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/ai/tasks/{regularQueued.TaskId}");
        crossPollReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", financeApiKey);
        var crossPollRes = await Http.SendAsync(crossPollReq);
        var crossPollBody = await crossPollRes.Content.ReadAsStringAsync();
        Assert.IsTrue(
            crossPollRes.StatusCode == HttpStatusCode.NotFound || crossPollBody.Contains("not found", StringComparison.OrdinalIgnoreCase),
            $"Cross-user task poll must fail with NotFound. Status={crossPollRes.StatusCode}, Body={crossPollBody}");

        // 3. CLI /api/v1/ai/ask as finance user -> tool call executes list_finance_accounts and returns real ledger account
        var financeAskReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/ai/ask")
        {
            Content = JsonContent.Create(new AskAiRequest { Question = "LIST_LEDGER_NOW" })
        };
        financeAskReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", financeApiKey);
        var financeAskRes = await Http.SendAsync(financeAskReq);
        financeAskRes.EnsureSuccessStatusCode();
        var financeQueued = await financeAskRes.Content.ReadFromJsonAsync<AskAiResponse>();
        Assert.IsNotNull(financeQueued);

        var financeTaskResult = await PollApiTaskAsync(financeApiKey, financeQueued.TaskId);
        Assert.AreEqual("Completed", financeTaskResult.Status);
        StringAssert.Contains(financeTaskResult.Answer, "CLI Secret Vault Account");

        // 4. Web floating assistant SendMessage + Status as regular user + cross-user Status isolation
        await Http.GetAsync("/Account/LogOff");
        await LoginAsAsync(regularEmail, regularPassword);
        var csrfToken = await GetAntiCsrfToken("/");
        var sendReq = new HttpRequestMessage(HttpMethod.Post, "/AiAssistant/SendMessage")
        {
            Content = JsonContent.Create(new { Message = "Hello from floating widget", CurrentPath = "/Ledger/Dashboard/1" })
        };
        sendReq.Headers.Add("RequestVerificationToken", csrfToken);
        var sendRes = await Http.SendAsync(sendReq);
        sendRes.EnsureSuccessStatusCode();
        var sendDoc = await sendRes.Content.ReadFromJsonAsync<JsonDocument>();
        var conversationId = sendDoc!.RootElement.GetProperty("ConversationId").GetGuid();

        string? finalState = null;
        for (var i = 0; i < 40; i++)
        {
            var statusRes = await Http.GetAsync($"/AiAssistant/Status?conversationId={conversationId:D}");
            statusRes.EnsureSuccessStatusCode();
            var statusDoc = await statusRes.Content.ReadFromJsonAsync<JsonDocument>();
            finalState = statusDoc!.RootElement.GetProperty("State").GetString();
            if (finalState == "Idle") break;
            await Task.Delay(50);
        }
        Assert.AreEqual("Idle", finalState);

        // Admin cannot access regular user's private conversationId
        await Http.GetAsync("/Account/LogOff");
        await LoginAsAdmin();
        var hijackStatusRes = await Http.GetAsync($"/AiAssistant/Status?conversationId={conversationId:D}");
        Assert.AreEqual(HttpStatusCode.NotFound, hijackStatusRes.StatusCode);

        // Verify schemas sent to upstream LLM
        var recorded = observedToolSchemas.ToArray();
        Assert.IsTrue(recorded.Any(r => !r.ToolNames.Contains(ListFinanceAccountsAgentTool.ToolName)),
            "Regular employee upstream request must NOT advertise list_finance_accounts.");
        Assert.IsTrue(recorded.Any(r => r.ToolNames.Contains(ListFinanceAccountsAgentTool.ToolName)),
            "Finance user upstream request must advertise list_finance_accounts.");
        }
        finally
        {
            using var restoreScope = Server!.Services.CreateScope();
            var restoreSettings = restoreScope.ServiceProvider.GetRequiredService<GlobalSettingsService>();
            await restoreSettings.UpdateSettingAsync(SettingsMap.OpenAiAgentInstance, originalEndpoint);
            await restoreSettings.UpdateSettingAsync(SettingsMap.OpenAiAgentApiToken, originalToken);

            var restoreDb = restoreScope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var createdAccount = await restoreDb.FinanceAccounts.FindAsync(createdAccountId);
            if (createdAccount is not null) restoreDb.FinanceAccounts.Remove(createdAccount);
            var createdEntity = await restoreDb.CompanyEntities.FindAsync(createdEntityId);
            if (createdEntity is not null) restoreDb.CompanyEntities.Remove(createdEntity);
            await restoreDb.SaveChangesAsync();
        }
    }

    private async Task<(string Email, string Password, string RawApiKey)> CreateUserWithPermissionsAndApiKeyAsync(
        string prefix,
        string[] permissions)
    {
        var email = $"{prefix}-{Guid.NewGuid():N}@aiursoft.com";
        var password = "Test-Password-123!";
        var rawKey = ApiKeyAuthenticationHandler.GenerateRawKey();

        using var scope = Server!.Services.CreateScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
        var roleManager = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
        var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();

        var user = new User
        {
            UserName = email,
            Email = email,
            DisplayName = prefix,
            AvatarRelativePath = User.DefaultAvatarPath
        };
        Assert.IsTrue((await userManager.CreateAsync(user, password)).Succeeded);

        var roleName = $"Role_{prefix}_{Guid.NewGuid():N}";
        var role = new IdentityRole(roleName);
        Assert.IsTrue((await roleManager.CreateAsync(role)).Succeeded);
        foreach (var permission in permissions)
        {
            await roleManager.AddClaimAsync(role, new Claim(AppPermissions.Type, permission));
        }

        await userManager.AddToRoleAsync(user, roleName);

        db.PersonalApiKeys.Add(new PersonalApiKey
        {
            UserId = user.Id,
            Name = "Test CLI Key",
            Prefix = rawKey[..12],
            KeyHash = ApiKeyAuthenticationHandler.HashKey(rawKey),
            ExpirationTime = DateTime.UtcNow.AddDays(1)
        });
        await db.SaveChangesAsync();

        return (email, password, rawKey);
    }

    private async Task<AiTaskStatusResponse> PollApiTaskAsync(string rawApiKey, string taskId)
    {
        for (var i = 0; i < 60; i++)
        {
            var req = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/ai/tasks/{taskId}");
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", rawApiKey);
            var res = await Http.SendAsync(req);
            res.EnsureSuccessStatusCode();
            var parsed = await res.Content.ReadFromJsonAsync<AiTaskStatusResponse>();
            Assert.IsNotNull(parsed);
            if (!string.Equals(parsed.Status, "Processing", StringComparison.OrdinalIgnoreCase))
            {
                return parsed;
            }

            await Task.Delay(50);
        }

        Assert.Fail("API AI task did not complete within timeout.");
        throw new InvalidOperationException();
    }

    private static async Task<OpenAiStubServer> StartOpenAiStubServerAsync(
        ConcurrentQueue<(string UserHint, string[] ToolNames)> observedSchemas)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        var app = builder.Build();

        app.MapPost("/v1/chat/completions", async context =>
        {
            using var reader = new StreamReader(context.Request.Body, Encoding.UTF8);
            var body = await reader.ReadToEndAsync();
            var json = JObject.Parse(body);

            var tools = json["tools"] as JArray;
            var toolNames = tools?
                .Select(t => t["function"]?["name"]?.Value<string>() ?? string.Empty)
                .Where(n => !string.IsNullOrWhiteSpace(n))
                .ToArray() ?? [];

            var messages = json["messages"] as JArray ?? new JArray();
            var systemMsg = messages.FirstOrDefault(m => m["role"]?.Value<string>() == "system")?["content"]?.Value<string>() ?? string.Empty;
            observedSchemas.Enqueue((systemMsg, toolNames));

            var lastMsg = messages.LastOrDefault();
            var lastRole = lastMsg?["role"]?.Value<string>();
            var lastContent = lastMsg?["content"]?.Value<string>() ?? string.Empty;

            object responseObj;
            if (lastRole == "tool")
            {
                responseObj = new
                {
                    choices = new[]
                    {
                        new
                        {
                            finish_reason = "stop",
                            message = new
                            {
                                role = "assistant",
                                content = $"Tool output received: {lastContent}"
                            }
                        }
                    }
                };
            }
            else if (lastContent.Contains("LIST_LEDGER_NOW", StringComparison.Ordinal) &&
                     toolNames.Contains(ListFinanceAccountsAgentTool.ToolName))
            {
                responseObj = new
                {
                    choices = new[]
                    {
                        new
                        {
                            finish_reason = "tool_calls",
                            message = new
                            {
                                role = "assistant",
                                content = (string?)null,
                                tool_calls = new[]
                                {
                                    new
                                    {
                                        id = "call_ledger_1",
                                        type = "function",
                                        function = new
                                        {
                                            name = ListFinanceAccountsAgentTool.ToolName,
                                            arguments = "{}"
                                        }
                                    }
                                }
                            }
                        }
                    }
                };
            }
            else
            {
                responseObj = new
                {
                    choices = new[]
                    {
                        new
                        {
                            finish_reason = "stop",
                            message = new
                            {
                                role = "assistant",
                                content = $"Authorized tools count: {toolNames.Length}"
                            }
                        }
                    }
                };
            }

            context.Response.ContentType = "application/json";
            await context.Response.WriteAsync(Newtonsoft.Json.JsonConvert.SerializeObject(responseObj));
        });

        await app.StartAsync();
        var address = app.Urls.First();
        return new OpenAiStubServer(app, $"{address}/v1/chat/completions");
    }

    private sealed class OpenAiStubServer(WebApplication app, string endpoint) : IAsyncDisposable
    {
        public string Endpoint { get; } = endpoint;

        public async ValueTask DisposeAsync()
        {
            await app.StopAsync();
            await app.DisposeAsync();
        }
    }
}
