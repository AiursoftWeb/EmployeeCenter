using System.Globalization;
using System.IO.Compression;
using System.Text;
using Aiursoft.AiurProtocol.Exceptions;
using Aiursoft.AiurProtocol.Models;
using Aiursoft.EmployeeCenter.Authorization;
using Aiursoft.EmployeeCenter.Client;
using Aiursoft.EmployeeCenter.Configuration;
using Aiursoft.EmployeeCenter.SDK;
using Aiursoft.EmployeeCenter.SDK.Models;
using Aiursoft.EmployeeCenter.Services;
using AngleSharp.Html.Parser;
using Newtonsoft.Json.Linq;
using SkiaSharp;

namespace Aiursoft.EmployeeCenter.Tests.IntegrationTests;

[TestClass]
public class Phase5RemainingDomainsApiAndCliTests : TestBase
{
    private string _tempDir = null!;

    [TestInitialize]
    public void CreateTempWorkspace()
    {
        _tempDir = Directory.CreateTempSubdirectory("EmplPhase5Tests-").FullName;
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
            var roleName = $"Phase5Role-{Guid.NewGuid():N}";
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

    private async Task<(int ExitCode, string StdOut, string StdErr)> RunCliAsync(EmplCliEnvironment env, params string[] args)
    {
        var stdout = new StringWriter(new StringBuilder());
        var stderr = new StringWriter(new StringBuilder());
        var previousOut = Console.Out;
        var previousErr = Console.Error;
        try
        {
            Console.SetOut(stdout);
            Console.SetError(stderr);
            var app = EmplCommandApp.Create(env);
            var exitCode = await app.RunAsync(args);
            return (exitCode, stdout.ToString(), stderr.ToString());
        }
        finally
        {
            Console.SetOut(previousOut);
            Console.SetError(previousErr);
        }
    }

    private async Task<int> CreateCompanyEntityAsync(string name)
    {
        using var scope = Server!.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
        var entity = new CompanyEntity
        {
            CompanyName = name,
            CompanyNameEnglish = $"{name} Ltd.",
            EntityCode = $"USCC-{Guid.NewGuid():N}"[..18]
        };
        db.CompanyEntities.Add(entity);
        await db.SaveChangesAsync();
        return entity.Id;
    }

    private static byte[] CreateSyntheticPng(int width = 768, int height = 768)
    {
        using var bitmap = new SKBitmap(width, height);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.White);
        using var paint = new SKPaint();
        paint.Color = SKColors.DarkSlateGray;
        paint.StrokeWidth = 3;
        for (var y = 40; y < height - 40; y += 30)
        {
            canvas.DrawLine(40, y, width - 40, y, paint);
        }

        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    [TestMethod]
    public async Task CollectionChannelsAndRecordsEndToEnd()
    {
        var (_, _, adminKey, _) = await RegisterUserWithApiKeyAsync(
            "Collection Admin",
            AppPermissionNames.CanViewCollectionChannels,
            AppPermissionNames.CanManageCollectionChannels);
        var (_, _, plainKey, _) = await RegisterUserWithApiKeyAsync("Plain Employee");

        var payerId = await CreateCompanyEntityAsync("Payer Co");
        var payeeId = await CreateCompanyEntityAsync("Payee Co");

        // Plain employee cannot view collection channels
        var (plainProvider, plainClient) = CreateSdkClient(plainKey);
        await using (plainProvider)
        {
            var ex = await Assert.ThrowsAsync<AiurUnexpectedServerResponseException>(
                () => plainClient.ListCollectionChannelsAsync());
            Assert.AreEqual(Code.Unauthorized, ex.Response.Code);
        }

        var adminEnv = CreateEnv(adminKey);
        var createRes = await RunCliAsync(adminEnv,
            "collection", "create",
            "--payer-id", payerId.ToString(CultureInfo.InvariantCulture),
            "--payee-id", payeeId.ToString(CultureInfo.InvariantCulture),
            "--amount", "1234.56",
            "--currency", "USD",
            "--payment-method", "Wire Transfer",
            "--start-billing-date", "2026-01-01",
            "--first-payment-date", "2026-01-15",
            "--json");
        Assert.AreEqual(0, createRes.ExitCode, createRes.StdErr);
        var created = JObject.Parse(createRes.StdOut);
        var channelId = created["channel"]!["id"]!.Value<int>();
        Assert.AreEqual(1234.56m, created["channel"]!["referenceAmount"]!.Value<decimal>());
        Assert.AreEqual("Active", created["channel"]!["status"]!.Value<string>());

        // Upload vault receipt file and create first record on non-recurring channel
        var receiptPath = Path.Combine(_tempDir, "receipt.pdf");
        await File.WriteAllBytesAsync(receiptPath, "%PDF-1.4\nreceipt"u8.ToArray());

        var rec1Res = await RunCliAsync(adminEnv,
            "collection", "record-create",
            "--channel-id", channelId.ToString(CultureInfo.InvariantCulture),
            "--expected", "1234.56",
            "--actual", "1234.56",
            "--due-date", "2026-01-15",
            "--paid-date", "2026-01-14",
            "--status", "Settled",
            "--transaction-id", "TX-9988",
            "--receipt-file", receiptPath,
            "--json");
        Assert.AreEqual(0, rec1Res.ExitCode, rec1Res.StdErr);
        var rec1 = JObject.Parse(rec1Res.StdOut)["record"]!;
        var recordId = rec1["id"]!.Value<int>();
        Assert.StartsWith("collection-record/", rec1["receiptPath"]!.Value<string>()!);

        // Non-recurring channel must reject a second record
        var (adminProvider, adminClient) = CreateSdkClient(adminKey);
        await using (adminProvider)
        {
            var dupEx = await Assert.ThrowsAsync<AiurUnexpectedServerResponseException>(() =>
                adminClient.CreateCollectionRecordAsync(channelId, new CreateCollectionRecordRequest
                {
                    ExpectedAmount = 100m,
                    ActualAmount = 0m,
                    DueDate = DateTime.UtcNow,
                    Status = "Pending"
                }));
            Assert.AreEqual(Code.InvalidInput, dupEx.Response.Code);
        }

        // Update record, terminate channel, delete record
        var updRec = await RunCliAsync(adminEnv,
            "collection", "record-update",
            "--id", recordId.ToString(CultureInfo.InvariantCulture),
            "--remark", "Reconciled",
            "--clear-receipt",
            "--json");
        Assert.AreEqual(0, updRec.ExitCode, updRec.StdErr);
        Assert.AreEqual("Reconciled", JObject.Parse(updRec.StdOut)["record"]!["remark"]!.Value<string>());

        var termRes = await RunCliAsync(adminEnv,
            "collection", "terminate",
            "--id", channelId.ToString(CultureInfo.InvariantCulture),
            "--json");
        Assert.AreEqual(0, termRes.ExitCode, termRes.StdErr);
        Assert.AreEqual("Terminated", JObject.Parse(termRes.StdOut)["channel"]!["status"]!.Value<string>());

        var delRec = await RunCliAsync(adminEnv,
            "collection", "record-delete",
            "--id", recordId.ToString(CultureInfo.InvariantCulture),
            "--json");
        Assert.AreEqual(0, delRec.ExitCode, delRec.StdErr);
    }

    [TestMethod]
    public async Task CustomersAndMarketChannelsEndToEnd()
    {
        var (adminId, _, adminKey, _) = await RegisterUserWithApiKeyAsync(
            "Commercial Admin",
            AppPermissionNames.CanManageCustomerRelationships,
            AppPermissionNames.CanManageMarketChannels);
        var (_, _, employeeKey, _) = await RegisterUserWithApiKeyAsync("Employee Reader");

        var companyId = await CreateCompanyEntityAsync("Contoso Corp");
        var adminEnv = CreateEnv(adminKey);
        var empEnv = CreateEnv(employeeKey);

        // Create customer via CLI
        var custCreate = await RunCliAsync(adminEnv,
            "customer", "create",
            "--name", "Alice Wong",
            "--company-id", companyId.ToString(CultureInfo.InvariantCulture),
            "--job-title", "CTO",
            "--email", "alice@contoso.example",
            "--phone", "+1-555-0100",
            "--json");
        Assert.AreEqual(0, custCreate.ExitCode, custCreate.StdErr);
        var custId = JObject.Parse(custCreate.StdOut)["customer"]!["id"]!.Value<int>();

        // Employee can read & search customers, but cannot delete
        var empList = await RunCliAsync(empEnv, "customer", "list", "--search", "Alice", "--json");
        Assert.AreEqual(0, empList.ExitCode, empList.StdErr);
        Assert.IsTrue(JObject.Parse(empList.StdOut)["customers"]!.Any(c => c["id"]!.Value<int>() == custId));

        var (empProvider, empClient) = CreateSdkClient(employeeKey);
        await using (empProvider)
        {
            var ex = await Assert.ThrowsAsync<AiurUnexpectedServerResponseException>(
                () => empClient.DeleteCustomerAsync(custId));
            Assert.AreEqual(Code.Unauthorized, ex.Response.Code);
        }

        // Update and delete customer
        var custUpd = await RunCliAsync(adminEnv,
            "customer", "update",
            "--id", custId.ToString(CultureInfo.InvariantCulture),
            "--job-title", "VP Engineering",
            "--json");
        Assert.AreEqual(0, custUpd.ExitCode, custUpd.StdErr);
        Assert.AreEqual("VP Engineering", JObject.Parse(custUpd.StdOut)["customer"]!["jobTitle"]!.Value<string>());

        var custDel = await RunCliAsync(adminEnv, "customer", "delete", "--id", custId.ToString(CultureInfo.InvariantCulture), "--json");
        Assert.AreEqual(0, custDel.ExitCode, custDel.StdErr);

        // Market channels CRUD
        var mcCreate = await RunCliAsync(adminEnv,
            "market", "create",
            "--name", "GitHub Sponsors",
            "--manager-id", adminId,
            "--audience", "Open-source developers",
            "--description", "Developer relations channel",
            "--json");
        Assert.AreEqual(0, mcCreate.ExitCode, mcCreate.StdErr);
        var mcId = JObject.Parse(mcCreate.StdOut)["marketChannel"]!["id"]!.Value<int>();

        var mcEmpGet = await RunCliAsync(empEnv, "market", "get", "--id", mcId.ToString(CultureInfo.InvariantCulture), "--json");
        Assert.AreEqual(0, mcEmpGet.ExitCode, mcEmpGet.StdErr);
        Assert.AreEqual("GitHub Sponsors", JObject.Parse(mcEmpGet.StdOut)["marketChannel"]!["name"]!.Value<string>());

        var mcDel = await RunCliAsync(adminEnv, "market", "delete", "--id", mcId.ToString(CultureInfo.InvariantCulture), "--json");
        Assert.AreEqual(0, mcDel.ExitCode, mcDel.StdErr);
    }

    [TestMethod]
    public async Task BlueprintsAndRequirementsEndToEnd()
    {
        var (_, _, adminKey, _) = await RegisterUserWithApiKeyAsync(
            "Collab Admin",
            AppPermissionNames.CanManageBlueprints,
            AppPermissionNames.CanApproveProjectRequirements);
        var (_, _, empKey, _) = await RegisterUserWithApiKeyAsync("Regular Engineer");

        var adminEnv = CreateEnv(adminKey);
        var empEnv = CreateEnv(empKey);

        // Blueprint folders: parent -> child, cycle rejection, non-empty delete guard
        var rootFolder = await RunCliAsync(adminEnv, "blueprint", "folder-create", "--name", "Architecture", "--json");
        Assert.AreEqual(0, rootFolder.ExitCode, rootFolder.StdErr);
        var rootFolderId = JObject.Parse(rootFolder.StdOut)["folder"]!["id"]!.Value<int>();

        var childFolder = await RunCliAsync(adminEnv,
            "blueprint", "folder-create",
            "--name", "Backend",
            "--parent-id", rootFolderId.ToString(CultureInfo.InvariantCulture),
            "--json");
        Assert.AreEqual(0, childFolder.ExitCode, childFolder.StdErr);
        var childFolderId = JObject.Parse(childFolder.StdOut)["folder"]!["id"]!.Value<int>();

        var (adminProvider, adminClient) = CreateSdkClient(adminKey);
        await using (adminProvider)
        {
            // Moving parent into its own child must fail
            var cycleEx = await Assert.ThrowsAsync<AiurUnexpectedServerResponseException>(() =>
                adminClient.UpdateBlueprintFolderAsync(rootFolderId, new SaveBlueprintFolderRequest
                {
                    Name = "Architecture",
                    ParentFolderId = childFolderId
                }));
            Assert.AreEqual(Code.InvalidInput, cycleEx.Response.Code);

            // Non-empty folder delete must conflict
            var nonEmptyEx = await Assert.ThrowsAsync<AiurUnexpectedServerResponseException>(() =>
                adminClient.DeleteBlueprintFolderAsync(rootFolderId));
            Assert.AreEqual(Code.Conflict, nonEmptyEx.Response.Code);
        }

        // Blueprint CRUD
        var bpCreate = await RunCliAsync(adminEnv,
            "blueprint", "create",
            "--title", "API Gateway Spec",
            "--content", "# Gateway\nZero trust design",
            "--folder-id", childFolderId.ToString(CultureInfo.InvariantCulture),
            "--json");
        Assert.AreEqual(0, bpCreate.ExitCode, bpCreate.StdErr);
        var bpId = JObject.Parse(bpCreate.StdOut)["blueprint"]!["id"]!.Value<int>();

        var empBpRead = await RunCliAsync(empEnv, "blueprint", "get", "--id", bpId.ToString(CultureInfo.InvariantCulture), "--json");
        Assert.AreEqual(0, empBpRead.ExitCode, empBpRead.StdErr);
        Assert.AreEqual("API Gateway Spec", JObject.Parse(empBpRead.StdOut)["blueprint"]!["title"]!.Value<string>());

        Assert.AreEqual(0, (await RunCliAsync(adminEnv, "blueprint", "delete", "--id", bpId.ToString(CultureInfo.InvariantCulture), "--json")).ExitCode);
        Assert.AreEqual(0, (await RunCliAsync(adminEnv, "blueprint", "folder-delete", "--id", childFolderId.ToString(CultureInfo.InvariantCulture), "--json")).ExitCode);
        Assert.AreEqual(0, (await RunCliAsync(adminEnv, "blueprint", "folder-delete", "--id", rootFolderId.ToString(CultureInfo.InvariantCulture), "--json")).ExitCode);

        // Requirements workflow: submit -> request-changes -> resubmit -> approve -> lock edit -> comment & reply
        var reqCreate = await RunCliAsync(empEnv,
            "requirement", "create",
            "--title", "CLI Phase 5",
            "--content", "Ship all remaining domains",
            "--json");
        Assert.AreEqual(0, reqCreate.ExitCode, reqCreate.StdErr);
        var reqId = JObject.Parse(reqCreate.StdOut)["requirement"]!["id"]!.Value<int>();
        Assert.AreEqual("PendingApproval", JObject.Parse(reqCreate.StdOut)["requirement"]!["status"]!.Value<string>());

        var reqChanges = await RunCliAsync(adminEnv, "requirement", "request-changes", "--id", reqId.ToString(CultureInfo.InvariantCulture), "--json");
        Assert.AreEqual(0, reqChanges.ExitCode, reqChanges.StdErr);
        Assert.AreEqual("RequestChanges", JObject.Parse(reqChanges.StdOut)["requirement"]!["status"]!.Value<string>());

        // Employee edits -> resets back to PendingApproval
        var reqEdit = await RunCliAsync(empEnv,
            "requirement", "update",
            "--id", reqId.ToString(CultureInfo.InvariantCulture),
            "--content", "Ship all 14 remaining domains with tests",
            "--json");
        Assert.AreEqual(0, reqEdit.ExitCode, reqEdit.StdErr);
        Assert.AreEqual("PendingApproval", JObject.Parse(reqEdit.StdOut)["requirement"]!["status"]!.Value<string>());

        // Admin approves
        var reqApprove = await RunCliAsync(adminEnv, "requirement", "approve", "--id", reqId.ToString(CultureInfo.InvariantCulture), "--json");
        Assert.AreEqual(0, reqApprove.ExitCode, reqApprove.StdErr);
        Assert.AreEqual("Approved", JObject.Parse(reqApprove.StdOut)["requirement"]!["status"]!.Value<string>());

        // Non-approver cannot edit approved requirement
        var (empProvider, empClient) = CreateSdkClient(empKey);
        await using (empProvider)
        {
            var editApprovedEx = await Assert.ThrowsAsync<AiurUnexpectedServerResponseException>(() =>
                empClient.UpdateRequirementAsync(reqId, new SaveRequirementRequest
                {
                    Title = "Tampered",
                    Content = "Should fail"
                }));
            Assert.AreEqual(Code.InvalidInput, editApprovedEx.Response.Code);
        }

        // Comment + threaded reply
        var c1 = await RunCliAsync(empEnv, "requirement", "comment", "--id", reqId.ToString(CultureInfo.InvariantCulture), "--content", "Ready for rollout", "--json");
        Assert.AreEqual(0, c1.ExitCode, c1.StdErr);
        var c1Id = JObject.Parse(c1.StdOut)["comment"]!["id"]!.Value<int>();

        var c2 = await RunCliAsync(adminEnv,
            "requirement", "comment",
            "--id", reqId.ToString(CultureInfo.InvariantCulture),
            "--content", "Looks great!",
            "--reply-to", c1Id.ToString(CultureInfo.InvariantCulture),
            "--json");
        Assert.AreEqual(0, c2.ExitCode, c2.StdErr);

        var reqDetail = await RunCliAsync(empEnv, "requirement", "get", "--id", reqId.ToString(CultureInfo.InvariantCulture), "--json");
        Assert.AreEqual(0, reqDetail.ExitCode, reqDetail.StdErr);
        var comments = JObject.Parse(reqDetail.StdOut)["requirement"]!["comments"]!;
        Assert.AreEqual(1, comments.Count());
        Assert.AreEqual(1, comments[0]!["replies"]!.Count());
    }

    [TestMethod]
    public async Task QualificationsWatermarkIssuanceAndLeakDetectionEndToEnd()
    {
        var (_, _, adminKey, _) = await RegisterUserWithApiKeyAsync(
            "Qualification Admin",
            AppPermissionNames.CanManageQualifications);
        var (empId, _, empKey, _) = await RegisterUserWithApiKeyAsync("Qualification Employee");

        using (var scope = Server!.Services.CreateScope())
        {
            var userManager = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
            var emp = (await userManager.FindByIdAsync(empId))!;
            emp.LegalName = "Zhang San";
            await userManager.UpdateAsync(emp);
        }

        var companyId = await CreateCompanyEntityAsync("Aiursoft Legal Entity");
        var origFile = Path.Combine(_tempDir, "license-orig.png");
        await File.WriteAllBytesAsync(origFile, CreateSyntheticPng());

        var adminEnv = CreateEnv(adminKey);
        var empEnv = CreateEnv(empKey);

        // Admin registers original qualification
        var qCreate = await RunCliAsync(adminEnv,
            "qualification", "create",
            "--company-id", companyId.ToString(CultureInfo.InvariantCulture),
            "--name", "Business License",
            "--version", "2026-v1",
            "--file", origFile,
            "--json");
        Assert.AreEqual(0, qCreate.ExitCode, qCreate.StdErr);
        var qualId = JObject.Parse(qCreate.StdOut)["qualification"]!["id"]!.Value<int>();

        // Retire hides from employee; re-enable restores
        Assert.AreEqual(0, (await RunCliAsync(adminEnv, "qualification", "retire", "--id", qualId.ToString(CultureInfo.InvariantCulture), "--json")).ExitCode);
        var empListRetired = await RunCliAsync(empEnv, "qualification", "list", "--json");
        Assert.AreEqual(0, empListRetired.ExitCode, empListRetired.StdErr);
        Assert.IsFalse(JObject.Parse(empListRetired.StdOut)["qualifications"]!.Any(q => q["id"]!.Value<int>() == qualId));

        Assert.AreEqual(0, (await RunCliAsync(adminEnv, "qualification", "enable", "--id", qualId.ToString(CultureInfo.InvariantCulture), "--json")).ExitCode);

        // Employee applies for watermarked copy
        var applyRes = await RunCliAsync(empEnv,
            "qualification", "apply",
            "--id", qualId.ToString(CultureInfo.InvariantCulture),
            "--purpose", "Cloud vendor onboarding",
            "--recipient", "Acme Cloud Inc.",
            "--language", "en-US",
            "--json");
        Assert.AreEqual(0, applyRes.ExitCode, applyRes.StdErr);
        var recordJson = JObject.Parse(applyRes.StdOut)["record"]!;
        var recordId = Guid.Parse(recordJson["id"]!.Value<string>()!);
        Assert.AreEqual("Zhang San", recordJson["applicantName"]!.Value<string>());

        // Issue signed download URL and download the ZIP
        var linkRes = await RunCliAsync(empEnv, "qualification", "download-link", "--id", recordId.ToString(), "--json");
        Assert.AreEqual(0, linkRes.ExitCode, linkRes.StdErr);
        var downloadUrl = JObject.Parse(linkRes.StdOut)["downloadUrl"]!.Value<string>()!;
        Assert.Contains(".zip?token=", downloadUrl);

        var zipBytes = await Http.GetByteArrayAsync(downloadUrl);
        byte[] watermarkedPng;
        using (var zip = new ZipArchive(new MemoryStream(zipBytes), ZipArchiveMode.Read))
        {
            Assert.AreEqual(1, zip.Entries.Count);
            using var entryStream = zip.Entries[0].Open();
            using var ms = new MemoryStream();
            await entryStream.CopyToAsync(ms);
            watermarkedPng = ms.ToArray();
        }

        // Admin detects invisible watermark trace ID from the extracted PNG
        var leakedFile = Path.Combine(_tempDir, "leaked.png");
        await File.WriteAllBytesAsync(leakedFile, watermarkedPng);

        var detectRes = await RunCliAsync(adminEnv, "qualification", "detect", "--file", leakedFile, "--json");
        Assert.AreEqual(0, detectRes.ExitCode, detectRes.StdErr);
        var detectJson = JObject.Parse(detectRes.StdOut);
        Assert.IsTrue(detectJson["detected"]!.Value<bool>());
        Assert.AreEqual(recordId.ToString(), detectJson["traceId"]!.Value<string>());
        Assert.AreEqual("Acme Cloud Inc.", detectJson["matchedRecord"]!["recipient"]!.Value<string>());

        // Admin record detail includes link issue audit
        var adminRec = await RunCliAsync(adminEnv, "qualification", "record-get", "--id", recordId.ToString(), "--json");
        Assert.AreEqual(0, adminRec.ExitCode, adminRec.StdErr);
        Assert.AreEqual(1, JObject.Parse(adminRec.StdOut)["linkIssues"]!.Count());

        // Employee can apply with any supported certificate culture and unsupported languages are rejected
        var (empProvider, empClient) = CreateSdkClient(empKey);
        await using (empProvider)
        {
            var frRecord = await empClient.ApplyQualificationAsync(new ApplyQualificationRequest
            {
                QualificationId = qualId,
                Purpose = "European vendor onboarding",
                Recipient = "Acme Europe SAS",
                WatermarkLanguage = "fr-FR"
            });
            Assert.AreEqual(Code.JobDone, frRecord.Code);
            Assert.IsNotNull(frRecord.Record);

            var badLangEx = await Assert.ThrowsAsync<AiurUnexpectedServerResponseException>(
                () => empClient.ApplyQualificationAsync(new ApplyQualificationRequest
                {
                    QualificationId = qualId,
                    Purpose = "Invalid language test",
                    Recipient = "Acme Cloud Inc.",
                    WatermarkLanguage = "klingon-unsupported"
                }));
            Assert.AreEqual(Code.InvalidInput, badLangEx.Response.Code);

            // Employee cannot list all records or run leak detection
            var allEx = await Assert.ThrowsAsync<AiurUnexpectedServerResponseException>(
                () => empClient.ListQualificationRecordsAsync(all: true));
            Assert.AreEqual(Code.Unauthorized, allEx.Response.Code);
        }
    }

    [TestMethod]
    public async Task OnboardingCertificatesAndHolidayAdjustmentsEndToEnd()
    {
        var (_, _, adminKey, _) = await RegisterUserWithApiKeyAsync(
            "HR Ops Admin",
            AppPermissionNames.CanManageOnboarding,
            AppPermissionNames.CanReadUsers,
            AppPermissionNames.CanPrintCertificates,
            AppPermissionNames.CanManageGlobalSettings);
        var (empId, _, empKey, _) = await RegisterUserWithApiKeyAsync(
            "Employee Cert Self",
            AppPermissionNames.CanPrintSelfCertificates);

        var adminEnv = CreateEnv(adminKey);
        var empEnv = CreateEnv(empKey);

        // ---- Onboarding ----
        var taskCreate = await RunCliAsync(adminEnv,
            "onboarding", "create",
            "--order", "1",
            "--duration", "60",
            "--title", "Read Security Handbook",
            "--description", "Review company security rules",
            "--start-link", "https://docs.aiursoft.com/security",
            "--json");
        Assert.AreEqual(0, taskCreate.ExitCode, taskCreate.StdErr);
        var taskId = JObject.Parse(taskCreate.StdOut)["task"]!["id"]!.Value<int>();

        Assert.AreEqual(0, (await RunCliAsync(empEnv, "onboarding", "start", "--id", taskId.ToString(CultureInfo.InvariantCulture), "--json")).ExitCode);

        // Immediate complete must fail 30s cooldown
        var (empProvider, empClient) = CreateSdkClient(empKey);
        await using (empProvider)
        {
            var coolEx = await Assert.ThrowsAsync<AiurUnexpectedServerResponseException>(
                () => empClient.CompleteOnboardingTaskAsync(taskId));
            Assert.AreEqual(Code.InvalidInput, coolEx.Response.Code);
        }

        // Backdate StartTime > 30s in DB and complete via CLI
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var log = await db.OnboardingTaskLogs.FirstAsync(l => l.UserId == empId && l.TaskId == taskId);
            log.StartTime = DateTime.UtcNow.AddSeconds(-45);
            await db.SaveChangesAsync();
        }

        var completeRes = await RunCliAsync(empEnv, "onboarding", "complete", "--id", taskId.ToString(CultureInfo.InvariantCulture), "--json");
        Assert.AreEqual(0, completeRes.ExitCode, completeRes.StdErr);

        var adminList = await RunCliAsync(adminEnv, "onboarding", "list", "--json");
        Assert.AreEqual(0, adminList.ExitCode, adminList.StdErr);
        var adminListJson = JObject.Parse(adminList.StdOut);
        Assert.IsTrue(adminListJson["includesEmployeeProgress"]!.Value<bool>());
        Assert.IsTrue(adminListJson["employeeProgresses"]!.Any(p => p["userId"]!.Value<string>() == empId && p["completedTasksCount"]!.Value<int>() >= 1));

        Assert.AreEqual(0, (await RunCliAsync(adminEnv, "onboarding", "delete", "--id", taskId.ToString(CultureInfo.InvariantCulture), "--json")).ExitCode);

        // ---- Certificates ----
        var culturesRes = await RunCliAsync(empEnv, "certificate", "cultures", "--json");
        Assert.AreEqual(0, culturesRes.ExitCode, culturesRes.StdErr);
        Assert.AreEqual(CertificateLocalizationService.SupportedCultures.Count, JObject.Parse(culturesRes.StdOut)["cultures"]!.Count());

        var selfCert = await RunCliAsync(empEnv, "certificate", "generate", "--type", "Employment", "--lang", "ar-SA", "--json");
        Assert.AreEqual(0, selfCert.ExitCode, selfCert.StdErr);
        var selfCertJson = JObject.Parse(selfCert.StdOut);
        Assert.AreEqual("ar-SA", selfCertJson["normalizedLanguage"]!.Value<string>());
        Assert.AreEqual("rtl", selfCertJson["direction"]!.Value<string>());

        // Admin prints Income certificate for employee
        var adminCert = await RunCliAsync(adminEnv, "certificate", "generate", "--type", "Income", "--lang", "en-US", "--user-id", empId, "--json");
        Assert.AreEqual(0, adminCert.ExitCode, adminCert.StdErr);
        Assert.AreEqual(empId, JObject.Parse(adminCert.StdOut)["targetUserId"]!.Value<string>());

        // ---- Holiday Adjustments ----
        var toggleDate = "2026-10-10";
        var toggle1 = await RunCliAsync(adminEnv, "holiday", "toggle", "--date", toggleDate, "--json");
        Assert.AreEqual(0, toggle1.ExitCode, toggle1.StdErr);
        Assert.IsTrue(JObject.Parse(toggle1.StdOut)["isAdjusted"]!.Value<bool>());

        var toggle2 = await RunCliAsync(adminEnv, "holiday", "toggle", "--date", toggleDate, "--json");
        Assert.AreEqual(0, toggle2.ExitCode, toggle2.StdErr);
        Assert.IsFalse(JObject.Parse(toggle2.StdOut)["isAdjusted"]!.Value<bool>());

        var holCreate = await RunCliAsync(adminEnv, "holiday", "create", "--date", "2026-10-11", "--type", "WorkDay", "--reason", "Compensatory", "--json");
        Assert.AreEqual(0, holCreate.ExitCode, holCreate.StdErr);
        var holId = JObject.Parse(holCreate.StdOut)["adjustment"]!["id"]!.Value<int>();

        // Duplicate date must conflict
        var (adminProvider, adminClient) = CreateSdkClient(adminKey);
        await using (adminProvider)
        {
            var dupHolEx = await Assert.ThrowsAsync<AiurUnexpectedServerResponseException>(() =>
                adminClient.CreateHolidayAdjustmentAsync(new SaveHolidayAdjustmentRequest
                {
                    Date = new DateTime(2026, 10, 11, 0, 0, 0, DateTimeKind.Utc),
                    Type = "RestDay",
                    Reason = "Duplicate"
                }));
            Assert.AreEqual(Code.Conflict, dupHolEx.Response.Code);
        }

        var calRes = await RunCliAsync(adminEnv, "holiday", "calendar", "--start", "2026-10-01", "--end", "2026-10-31", "--json");
        Assert.AreEqual(0, calRes.ExitCode, calRes.StdErr);
        Assert.IsTrue(JObject.Parse(calRes.StdOut)["adjustments"]!.Any(a => a["id"]!.Value<int>() == holId));

        Assert.AreEqual(0, (await RunCliAsync(adminEnv, "holiday", "delete", "--id", holId.ToString(CultureInfo.InvariantCulture), "--json")).ExitCode);
    }

    [TestMethod]
    public async Task AudiosTranscriptMinutesAndSharingEndToEnd()
    {
        var (_, _, ownerKey, _) = await RegisterUserWithApiKeyAsync("Audio Manager", AppPermissionNames.CanManageAudio);
        var (readerId, _, readerKey, _) = await RegisterUserWithApiKeyAsync("Audio Reader");
        var (_, _, editorKey, editorRoleId) = await RegisterUserWithApiKeyAsync("Audio Editor", AppPermissionNames.CanPrintSelfCertificates);

        var audioFile = Path.Combine(_tempDir, "standup.mp3");
        await File.WriteAllBytesAsync(audioFile, [0x49, 0x44, 0x33, 0x03, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x64, 0x75, 0x6d, 0x6d, 0x79]);

        var ownerEnv = CreateEnv(ownerKey);
        var readerEnv = CreateEnv(readerKey);
        var editorEnv = CreateEnv(editorKey);

        var created = await RunCliAsync(ownerEnv, "audio", "create", "--name", "Weekly Sync", "--file", audioFile, "--json");
        Assert.AreEqual(0, created.ExitCode, created.StdErr);
        var audioId = JObject.Parse(created.StdOut)["audio"]!["id"]!.Value<int>();

        // Wait for the background AudioMediaService job to finish probing the dummy file so we never race on MediaProcessingToken
        for (var attempt = 0; attempt < 100; attempt++)
        {
            using var waitScope = Server!.Services.CreateScope();
            var waitDb = waitScope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var current = await waitDb.Audios.AsNoTracking().SingleAsync(a => a.Id == audioId);
            if (current.MediaStatus is AudioMediaStatus.Ready or AudioMediaStatus.Failed)
            {
                break;
            }
            await Task.Delay(50);
        }

        // Seed ASR transcript in DB so we can test transcript & meeting minutes editing
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var audio = (await db.Audios.FindAsync(audioId))!;
            audio.MediaStatus = AudioMediaStatus.Ready;
            db.AudioAsrResults.Add(new AudioAsrResult
            {
                AudioId = audioId,
                PlainText = "Initial transcript text.",
                TranscriptRevision = 1,
                MeetingMinutesMarkdown = "# Initial Minutes",
                MeetingMinutesTranscriptRevision = 1,
                CreateTime = DateTime.UtcNow
            });
            await db.SaveChangesAsync();
        }

        // Share ReadOnly with reader user, Editable with editor role
        var share1 = await RunCliAsync(ownerEnv, "audio", "share-add", "--id", audioId.ToString(CultureInfo.InvariantCulture), "--user-id", readerId, "--permission", "ReadOnly", "--json");
        Assert.AreEqual(0, share1.ExitCode, share1.StdErr);
        var share1Id = JObject.Parse(share1.StdOut)["share"]!["id"]!.Value<int>();

        var share2 = await RunCliAsync(ownerEnv, "audio", "share-add", "--id", audioId.ToString(CultureInfo.InvariantCulture), "--role-id", editorRoleId!, "--permission", "Editable", "--json");
        Assert.AreEqual(0, share2.ExitCode, share2.StdErr);

        // Reader can read, cannot edit transcript
        var readerGet = await RunCliAsync(readerEnv, "audio", "get", "--id", audioId.ToString(CultureInfo.InvariantCulture), "--json");
        Assert.AreEqual(0, readerGet.ExitCode, readerGet.StdErr);
        Assert.AreEqual("ReadOnly", JObject.Parse(readerGet.StdOut)["audio"]!["permission"]!.Value<string>());

        var (readerProvider, readerClient) = CreateSdkClient(readerKey);
        await using (readerProvider)
        {
            var ex = await Assert.ThrowsAsync<AiurUnexpectedServerResponseException>(() =>
                readerClient.UpdateAudioTranscriptAsync(audioId, new UpdateAudioTranscriptRequest { PlainText = "Forbidden edit" }));
            Assert.AreEqual(Code.Unauthorized, ex.Response.Code);
        }

        // Editor via role share edits transcript (marks minutes outdated), then updates minutes
        var editTx = await RunCliAsync(editorEnv,
            "audio", "edit-transcript",
            "--id", audioId.ToString(CultureInfo.InvariantCulture),
            "--text", "Corrected transcript text.",
            "--expected-revision", "1",
            "--json");
        Assert.AreEqual(0, editTx.ExitCode, editTx.StdErr);
        var editTxJson = JObject.Parse(editTx.StdOut)["audio"]!;
        Assert.AreEqual(2, editTxJson["transcriptRevision"]!.Value<int>());
        Assert.IsTrue(editTxJson["meetingMinutesOutdated"]!.Value<bool>());

        var editMin = await RunCliAsync(editorEnv,
            "audio", "edit-minutes",
            "--id", audioId.ToString(CultureInfo.InvariantCulture),
            "--markdown", "# Final Sync Minutes",
            "--expected-revision", "2",
            "--json");
        Assert.AreEqual(0, editMin.ExitCode, editMin.StdErr);
        Assert.IsFalse(JObject.Parse(editMin.StdOut)["audio"]!["meetingMinutesOutdated"]!.Value<bool>());

        // Remove share & delete audio
        Assert.AreEqual(0, (await RunCliAsync(ownerEnv, "audio", "share-remove", "--id", audioId.ToString(CultureInfo.InvariantCulture), "--share-id", share1Id.ToString(CultureInfo.InvariantCulture), "--json")).ExitCode);
        Assert.AreEqual(0, (await RunCliAsync(ownerEnv, "audio", "delete", "--id", audioId.ToString(CultureInfo.InvariantCulture), "--json")).ExitCode);
    }

    [TestMethod]
    public async Task AiAssistantGlobalSettingsJobsAndSystemEndToEnd()
    {
        var (_, _, opsKey, _) = await RegisterUserWithApiKeyAsync(
            "Ops Super Admin",
            AppPermissionNames.CanChatWithAi,
            AppPermissionNames.CanManageGlobalSettings,
            AppPermissionNames.CanViewBackgroundJobs,
            AppPermissionNames.CanViewSystemContext);
        var (_, _, otherAiKey, _) = await RegisterUserWithApiKeyAsync(
            "Other AI User",
            AppPermissionNames.CanChatWithAi);

        var opsEnv = CreateEnv(opsKey);

        // Point agent endpoint to an invalid value so background tasks finish immediately without external network calls.
        string originalAgentEndpoint;
        using (var scope = Server!.Services.CreateScope())
        {
            var settingsService = scope.ServiceProvider.GetRequiredService<GlobalSettingsService>();
            originalAgentEndpoint = await settingsService.GetSettingValueAsync(SettingsMap.OpenAiAgentInstance);
            await settingsService.UpdateSettingAsync(SettingsMap.OpenAiAgentInstance, "not-a-valid-url");
        }

        try
        {

        // ---- AI Assistant (task creation, owner isolation, rate limit) ----
        var ask1 = await RunCliAsync(opsEnv, "ai", "ask", "--question", "What is our leave policy?", "--language", "English", "--json");
        Assert.AreEqual(0, ask1.ExitCode, ask1.StdErr);
        var taskId = JObject.Parse(ask1.StdOut)["taskId"]!.Value<string>()!;

        var status1 = await RunCliAsync(opsEnv, "ai", "status", "--task-id", taskId, "--json");
        Assert.AreEqual(0, status1.ExitCode, status1.StdErr);
        Assert.AreEqual(taskId, JObject.Parse(status1.StdOut)["taskId"]!.Value<string>());

        // Another user must NOT see ops user's AI task
        var (otherProvider, otherClient) = CreateSdkClient(otherAiKey);
        await using (otherProvider)
        {
            var notFoundEx = await Assert.ThrowsAsync<AiurUnexpectedServerResponseException>(
                () => otherClient.GetAiTaskStatusAsync(taskId));
            Assert.AreEqual(Code.NotFound, notFoundEx.Response.Code);
        }

        // Exhaust remaining 19 requests in the 15-minute per-user bucket; 21st must hit TooManyRequests
        var (opsProvider, opsClient) = CreateSdkClient(opsKey);
        await using (opsProvider)
        {
            // Wait for task 1 to finish and release the per-user concurrency slot.
            for (var wait = 0; wait < 40; wait++)
            {
                var st = await opsClient.GetAiTaskStatusAsync(taskId);
                if (!string.Equals(st.Status, "Processing", StringComparison.OrdinalIgnoreCase)) break;
                await Task.Delay(50);
            }

            for (var i = 0; i < 19; i++)
            {
                var queued = await opsClient.AskAiAsync(new AskAiRequest { Question = $"Ping {i}", History = [new AiChatMessageDto { Role = "user", Content = "Prior message" }] });
                Assert.AreEqual(Code.JobDone, queued.Code);
                for (var wait = 0; wait < 40; wait++)
                {
                    var st = await opsClient.GetAiTaskStatusAsync(queued.TaskId);
                    if (!string.Equals(st.Status, "Processing", StringComparison.OrdinalIgnoreCase)) break;
                    await Task.Delay(50);
                }
            }

            var rateEx = await Assert.ThrowsAsync<AiurUnexpectedServerResponseException>(
                () => opsClient.AskAiAsync(new AskAiRequest { Question = "21st request" }));
            Assert.AreEqual(Code.TooManyRequests, rateEx.Response.Code);

            // ---- Global Settings ----
            var settingsList = await RunCliAsync(opsEnv, "setting", "list", "--json");
            Assert.AreEqual(0, settingsList.ExitCode, settingsList.StdErr);
            var settingsArr = JObject.Parse(settingsList.StdOut)["settings"]!;
            Assert.IsFalse(settingsArr.Any(s => string.Equals(s["key"]!.Value<string>(), SettingsMap.ServiceAuditScope, StringComparison.OrdinalIgnoreCase)));

            // ServiceAudit_Scope is blocked directly
            var scopeEx = await Assert.ThrowsAsync<AiurUnexpectedServerResponseException>(
                () => opsClient.GetGlobalSettingAsync(SettingsMap.ServiceAuditScope));
            Assert.AreEqual(Code.Unauthorized, scopeEx.Response.Code);

            // Update non-secret setting and read back
            var setProject = await RunCliAsync(opsEnv, "setting", "set", "--key", SettingsMap.ProjectName, "--value", "Aiursoft Phase 5 HQ", "--json");
            Assert.AreEqual(0, setProject.ExitCode, setProject.StdErr);
            Assert.AreEqual("Aiursoft Phase 5 HQ", JObject.Parse(setProject.StdOut)["setting"]!["value"]!.Value<string>());

            // Update secret setting and verify plaintext is NEVER returned
            var setSecret = await RunCliAsync(opsEnv, "setting", "set", "--key", SettingsMap.CloudflareApiToken, "--value", "cf-super-secret-token-value", "--json");
            Assert.AreEqual(0, setSecret.ExitCode, setSecret.StdErr);
            var secretDto = JObject.Parse(setSecret.StdOut)["setting"]!;
            Assert.IsTrue(secretDto["isSecret"]!.Value<bool>());
            Assert.IsTrue(secretDto["isConfigured"]!.Value<bool>());
            Assert.AreEqual(string.Empty, secretDto["value"]!.Value<string>());
            Assert.DoesNotContain("cf-super-secret-token-value", setSecret.StdOut);

            // ---- Background Jobs ----
            var jobsRes = await RunCliAsync(opsEnv, "job", "list", "--json");
            Assert.AreEqual(0, jobsRes.ExitCode, jobsRes.StdErr);
            var registeredJobs = JObject.Parse(jobsRes.StdOut)["registeredJobs"]!;
            Assert.IsTrue(registeredJobs.Any());
            var firstJobName = registeredJobs[0]!["jobTypeName"]!.Value<string>()!;

            var triggerRes = await RunCliAsync(opsEnv, "job", "trigger", "--job", firstJobName, "--json");
            Assert.AreEqual(0, triggerRes.ExitCode, triggerRes.StdErr);

            var unknownJobEx = await Assert.ThrowsAsync<AiurUnexpectedServerResponseException>(
                () => opsClient.TriggerBackgroundJobAsync("NonExistentJobType"));
            Assert.AreEqual(Code.NotFound, unknownJobEx.Response.Code);

            var cancelRes = await RunCliAsync(opsEnv, "job", "cancel", "--id", Guid.NewGuid().ToString(), "--json");
            Assert.AreEqual(0, cancelRes.ExitCode, cancelRes.StdErr);

            // ---- System Info & Shutdown Guard ----
            var sysInfo = await RunCliAsync(opsEnv, "system", "info", "--json");
            Assert.AreEqual(0, sysInfo.ExitCode, sysInfo.StdErr);
            var sysJson = JObject.Parse(sysInfo.StdOut);
            var tableCounts = (JObject)sysJson["tableCounts"]!;
            var usersCount = (tableCounts["users"] ?? tableCounts["Users"])!.Value<long>();
            Assert.IsTrue(usersCount >= 1);
            Assert.IsFalse(string.IsNullOrWhiteSpace(sysJson["runtime"]!["dotNetVersion"]!.Value<string>()));

            // CLI refuses shutdown without --confirm
            var noConfirm = await RunCliAsync(opsEnv, "system", "shutdown");
            Assert.AreNotEqual(0, noConfirm.ExitCode);

            // Server refuses shutdown without CanRebootThisApp (without actually stopping the test server)
            var rebootDenied = await Assert.ThrowsAsync<AiurUnexpectedServerResponseException>(
                () => opsClient.ShutdownSystemAsync());
            Assert.AreEqual(Code.Unauthorized, rebootDenied.Response.Code);
        }
        }
        finally
        {
            using var restoreScope = Server!.Services.CreateScope();
            var restoreSettings = restoreScope.ServiceProvider.GetRequiredService<GlobalSettingsService>();
            await restoreSettings.UpdateSettingAsync(SettingsMap.OpenAiAgentInstance, originalAgentEndpoint);
        }
    }

    private sealed class StaticTokenProvider(string token) : IEmployeeCenterAccessTokenProvider
    {
        public ValueTask<string?> GetAccessTokenAsync(CancellationToken cancellationToken = default) =>
            ValueTask.FromResult<string?>(token);
    }
}
