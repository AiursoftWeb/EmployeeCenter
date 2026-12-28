using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Aiursoft.AiurProtocol.Exceptions;
using Aiursoft.AiurProtocol.Models;
using Aiursoft.EmployeeCenter.Authorization;
using Aiursoft.EmployeeCenter.Controllers.Api;
using Aiursoft.EmployeeCenter.Client;
using Aiursoft.EmployeeCenter.SDK;
using Aiursoft.EmployeeCenter.SDK.Models;
using AngleSharp.Html.Parser;
using Newtonsoft.Json.Linq;

namespace Aiursoft.EmployeeCenter.Tests.IntegrationTests;

[TestClass]
public class Phase2FinanceApiAndCliTests : TestBase
{
    private string _tempDir = null!;

    [TestInitialize]
    public void CreateTempWorkspace()
    {
        _tempDir = Directory.CreateTempSubdirectory("EmplPhase2Tests-").FullName;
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
            var roleName = $"Phase2Role-{Guid.NewGuid():N}";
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

    [TestMethod]
    public async Task CompanyEntitiesLifecyclePermissionsFkProtectionLogsAndInvoiceDraft()
    {
        await LoginAsAdmin();
        var adminKey = await CreateCurrentUserApiKeyAsync("Admin Company Key");
        var (_, _, employeeKey) = await RegisterUserWithApiKeyAsync("Employee View Key");

        var adminEnv = CreateEnv(adminKey);
        var empEnv = CreateEnv(employeeKey);
        using var adminSdk = CreateSdkClient(adminKey).Provider;
        var adminClient = adminSdk.GetRequiredService<EmployeeCenterApiClient>();
        using var empSdk = CreateSdkClient(employeeKey).Provider;
        var empClient = empSdk.GetRequiredService<EmployeeCenterApiClient>();

        // 1. Admin creates primary entity via CLI (--json).
        var createRes = await EmplCommandApp.Create(adminEnv).TestRunAsync([
            "company", "create",
            "--name", "Aiursoft Test Holdings",
            "--english-name", "Aiursoft Test Holdings Ltd.",
            "--code", "USCC-TEST-001",
            "--currency", "USD",
            "--legal-rep", "Anduin Xue",
            "--legal-rep-legal-name", "Xue Anduin Legal",
            "--ci-number", "CI-998877",
            "--registered-capital", "1,000,000 USD",
            "--bank-name", "HSBC HK",
            "--bank-account", "808-123456-838",
            "--swift-code", "HSBCHKHHHKH",
            "--create-ledger",
            "--json"
        ]);
        Assert.AreEqual(0, createRes.ProgramReturn, createRes.StdErr);
        var createdJson = JObject.Parse(createRes.StdOut);
        var entityId = createdJson["entity"]!.Value<int>("id");
        Assert.IsTrue(entityId > 0);
        Assert.AreEqual("USD", createdJson["entity"]!.Value<string>("baseCurrency"));
        Assert.IsTrue(createdJson["entity"]!.Value<bool>("createLedger"));

        // 2. Regular employee can list and view public fields, while admin-only fields are masked.
        var empList = await empClient.ListCompanyEntitiesAsync();
        var listedForEmp = empList.Entities.Single(e => e.Id == entityId);
        Assert.AreEqual("Aiursoft Test Holdings", listedForEmp.CompanyName);
        Assert.AreEqual("USCC-TEST-001", listedForEmp.EntityCode);
        Assert.AreEqual("Anduin Xue", listedForEmp.LegalRepresentative);
        Assert.IsNull(listedForEmp.LegalRepresentativeLegalName);
        Assert.IsNull(listedForEmp.CINumber);
        Assert.IsNull(listedForEmp.RegisteredCapital);

        var empDetail = await empClient.GetCompanyEntityAsync(entityId);
        Assert.AreEqual("Aiursoft Test Holdings", empDetail.Entity.CompanyName);
        Assert.IsNull(empDetail.Entity.LegalRepresentativeLegalName);
        Assert.IsNull(empDetail.Entity.CINumber);
        Assert.IsNull(empDetail.ServersCount);

        // Regular employee cannot create, update, delete, view logs, or generate invoice drafts.
        await Assert.ThrowsAsync<AiurUnexpectedServerResponseException>(() => empClient.CreateCompanyEntityAsync(new SaveCompanyEntityRequest
        {
            CompanyName = "Unauthorized Co",
            EntityCode = "NOPE"
        }));
        await Assert.ThrowsAsync<AiurUnexpectedServerResponseException>(() => empClient.GetCompanyEntityLogsAsync(entityId));
        await Assert.ThrowsAsync<AiurUnexpectedServerResponseException>(() => empClient.GetInvoiceDraftAsync(entityId));

        // 3. Admin updates entity with partial patch + local logo upload via CLI.
        var logoFile = Path.Combine(_tempDir, "logo.png");
        await File.WriteAllBytesAsync(logoFile, [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        var updateRes = await EmplCommandApp.Create(adminEnv).TestRunAsync([
            "company", "update",
            "--id", entityId.ToString(CultureInfo.InvariantCulture),
            "--bank-name", "DBS Hong Kong",
            "--logo-file", logoFile,
            "--json"
        ]);
        Assert.AreEqual(0, updateRes.ProgramReturn, updateRes.StdErr);
        var updated = JObject.Parse(updateRes.StdOut)["entity"]!;
        Assert.AreEqual("Aiursoft Test Holdings", updated.Value<string>("companyName"));
        Assert.AreEqual("DBS Hong Kong", updated.Value<string>("bankName"));
        Assert.AreEqual("808-123456-838", updated.Value<string>("bankAccount"));
        Assert.IsFalse(string.IsNullOrWhiteSpace(updated.Value<string>("logoPath")));
        StringAssert.Contains(updated.Value<string>("logoUrl")!, "/download/");

        // 4. Audit logs record Create + Edit.
        var logsRes = await EmplCommandApp.Create(adminEnv).TestRunAsync([
            "company", "logs", "--id", entityId.ToString(CultureInfo.InvariantCulture), "--json"
        ]);
        Assert.AreEqual(0, logsRes.ProgramReturn, logsRes.StdErr);
        var logActions = JObject.Parse(logsRes.StdOut)["logs"]!
            .Select(l => l.Value<string>("action"))
            .ToList();
        CollectionAssert.Contains(logActions, "Create");
        CollectionAssert.Contains(logActions, "Update");

        // 5. Create buyer entity and generate invoice draft via CLI.
        var buyer = (await adminClient.CreateCompanyEntityAsync(new SaveCompanyEntityRequest
        {
            CompanyName = "Buyer Corp",
            EntityCode = "BUYER-999",
            RegisteredAddress = "100 Main St",
            BaseCurrency = "USD"
        })).Entity;

        var draftRes = await EmplCommandApp.Create(adminEnv).TestRunAsync([
            "company", "invoice-draft",
            "--seller-id", entityId.ToString(CultureInfo.InvariantCulture),
            "--buyer-id", buyer.Id.ToString(CultureInfo.InvariantCulture),
            "--json"
        ]);
        Assert.AreEqual(0, draftRes.ProgramReturn, draftRes.StdErr);
        var draftJson = JObject.Parse(draftRes.StdOut);
        Assert.AreEqual("Aiursoft Test Holdings Ltd.", draftJson.Value<string>("sellerName"));
        Assert.AreEqual("Buyer Corp", draftJson.Value<string>("buyerName"));
        Assert.AreEqual("DBS Hong Kong", draftJson.Value<string>("bankName"));
        StringAssert.StartsWith(draftJson.Value<string>("invoiceNo")!, "INV-");

        // 6. FK protection: attach a FinanceAccount to entityId -> delete must return Code.Conflict.
        await adminClient.CreateLedgerAccountAsync(entityId, new SaveLedgerAccountRequest
        {
            AccountName = "FK Guard Cash",
            AccountType = "Asset",
            Currency = "USD"
        });
        var conflictEx = await Assert.ThrowsAsync<AiurUnexpectedServerResponseException>(
            () => adminClient.DeleteCompanyEntityAsync(entityId));
        Assert.AreEqual(Code.Conflict, conflictEx.Response.Code);

        // Unreferenced buyer entity can be deleted cleanly via CLI.
        var deleteBuyerRes = await EmplCommandApp.Create(adminEnv).TestRunAsync([
            "company", "delete", "--id", buyer.Id.ToString(CultureInfo.InvariantCulture)
        ]);
        Assert.AreEqual(0, deleteBuyerRes.ProgramReturn, deleteBuyerRes.StdErr);
        var listHuman = await EmplCommandApp.Create(empEnv).TestRunAsync(["company", "list"]);
        Assert.AreEqual(0, listHuman.ProgramReturn, listHuman.StdErr);
        StringAssert.Contains(listHuman.StdOut, "Aiursoft Test Holdings");
    }

    [TestMethod]
    public async Task LedgerDoubleEntryAccountingOcrInvalidationAndAnalyticsEndToEnd()
    {
        await LoginAsAdmin();
        var adminKey = await CreateCurrentUserApiKeyAsync("Admin Ledger Key");
        var (_, _, noLedgerKey) = await RegisterUserWithApiKeyAsync("No Ledger Key");

        var adminEnv = CreateEnv(adminKey);
        using var adminSdk = CreateSdkClient(adminKey).Provider;
        var adminClient = adminSdk.GetRequiredService<EmployeeCenterApiClient>();
        using var noLedgerSdk = CreateSdkClient(noLedgerKey).Provider;
        var noLedgerClient = noLedgerSdk.GetRequiredService<EmployeeCenterApiClient>();

        // 1. User without CanManageLedger is blocked.
        await Assert.ThrowsAsync<AiurUnexpectedServerResponseException>(() => noLedgerClient.ListLedgerEntitiesAsync());

        // 2. Create ledger-enabled company entity and verify `empl ledger entities`.
        var entity = (await adminClient.CreateCompanyEntityAsync(new SaveCompanyEntityRequest
        {
            CompanyName = "Ledger Demo Co",
            EntityCode = "LEDGER-001",
            BaseCurrency = "USD",
            CreateLedger = true
        })).Entity;
        var entityIdStr = entity.Id.ToString(CultureInfo.InvariantCulture);

        var entitiesRes = await EmplCommandApp.Create(adminEnv).TestRunAsync(["ledger", "entities", "--json"]);
        Assert.AreEqual(0, entitiesRes.ProgramReturn, entitiesRes.StdErr);
        Assert.IsTrue(JObject.Parse(entitiesRes.StdOut)["entities"]!.Any(e => e.Value<int>("id") == entity.Id));

        // 3. Create accounts via CLI and SDK, plus update/archive check.
        var assetRes = await EmplCommandApp.Create(adminEnv).TestRunAsync([
            "ledger", "account", "create",
            "--entity", entityIdStr,
            "--name", "Operating Bank",
            "--type", "Asset",
            "--currency", "USD",
            "--show-in-dashboard",
            "--json"
        ]);
        Assert.AreEqual(0, assetRes.ProgramReturn, assetRes.StdErr);
        var assetId = JObject.Parse(assetRes.StdOut)["account"]!.Value<int>("id");

        var equityId = (await adminClient.CreateLedgerAccountAsync(entity.Id, new SaveLedgerAccountRequest
        {
            AccountName = "Founder Equity",
            AccountType = "Equity",
            Currency = "USD"
        })).Account.Id;
        var incomeId = (await adminClient.CreateLedgerAccountAsync(entity.Id, new SaveLedgerAccountRequest
        {
            AccountName = "SaaS Subscriptions",
            AccountType = "Income",
            Currency = "USD"
        })).Account.Id;
        var expenseId = (await adminClient.CreateLedgerAccountAsync(entity.Id, new SaveLedgerAccountRequest
        {
            AccountName = "Cloud Servers",
            AccountType = "Expense",
            Currency = "USD"
        })).Account.Id;
        var archivedId = (await adminClient.CreateLedgerAccountAsync(entity.Id, new SaveLedgerAccountRequest
        {
            AccountName = "Old Bank",
            AccountType = "Asset",
            Currency = "USD"
        })).Account.Id;

        var archiveRes = await EmplCommandApp.Create(adminEnv).TestRunAsync([
            "ledger", "account", "update",
            "--id", archivedId.ToString(CultureInfo.InvariantCulture),
            "--name", "Old Bank (Closed)",
            "--type", "Asset",
            "--currency", "USD",
            "--archived",
            "--json"
        ]);
        Assert.AreEqual(0, archiveRes.ProgramReturn, archiveRes.StdErr);
        Assert.IsTrue(JObject.Parse(archiveRes.StdOut)["account"]!.Value<bool>("isArchived"));

        var activeOnlyAccounts = await adminClient.ListLedgerAccountsAsync(entity.Id, includeArchived: false);
        Assert.IsFalse(activeOnlyAccounts.Accounts.Any(a => a.Id == archivedId));

        // 4. Create 3 double-entry transactions in current UTC month (including CLI local invoice upload).
        var now = DateTime.UtcNow;
        var txDateStr = new DateTime(now.Year, now.Month, Math.Min(now.Day, 15), 10, 0, 0, DateTimeKind.Utc)
            .ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);

        await adminClient.CreateLedgerTransactionAsync(entity.Id, new SaveLedgerTransactionRequest
        {
            Description = "Initial capital injection",
            SourceAccountId = equityId,
            DestinationAccountId = assetId,
            Amount = 10000m,
            ExchangeRate = 1m,
            TransactionTime = DateTime.Parse(txDateStr, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal)
        });

        await adminClient.CreateLedgerTransactionAsync(entity.Id, new SaveLedgerTransactionRequest
        {
            Description = "Monthly SaaS payout",
            SourceAccountId = incomeId,
            DestinationAccountId = assetId,
            Amount = 5000m,
            ExchangeRate = 1m,
            TransactionTime = DateTime.Parse(txDateStr, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal)
        });

        var invoiceFile = Path.Combine(_tempDir, "cloud-invoice.pdf");
        await File.WriteAllBytesAsync(invoiceFile, Encoding.UTF8.GetBytes("%PDF-1.4\nInvoice #1001\n"));
        var expenseTxRes = await EmplCommandApp.Create(adminEnv).TestRunAsync([
            "ledger", "tx", "create",
            "--entity", entityIdStr,
            "--description", "Azure Cloud Bill",
            "--from", assetId.ToString(CultureInfo.InvariantCulture),
            "--to", expenseId.ToString(CultureInfo.InvariantCulture),
            "--amount", "1500",
            "--time", txDateStr,
            "--invoice-file", invoiceFile,
            "--json"
        ]);
        Assert.AreEqual(0, expenseTxRes.ProgramReturn, expenseTxRes.StdErr);
        var expenseTxJson = JObject.Parse(expenseTxRes.StdOut)["transaction"]!;
        var expenseTxId = expenseTxJson.Value<int>("id");
        StringAssert.StartsWith(expenseTxJson.Value<string>("invoicePath")!, "ledger-invoices/");
        StringAssert.Contains(expenseTxJson.Value<string>("invoiceUrl")!, "/download-private/");

        // 5. Verify live account balances.
        var balancesRes = await EmplCommandApp.Create(adminEnv).TestRunAsync([
            "ledger", "account", "list", "--entity", entityIdStr, "--active-only", "--json"
        ]);
        Assert.AreEqual(0, balancesRes.ProgramReturn, balancesRes.StdErr);
        var accountsById = JObject.Parse(balancesRes.StdOut)["accounts"]!
            .ToDictionary(a => a.Value<int>("id"), a => a.Value<decimal>("balance"));
        Assert.AreEqual(13500m, accountsById[assetId]);
        Assert.AreEqual(10000m, accountsById[equityId]);
        Assert.AreEqual(5000m, accountsById[incomeId]);
        Assert.AreEqual(1500m, accountsById[expenseId]);

        // 6. Verify OCR preservation on non-attachment edit & OCR invalidation on attachment edit.
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var txEntity = await db.Transactions.SingleAsync(t => t.Id == expenseTxId);
            txEntity.OcrAttemptCount = 2;
            txEntity.EmptyResultCount = 1;
            txEntity.LastOcrAttemptTime = DateTime.UtcNow;
            db.TransactionOcrResults.Add(new TransactionOcrResult
            {
                TransactionId = expenseTxId,
                AttachmentType = TransactionAttachmentType.Invoice,
                PlainText = "Azure Cloud USD 1500.00",
                JsonResult = "{\"amount\":1500}",
                CreateTime = DateTime.UtcNow
            });
            await db.SaveChangesAsync();
        }

        var ocrBefore = await EmplCommandApp.Create(adminEnv).TestRunAsync([
            "ledger", "tx", "ocr", "--id", expenseTxId.ToString(CultureInfo.InvariantCulture), "--json"
        ]);
        Assert.AreEqual(0, ocrBefore.ProgramReturn, ocrBefore.StdErr);
        Assert.AreEqual(1, JObject.Parse(ocrBefore.StdOut)["results"]!.Count());

        // Edit notes only -> OCR must stay intact.
        var editNotesRes = await EmplCommandApp.Create(adminEnv).TestRunAsync([
            "ledger", "tx", "update",
            "--id", expenseTxId.ToString(CultureInfo.InvariantCulture),
            "--notes", "Verified with finance",
            "--json"
        ]);
        Assert.AreEqual(0, editNotesRes.ProgramReturn, editNotesRes.StdErr);
        var ocrAfterNotes = await adminClient.GetLedgerTransactionOcrAsync(expenseTxId);
        Assert.AreEqual(1, ocrAfterNotes.Results.Count);
        Assert.AreEqual(2, ocrAfterNotes.OcrAttemptCount);

        // Attach a payment voucher -> attempt counters reset for new attachment while unchanged Invoice OCR remains.
        var voucherFile = Path.Combine(_tempDir, "voucher.pdf");
        await File.WriteAllBytesAsync(voucherFile, Encoding.UTF8.GetBytes("%PDF-1.4\nVoucher #1001\n"));
        var editVoucherRes = await EmplCommandApp.Create(adminEnv).TestRunAsync([
            "ledger", "tx", "update",
            "--id", expenseTxId.ToString(CultureInfo.InvariantCulture),
            "--voucher-file", voucherFile,
            "--json"
        ]);
        Assert.AreEqual(0, editVoucherRes.ProgramReturn, editVoucherRes.StdErr);
        var ocrAfterVoucher = await adminClient.GetLedgerTransactionOcrAsync(expenseTxId);
        Assert.AreEqual(1, ocrAfterVoucher.Results.Count);
        Assert.AreEqual(0, ocrAfterVoucher.OcrAttemptCount);
        Assert.AreEqual(0, ocrAfterVoucher.EmptyResultCount);

        // Clearing the invoice attachment invalidates its stale Invoice OCR result!
        var clearInvoiceRes = await EmplCommandApp.Create(adminEnv).TestRunAsync([
            "ledger", "tx", "update",
            "--id", expenseTxId.ToString(CultureInfo.InvariantCulture),
            "--clear-invoice",
            "--json"
        ]);
        Assert.AreEqual(0, clearInvoiceRes.ProgramReturn, clearInvoiceRes.StdErr);
        var ocrAfterInvoiceClear = await adminClient.GetLedgerTransactionOcrAsync(expenseTxId);
        Assert.AreEqual(0, ocrAfterInvoiceClear.Results.Count);
        Assert.AreEqual(0, ocrAfterInvoiceClear.OcrAttemptCount);

        // 7. Analytics endpoints via CLI (summary, chart, asset-trend, distribution).
        var yearStr = now.Year.ToString(CultureInfo.InvariantCulture);
        var monthStr = now.Month.ToString(CultureInfo.InvariantCulture);

        var summaryRes = await EmplCommandApp.Create(adminEnv).TestRunAsync([
            "ledger", "summary", "--entity", entityIdStr, "--year", yearStr, "--month", monthStr, "--json"
        ]);
        Assert.AreEqual(0, summaryRes.ProgramReturn, summaryRes.StdErr);
        var summaryJson = JObject.Parse(summaryRes.StdOut);
        Assert.AreEqual(13500m, summaryJson.Value<decimal>("totalAssets"));
        Assert.AreEqual(5000m, summaryJson.Value<decimal>("revenueForPeriod"));
        Assert.AreEqual(1500m, summaryJson.Value<decimal>("expensesForPeriod"));
        Assert.AreEqual(3500m, summaryJson.Value<decimal>("netIncomeForPeriod"));

        var chartRes = await EmplCommandApp.Create(adminEnv).TestRunAsync([
            "ledger", "chart", "--entity", entityIdStr, "--year", yearStr, "--json"
        ]);
        Assert.AreEqual(0, chartRes.ProgramReturn, chartRes.StdErr);
        Assert.AreEqual(12, JObject.Parse(chartRes.StdOut)["labels"]!.Count());

        var trendRes = await EmplCommandApp.Create(adminEnv).TestRunAsync([
            "ledger", "asset-trend", "--entity", entityIdStr, "--year", yearStr, "--json"
        ]);
        Assert.AreEqual(0, trendRes.ProgramReturn, trendRes.StdErr);
        Assert.AreEqual(13, JObject.Parse(trendRes.StdOut)["labels"]!.Count());

        var distRes = await EmplCommandApp.Create(adminEnv).TestRunAsync([
            "ledger", "distribution",
            "--entity", entityIdStr,
            "--account", assetId.ToString(CultureInfo.InvariantCulture),
            "--year", yearStr,
            "--month", monthStr,
            "--json"
        ]);
        Assert.AreEqual(0, distRes.ProgramReturn, distRes.StdErr);
        var distJson = JObject.Parse(distRes.StdOut);
        Assert.AreEqual(5000m, distJson["inflowDistribution"]!.Single(i => i.Value<string>("accountName") == "SaaS Subscriptions").Value<decimal>("amount"));
        Assert.AreEqual(1500m, distJson["outflowDistribution"]!.Single(i => i.Value<string>("accountName") == "Cloud Servers").Value<decimal>("amount"));

        // 8. Delete expense transaction via CLI and confirm Asset balance returns to 15000.
        var delRes = await EmplCommandApp.Create(adminEnv).TestRunAsync([
            "ledger", "tx", "delete", "--id", expenseTxId.ToString(CultureInfo.InvariantCulture)
        ]);
        Assert.AreEqual(0, delRes.ProgramReturn, delRes.StdErr);
        var finalAccounts = await adminClient.ListLedgerAccountsAsync(entity.Id, includeArchived: false);
        Assert.AreEqual(15000m, finalAccounts.Accounts.Single(a => a.Id == assetId).Balance);
    }

    [TestMethod]
    public async Task LedgerBookkeepingErgonomicsLegacyPathsSearchDedupeAndHashesEndToEnd()
    {
        await LoginAsAdmin();
        var adminKey = await CreateCurrentUserApiKeyAsync("Admin Ledger Bookkeeping Key");
        var adminEnv = CreateEnv(adminKey);
        using var adminSdk = CreateSdkClient(adminKey).Provider;
        var adminClient = adminSdk.GetRequiredService<EmployeeCenterApiClient>();

        var entity = (await adminClient.CreateCompanyEntityAsync(new SaveCompanyEntityRequest
        {
            CompanyName = "HK Bookkeeping Co",
            EntityCode = "HK-BOOK-001",
            BaseCurrency = "HKD",
            CreateLedger = true
        })).Entity;
        var entityIdStr = entity.Id.ToString(CultureInfo.InvariantCulture);

        var bankId = (await adminClient.CreateLedgerAccountAsync(entity.Id, new SaveLedgerAccountRequest
        {
            AccountName = "Statrys HKD",
            AccountType = "Asset",
            Currency = "HKD",
            ShowInDashboard = true
        })).Account.Id;
        var prepaidUsdId = (await adminClient.CreateLedgerAccountAsync(entity.Id, new SaveLedgerAccountRequest
        {
            AccountName = "Vultr Prepaid USD",
            AccountType = "Asset",
            Currency = "USD"
        })).Account.Id;
        var feeExpenseId = (await adminClient.CreateLedgerAccountAsync(entity.Id, new SaveLedgerAccountRequest
        {
            AccountName = "Bank Fees",
            AccountType = "Expense",
            Currency = "HKD"
        })).Account.Id;

        // 1. Seed a legacy transaction with a non-ledger attachment path (>255 chars under contract/) to verify update compatibility.
        var longSubdir = new string('a', 240);
        var legacyPath = $"contract/sleek-renewal-20261108/{longSubdir}/invoice-inv-hk-58806.pdf";
        Assert.IsTrue(legacyPath.Length > 255 && legacyPath.Length <= 500);
        int legacyTxId;
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var tx = new Transaction
            {
                Description = "Sleek secretary and address renewal",
                Notes = "Original pending note.",
                SourceAccountId = bankId,
                DestinationAccountId = feeExpenseId,
                Amount = 3300m,
                ExchangeRate = 1m,
                InvoicePath = legacyPath,
                TransactionTime = new DateTime(2026, 11, 8, 0, 0, 0, DateTimeKind.Utc)
            };
            db.Transactions.Add(tx);
            await db.SaveChangesAsync();
            legacyTxId = tx.Id;
        }

        // Appending notes on a legacy transaction with an unchanged contract/ attachment path must succeed!
        var appendLegacyRes = await EmplCommandApp.Create(adminEnv).TestRunAsync([
            "ledger", "tx", "update",
            "--id", legacyTxId.ToString(CultureInfo.InvariantCulture),
            "--append-notes", "Cleared on 2026-11-09, Ref 000003CP10ND9HA8.",
            "--json"
        ]);
        Assert.AreEqual(0, appendLegacyRes.ProgramReturn, appendLegacyRes.StdErr);
        var legacyUpdated = JObject.Parse(appendLegacyRes.StdOut)["transaction"]!;
        Assert.AreEqual(legacyPath, legacyUpdated.Value<string>("invoicePath"));
        Assert.AreEqual("Original pending note.\n\nCleared on 2026-11-09, Ref 000003CP10ND9HA8.", legacyUpdated.Value<string>("notes"));

        // Changing InvoicePath to a DIFFERENT non-ledger path must still be rejected.
        var badPathUpdate = await EmplCommandApp.Create(adminEnv).TestRunAsync([
            "ledger", "tx", "update",
            "--id", legacyTxId.ToString(CultureInfo.InvariantCulture),
            "--invoice-path", "contract/other/evil.pdf"
        ]);
        Assert.AreNotEqual(0, badPathUpdate.ProgramReturn);

        // 2. Create cross-currency transaction via --dest-amount, --notes-file, --dedupe-key, and .jpeg attachment upload.
        var notesFile = Path.Combine(_tempDir, "vultr-notes.txt");
        await File.WriteAllTextAsync(notesFile, "Vultr Payment ID 41297164\nStatrys Ref: 000003D93RPS1Q9S");
        var jpegBytes = new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, 0x4A, 0x46, 0x49, 0x46, 0x00, 0x01 };
        var expectedSha256 = Convert.ToHexStringLower(SHA256.HashData(jpegBytes));
        var jpegReceipt = Path.Combine(_tempDir, "receipt_41297164.jpeg");
        await File.WriteAllBytesAsync(jpegReceipt, jpegBytes);

        // Mutual exclusion: --rate and --dest-amount together must fail cleanly.
        var bothRateAndDest = await EmplCommandApp.Create(adminEnv).TestRunAsync([
            "ledger", "tx", "create",
            "--entity", entityIdStr,
            "--description", "Vultr top-up",
            "--from", bankId.ToString(CultureInfo.InvariantCulture),
            "--to", prepaidUsdId.ToString(CultureInfo.InvariantCulture),
            "--amount", "1199.16",
            "--rate", "0.125",
            "--dest-amount", "150.00"
        ]);
        Assert.AreNotEqual(0, bothRateAndDest.ProgramReturn);

        // Valid create with --dest-amount, --notes-file, --dedupe-key, and .jpeg receipt.
        var createVultrRes = await EmplCommandApp.Create(adminEnv).TestRunAsync([
            "ledger", "tx", "create",
            "--entity", entityIdStr,
            "--description", "Vultr credit top-up",
            "--from", bankId.ToString(CultureInfo.InvariantCulture),
            "--to", prepaidUsdId.ToString(CultureInfo.InvariantCulture),
            "--amount", "1199.16",
            "--dest-amount", "150.00",
            "--time", "2026-11-29T00:00:00Z",
            "--notes-file", notesFile,
            "--dedupe-key", "000003D93RPS1Q9S",
            "--invoice-file", jpegReceipt,
            "--json"
        ]);
        Assert.AreEqual(0, createVultrRes.ProgramReturn, createVultrRes.StdErr);
        var vultrTx = JObject.Parse(createVultrRes.StdOut)["transaction"]!;
        var vultrTxId = vultrTx.Value<int>("id");
        Assert.AreEqual(150.00m, Math.Round(vultrTx.Value<decimal>("convertedAmount"), 2));
        Assert.AreEqual(jpegBytes.LongLength, vultrTx.Value<long>("invoiceSizeBytes"));
        Assert.AreEqual(expectedSha256, vultrTx.Value<string>("invoiceSha256"));
        StringAssert.Contains(vultrTx.Value<string>("notes")!, "000003D93RPS1Q9S");

        // Re-running with the same --dedupe-key must fail with Code.Conflict and not duplicate the entry!
        var dupEx = await Assert.ThrowsAsync<AiurUnexpectedServerResponseException>(() =>
            adminClient.CreateLedgerTransactionAsync(entity.Id, new SaveLedgerTransactionRequest
            {
                Description = "Vultr credit top-up",
                Notes = "Duplicate attempt for 000003D93RPS1Q9S",
                SourceAccountId = bankId,
                DestinationAccountId = prepaidUsdId,
                Amount = 1199.16m,
                ExchangeRate = 150.00m / 1199.16m,
                DedupeKey = "000003D93RPS1Q9S"
            }));
        Assert.AreEqual(Code.Conflict, dupEx.Response.Code);

        // 3. Verify `tx get` prints size & sha256 in human mode, and test --append-notes-file / --clear-notes / --dest-amount on update.
        var getHuman = await EmplCommandApp.Create(adminEnv).TestRunAsync([
            "ledger", "tx", "get", "--id", vultrTxId.ToString(CultureInfo.InvariantCulture)
        ]);
        Assert.AreEqual(0, getHuman.ProgramReturn, getHuman.StdErr);
        StringAssert.Contains(getHuman.StdOut, $"sha256:{expectedSha256}");

        var appendFile = Path.Combine(_tempDir, "append.txt");
        await File.WriteAllTextAsync(appendFile, "Matched to formal Nov 2026 PDF statement.");
        var appendFromFileRes = await EmplCommandApp.Create(adminEnv).TestRunAsync([
            "ledger", "tx", "update",
            "--id", vultrTxId.ToString(CultureInfo.InvariantCulture),
            "--append-notes-file", appendFile,
            "--dest-amount", "150.00",
            "--json"
        ]);
        Assert.AreEqual(0, appendFromFileRes.ProgramReturn, appendFromFileRes.StdErr);
        StringAssert.Contains(
            JObject.Parse(appendFromFileRes.StdOut)["transaction"]!.Value<string>("notes")!,
            "Matched to formal Nov 2026 PDF statement.");

        // Mutual exclusion on update notes options must fail cleanly.
        var conflictingNotesFlags = await EmplCommandApp.Create(adminEnv).TestRunAsync([
            "ledger", "tx", "update",
            "--id", vultrTxId.ToString(CultureInfo.InvariantCulture),
            "--notes", "abc",
            "--clear-notes"
        ]);
        Assert.AreNotEqual(0, conflictingNotesFlags.ProgramReturn);

        // 4. Verify `tx list` --month without --year rejection, --search, pagination (--skip/--take/totalCount), and no hash overhead in list.
        var monthWithoutYear = await EmplCommandApp.Create(adminEnv).TestRunAsync([
            "ledger", "tx", "list", "--entity", entityIdStr, "--month", "11"
        ]);
        Assert.AreNotEqual(0, monthWithoutYear.ProgramReturn);

        var searchRes = await EmplCommandApp.Create(adminEnv).TestRunAsync([
            "ledger", "tx", "list",
            "--entity", entityIdStr,
            "--search", "000003D93RPS1Q9S",
            "--json"
        ]);
        Assert.AreEqual(0, searchRes.ProgramReturn, searchRes.StdErr);
        var searchJson = JObject.Parse(searchRes.StdOut);
        Assert.AreEqual(1, searchJson.Value<int>("totalCount"));
        var listedTx = searchJson["transactions"]!.Single();
        Assert.AreEqual(vultrTxId, listedTx.Value<int>("id"));
        Assert.IsNull(listedTx["invoiceSha256"]?.Value<string>());

        var pageRes = await EmplCommandApp.Create(adminEnv).TestRunAsync([
            "ledger", "tx", "list",
            "--entity", entityIdStr,
            "--skip", "1",
            "--take", "1",
            "--json"
        ]);
        Assert.AreEqual(0, pageRes.ProgramReturn, pageRes.StdErr);
        var pageJson = JObject.Parse(pageRes.StdOut);
        Assert.AreEqual(2, pageJson.Value<int>("totalCount"));
        Assert.AreEqual(1, pageJson.Value<int>("skip"));
        Assert.AreEqual(1, pageJson.Value<int>("take"));
        Assert.AreEqual(1, pageJson["transactions"]!.Count());

        // Clear notes cleanly via --clear-notes.
        var clearNotesRes = await EmplCommandApp.Create(adminEnv).TestRunAsync([
            "ledger", "tx", "update",
            "--id", vultrTxId.ToString(CultureInfo.InvariantCulture),
            "--clear-notes",
            "--json"
        ]);
        Assert.AreEqual(0, clearNotesRes.ProgramReturn, clearNotesRes.StdErr);
        Assert.IsNull(JObject.Parse(clearNotesRes.StdOut)["transaction"]!["notes"]?.Value<string>());
    }

    [TestMethod]
    public async Task LedgerAuditImprovementsEndToEnd()
    {
        await LoginAsAdmin();
        var adminKey = await CreateCurrentUserApiKeyAsync("Admin Audit Key");
        var adminEnv = CreateEnv(adminKey);
        using var adminSdk = CreateSdkClient(adminKey).Provider;
        var adminClient = adminSdk.GetRequiredService<EmployeeCenterApiClient>();

        // 1. Create HK entity with base currency HKD and ledger enabled.
        var entity = (await adminClient.CreateCompanyEntityAsync(new SaveCompanyEntityRequest
        {
            CompanyName = "Aiursoft HK Audit Test Ltd.",
            EntityCode = "HK-AUDIT-001",
            BaseCurrency = "HKD",
            CreateLedger = true
        })).Entity;
        var entityIdStr = entity.Id.ToString(CultureInfo.InvariantCulture);

        var bankHkd = (await adminClient.CreateLedgerAccountAsync(entity.Id, new SaveLedgerAccountRequest
        {
            AccountName = "Statrys HKD",
            AccountType = "Asset",
            Currency = "HKD",
            ShowInDashboard = true
        })).Account;
        var paddleUsd = (await adminClient.CreateLedgerAccountAsync(entity.Id, new SaveLedgerAccountRequest
        {
            AccountName = "Paddle USD",
            AccountType = "Asset",
            Currency = "USD",
            ShowInDashboard = true
        })).Account;
        var revenueUsd = (await adminClient.CreateLedgerAccountAsync(entity.Id, new SaveLedgerAccountRequest
        {
            AccountName = "Pro Sales Revenue",
            AccountType = "Income",
            Currency = "USD",
            ShowInDashboard = true
        })).Account;
        var cloudExpUsd = (await adminClient.CreateLedgerAccountAsync(entity.Id, new SaveLedgerAccountRequest
        {
            AccountName = "Cloud Hosting",
            AccountType = "Expense",
            Currency = "USD",
            ShowInDashboard = true
        })).Account;

        // Upload one real invoice so we can test --missing-attachments filtering.
        var invoiceFile = Path.Combine(_tempDir, "audit-invoice.pdf");
        await File.WriteAllBytesAsync(invoiceFile, "%PDF-1.4\n%audit-test\n"u8.ToArray());

        // 2. Book transactions spanning HK first fiscal year (2026-01-06 .. 2027-03-31):
        //    - Tx1 (2026-02-01): FX conversion 100 USD -> 775 HKD (implicit rate 7.75), WITH invoice, standalone DedupeKey NOT in notes/description.
        var tx1Res = await EmplCommandApp.Create(adminEnv).TestRunAsync([
            "ledger", "tx", "create",
            "--entity", entityIdStr,
            "--description", "FX settlement to HKD",
            "--from", paddleUsd.Id.ToString(CultureInfo.InvariantCulture),
            "--to", bankHkd.Id.ToString(CultureInfo.InvariantCulture),
            "--amount", "100",
            "--dest-amount", "775",
            "--time", "2026-02-01T10:00:00Z",
            "--dedupe-key", "STANDALONE-KEY-001",
            "--invoice-file", invoiceFile,
            "--json"
        ]);
        Assert.AreEqual(0, tx1Res.ProgramReturn, tx1Res.StdErr);
        var tx1Json = JObject.Parse(tx1Res.StdOut)["transaction"]!;
        var tx1Id = tx1Json.Value<int>("id");
        Assert.AreEqual("STANDALONE-KEY-001", tx1Json.Value<string>("dedupeKey"));
        Assert.IsNull(tx1Json["notes"]?.Value<string>());

        // Duplicate standalone DedupeKey must fail with Code.Conflict even with different description/notes.
        var dupStandalone = await Assert.ThrowsAsync<AiurUnexpectedServerResponseException>(() =>
            adminClient.CreateLedgerTransactionAsync(entity.Id, new SaveLedgerTransactionRequest
            {
                Description = "Different description",
                SourceAccountId = paddleUsd.Id,
                DestinationAccountId = bankHkd.Id,
                Amount = 100m,
                ExchangeRate = 7.75m,
                TransactionTime = new DateTime(2026, 2, 1, 10, 0, 0, DateTimeKind.Utc),
                DedupeKey = "STANDALONE-KEY-001"
            }));
        Assert.AreEqual(Code.Conflict, dupStandalone.Response.Code);

        //    - Tx2 (2026-12-15): Sales revenue 200 USD (NO attachment).
        var tx2 = (await adminClient.CreateLedgerTransactionAsync(entity.Id, new SaveLedgerTransactionRequest
        {
            Description = "Dec Pro Sales",
            SourceAccountId = revenueUsd.Id,
            DestinationAccountId = paddleUsd.Id,
            Amount = 200m,
            ExchangeRate = 1m,
            TransactionTime = new DateTime(2026, 12, 15, 12, 0, 0, DateTimeKind.Utc),
            DedupeKey = "ORDER-2026-12"
        })).Transaction;

        //    - Tx3 (2027-02-10): Sales revenue 50 USD in next calendar year but SAME HK fiscal year (NO attachment).
        var tx3 = (await adminClient.CreateLedgerTransactionAsync(entity.Id, new SaveLedgerTransactionRequest
        {
            Description = "Feb 2027 Pro Sales",
            SourceAccountId = revenueUsd.Id,
            DestinationAccountId = paddleUsd.Id,
            Amount = 50m,
            ExchangeRate = 1m,
            TransactionTime = new DateTime(2027, 2, 10, 9, 0, 0, DateTimeKind.Utc),
            DedupeKey = "ORDER-2027-02"
        })).Transaction;

        //    - Tx4 (2027-03-20): Expense 30 USD (NO attachment).
        await adminClient.CreateLedgerTransactionAsync(entity.Id, new SaveLedgerTransactionRequest
        {
            Description = "Mar 2027 Cloud Bill",
            SourceAccountId = paddleUsd.Id,
            DestinationAccountId = cloudExpUsd.Id,
            Amount = 30m,
            ExchangeRate = 1m,
            TransactionTime = new DateTime(2027, 3, 20, 8, 0, 0, DateTimeKind.Utc)
        });

        // 3. Verify custom HK fiscal year date range (2026-01-06 .. 2027-03-31) + FX override (USD=7.80 vs implicit 7.75).
        var fySummaryDefault = await adminClient.GetLedgerSummaryAsync(
            entity.Id,
            fromDate: new DateTime(2026, 1, 6, 0, 0, 0, DateTimeKind.Utc),
            toDate: new DateTime(2027, 3, 31, 0, 0, 0, DateTimeKind.Utc));
        // Revenue = 250 USD * 7.75 = 1937.50 HKD; Expenses = 30 USD * 7.75 = 232.50 HKD
        Assert.AreEqual(1937.50m, fySummaryDefault.RevenueForPeriod);
        Assert.AreEqual(232.50m, fySummaryDefault.ExpensesForPeriod);
        Assert.AreEqual(1705.00m, fySummaryDefault.NetIncomeForPeriod);

        var fySummaryFxRes = await EmplCommandApp.Create(adminEnv).TestRunAsync([
            "ledger", "summary",
            "--entity", entityIdStr,
            "--from-date", "2026-01-06",
            "--to-date", "2027-03-31",
            "--fx", "USD=7.80",
            "--json"
        ]);
        Assert.AreEqual(0, fySummaryFxRes.ProgramReturn, fySummaryFxRes.StdErr);
        var fySummaryFx = JObject.Parse(fySummaryFxRes.StdOut);
        // Revenue = 250 USD * 7.80 = 1950.00 HKD; Expenses = 30 USD * 7.80 = 234.00 HKD
        Assert.AreEqual(1950.00m, fySummaryFx.Value<decimal>("revenueForPeriod"));
        Assert.AreEqual(234.00m, fySummaryFx.Value<decimal>("expensesForPeriod"));
        Assert.AreEqual(7.80m, ((JObject)fySummaryFx["exchangeRates"]!).Property("USD", StringComparison.OrdinalIgnoreCase)!.Value.Value<decimal>());

        // Invalid FX override must return InvalidInput.
        var badFxEx = await Assert.ThrowsAsync<AiurUnexpectedServerResponseException>(() =>
            adminClient.GetLedgerSummaryAsync(entity.Id, fx: "USD=-5"));
        Assert.AreEqual(Code.InvalidInput, badFxEx.Response.Code);

        // 4. Verify Trial Balance (opening as of 2027-01-01, period 2027-01-01 .. 2027-03-31) via CLI + CSV output.
        var tbCsvPath = Path.Combine(_tempDir, "tb.csv");
        var tbRes = await EmplCommandApp.Create(adminEnv).TestRunAsync([
            "ledger", "trial-balance",
            "--entity", entityIdStr,
            "--from-date", "2027-01-01",
            "--to-date", "2027-03-31",
            "--fx", "USD=7.80",
            "--output", tbCsvPath,
            "--json"
        ]);
        Assert.AreEqual(0, tbRes.ProgramReturn, tbRes.StdErr);
        var tbRows = JObject.Parse(tbRes.StdOut)["rows"]!;
        var paddleRow = tbRows.Single(r => r.Value<int>("accountId") == paddleUsd.Id);
        // Opening (before 2027-01-01): +200 - 100 = 100 USD
        // Period (2027-01-01..03-31): In=50, Out=30 -> Closing = 120 USD (936.00 HKD at 7.80)
        Assert.AreEqual(100m, paddleRow.Value<decimal>("openingBalance"));
        Assert.AreEqual(50m, paddleRow.Value<decimal>("periodInflow"));
        Assert.AreEqual(30m, paddleRow.Value<decimal>("periodOutflow"));
        Assert.AreEqual(120m, paddleRow.Value<decimal>("closingBalance"));
        Assert.AreEqual(936.00m, paddleRow.Value<decimal>("closingBalanceInBase"));
        Assert.IsTrue(File.Exists(tbCsvPath));
        var tbCsvBytes = await File.ReadAllBytesAsync(tbCsvPath);
        Assert.IsTrue(tbCsvBytes.Length >= 3 && tbCsvBytes[0] == 0xEF && tbCsvBytes[1] == 0xBB && tbCsvBytes[2] == 0xBF, "Expected UTF-8 BOM.");
        StringAssert.Contains(await File.ReadAllTextAsync(tbCsvPath), "Paddle USD");

        // 5. Verify MissingAttachments filter + Unbounded Chronological Journal Export (CLI + Web CSV).
        var missingRes = await EmplCommandApp.Create(adminEnv).TestRunAsync([
            "ledger", "tx", "list",
            "--entity", entityIdStr,
            "--missing-attachments",
            "--json"
        ]);
        Assert.AreEqual(0, missingRes.ProgramReturn, missingRes.StdErr);
        var missingJson = JObject.Parse(missingRes.StdOut);
        Assert.AreEqual(3, missingJson.Value<int>("totalCount"));

        var journalCsvPath = Path.Combine(_tempDir, "journal.csv");
        var exportRes = await EmplCommandApp.Create(adminEnv).TestRunAsync([
            "ledger", "export",
            "--entity", entityIdStr,
            "--from-date", "2026-01-06",
            "--to-date", "2027-03-31",
            "--output", journalCsvPath,
            "--json"
        ]);
        Assert.AreEqual(0, exportRes.ProgramReturn, exportRes.StdErr);
        var exportJson = JObject.Parse(exportRes.StdOut);
        Assert.AreEqual(4, exportJson.Value<int>("totalCount"));
        // Verify chronological ascending order (Tx1 first).
        Assert.AreEqual(tx1Id, exportJson["transactions"]!.First().Value<int>("id"));
        var journalCsv = await File.ReadAllTextAsync(journalCsvPath);
        StringAssert.Contains(journalCsv, "STANDALONE-KEY-001");
        StringAssert.Contains(journalCsv, "ORDER-2027-02");

        // Web CSV endpoints return 200 text/csv with BOM.
        var webTbCsv = await Http.GetAsync($"/Ledger/ExportTrialBalanceCsv/{entity.Id}?fromDate=2027-01-01&toDate=2027-03-31&fx=USD%3D7.80");
        webTbCsv.EnsureSuccessStatusCode();
        StringAssert.Contains(await webTbCsv.Content.ReadAsStringAsync(), "936.00");

        var webJournalCsv = await Http.GetAsync($"/Ledger/ExportTransactionsCsv/{entity.Id}?fromDate=2026-01-06&toDate=2027-03-31&missingAttachments=true");
        webJournalCsv.EnsureSuccessStatusCode();
        var webJournalText = await webJournalCsv.Content.ReadAsStringAsync();
        StringAssert.Contains(webJournalText, "ORDER-2026-12");
        Assert.IsFalse(webJournalText.Contains("STANDALONE-KEY-001", StringComparison.Ordinal));

        // 6. Verify Accounting Period Lock (LockedBeforeDate = 2027-01-01).
        var lockRes = await EmplCommandApp.Create(adminEnv).TestRunAsync([
            "company", "update",
            "--id", entityIdStr,
            "--locked-before", "2027-01-01",
            "--json"
        ]);
        Assert.AreEqual(0, lockRes.ProgramReturn, lockRes.StdErr);
        Assert.IsNotNull(JObject.Parse(lockRes.StdOut)["entity"]!["lockedBeforeDate"]);

        // Creating a transaction before 2027-01-01 must fail with Code.Conflict.
        var lockedCreateEx = await Assert.ThrowsAsync<AiurUnexpectedServerResponseException>(() =>
            adminClient.CreateLedgerTransactionAsync(entity.Id, new SaveLedgerTransactionRequest
            {
                Description = "Backdated into locked period",
                SourceAccountId = revenueUsd.Id,
                DestinationAccountId = paddleUsd.Id,
                Amount = 10m,
                ExchangeRate = 1m,
                TransactionTime = new DateTime(2026, 12, 31, 23, 59, 0, DateTimeKind.Utc)
            }));
        Assert.AreEqual(Code.Conflict, lockedCreateEx.Response.Code);

        // Updating a locked transaction (tx2 from 2026-12-15) must fail with Code.Conflict.
        var lockedUpdateEx = await Assert.ThrowsAsync<AiurUnexpectedServerResponseException>(() =>
            adminClient.UpdateLedgerTransactionAsync(tx2.Id, new SaveLedgerTransactionRequest
            {
                Description = "Attempt to alter locked tx",
                SourceAccountId = revenueUsd.Id,
                DestinationAccountId = paddleUsd.Id,
                Amount = 200m,
                ExchangeRate = 1m,
                TransactionTime = new DateTime(2027, 1, 5, 0, 0, 0, DateTimeKind.Utc)
            }));
        Assert.AreEqual(Code.Conflict, lockedUpdateEx.Response.Code);

        // Backdating an unlocked transaction (tx3 from 2027-02-10) into the locked period must also fail!
        var lockedBackdateEx = await Assert.ThrowsAsync<AiurUnexpectedServerResponseException>(() =>
            adminClient.UpdateLedgerTransactionAsync(tx3.Id, new SaveLedgerTransactionRequest
            {
                Description = "Attempt to backdate into locked period",
                SourceAccountId = revenueUsd.Id,
                DestinationAccountId = paddleUsd.Id,
                Amount = 50m,
                ExchangeRate = 1m,
                TransactionTime = new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc)
            }));
        Assert.AreEqual(Code.Conflict, lockedBackdateEx.Response.Code);

        // Deleting a locked transaction (tx2) must fail with Code.Conflict.
        var lockedDeleteEx = await Assert.ThrowsAsync<AiurUnexpectedServerResponseException>(() =>
            adminClient.DeleteLedgerTransactionAsync(tx2.Id));
        Assert.AreEqual(Code.Conflict, lockedDeleteEx.Response.Code);

        // Creating a transaction on/after 2027-01-01 still succeeds!
        var unlockedCreate = await adminClient.CreateLedgerTransactionAsync(entity.Id, new SaveLedgerTransactionRequest
        {
            Description = "Unlocked 2027 entry",
            SourceAccountId = revenueUsd.Id,
            DestinationAccountId = paddleUsd.Id,
            Amount = 15m,
            ExchangeRate = 1m,
            TransactionTime = new DateTime(2027, 1, 1, 0, 0, 0, DateTimeKind.Utc)
        });
        Assert.AreEqual(Code.JobDone, unlockedCreate.Code);

        // Clear the lock via CLI and confirm tx2 can now be updated.
        var unlockRes = await EmplCommandApp.Create(adminEnv).TestRunAsync([
            "company", "update",
            "--id", entityIdStr,
            "--clear-locked-before",
            "--json"
        ]);
        Assert.AreEqual(0, unlockRes.ProgramReturn, unlockRes.StdErr);
        var updatedAfterUnlock = await adminClient.UpdateLedgerTransactionAsync(tx2.Id, new SaveLedgerTransactionRequest
        {
            Description = "Dec Pro Sales (amended after unlock)",
            SourceAccountId = revenueUsd.Id,
            DestinationAccountId = paddleUsd.Id,
            Amount = 200m,
            ExchangeRate = 1m,
            TransactionTime = tx2.TransactionTime
        });
        Assert.AreEqual(Code.JobDone, updatedAfterUnlock.Code);
    }

    [TestMethod]
    public async Task PayrollSelfServiceAdminManagementAutoCalcAndCsvExportEndToEnd()
    {
        await LoginAsAdmin();
        var adminKey = await CreateCurrentUserApiKeyAsync("Admin Payroll Key");
        var (empAId, _, empAKey) = await RegisterUserWithApiKeyAsync("EmpA Payroll Key");
        var (_, _, empBKey) = await RegisterUserWithApiKeyAsync("EmpB Payroll Key");

        // Populate default bank details on empA.
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var empA = await db.Users.SingleAsync(u => u.Id == empAId);
            empA.BankName = "China Merchants Bank";
            empA.BankAccount = "6225-8801-0000-1234";
            await db.SaveChangesAsync();
        }

        var adminEnv = CreateEnv(adminKey);
        var empAEnv = CreateEnv(empAKey);
        using var empBSdk = CreateSdkClient(empBKey).Provider;
        var empBClient = empBSdk.GetRequiredService<EmployeeCenterApiClient>();

        // 1. Admin creates payroll via CLI omitting --total-amount, --bank-name, --bank-account, --currency.
        var createRes = await EmplCommandApp.Create(adminEnv).TestRunAsync([
            "payroll", "create",
            "--user", empAId,
            "--month", "2026-11",
            "--content", "2026-11 Engineering Salary",
            "--base-salary", "10000",
            "--performance-bonus", "2000",
            "--late-early", "-100",
            "--pension-personal", "800",
            "--income-tax", "300",
            "--pension-company", "1600",
            "--json"
        ]);
        Assert.AreEqual(0, createRes.ProgramReturn, createRes.StdErr);
        var created = JObject.Parse(createRes.StdOut)["payroll"]!;
        var payrollId = created.Value<int>("id");
        Assert.AreEqual(10800m, created.Value<decimal>("totalAmount"));
        Assert.AreEqual(13600m, created.Value<decimal>("totalCompanyCost"));
        Assert.AreEqual("China Merchants Bank", created.Value<string>("bankName"));
        Assert.AreEqual("6225-8801-0000-1234", created.Value<string>("bankAccount"));
        Assert.IsFalse(string.IsNullOrWhiteSpace(created.Value<string>("currency")));

        // 2. Admin updates payroll with --recalculate-total; OwnerId stays empAId.
        var updateRes = await EmplCommandApp.Create(adminEnv).TestRunAsync([
            "payroll", "update",
            "--id", payrollId.ToString(CultureInfo.InvariantCulture),
            "--performance-bonus", "2500",
            "--recalculate-total",
            "--json"
        ]);
        Assert.AreEqual(0, updateRes.ProgramReturn, updateRes.StdErr);
        var updated = JObject.Parse(updateRes.StdOut)["payroll"]!;
        Assert.AreEqual(11300m, updated.Value<decimal>("totalAmount"));
        Assert.AreEqual(empAId, updated.Value<string>("ownerId"));

        // 3. empA can list and view own payroll via CLI.
        var mineRes = await EmplCommandApp.Create(empAEnv).TestRunAsync([
            "payroll", "mine", "--year", "2026", "--month", "11", "--json"
        ]);
        Assert.AreEqual(0, mineRes.ProgramReturn, mineRes.StdErr);
        var mineList = JObject.Parse(mineRes.StdOut)["payrolls"]!;
        Assert.AreEqual(1, mineList.Count());
        Assert.AreEqual(payrollId, mineList[0]!.Value<int>("id"));

        var getSelfRes = await EmplCommandApp.Create(empAEnv).TestRunAsync([
            "payroll", "get", "--id", payrollId.ToString(CultureInfo.InvariantCulture)
        ]);
        Assert.AreEqual(0, getSelfRes.ProgramReturn, getSelfRes.StdErr);
        StringAssert.Contains(getSelfRes.StdOut, "11,300.00");

        // 4. empB is blocked from reading empA's payroll, listing all payrolls, or exporting CSV.
        await Assert.ThrowsAsync<AiurUnexpectedServerResponseException>(() => empBClient.GetPayrollAsync(payrollId));
        await Assert.ThrowsAsync<AiurUnexpectedServerResponseException>(() => empBClient.ListPayrollsAsync());
        await Assert.ThrowsAsync<HttpRequestException>(() => empBClient.ExportPayrollsCsvAsync());

        // 5. Admin exports payrolls to CSV file via CLI.
        var csvPath = Path.Combine(_tempDir, "payrolls-2026.csv");
        var exportRes = await EmplCommandApp.Create(adminEnv).TestRunAsync([
            "payroll", "export", "--user", empAId, "--year", "2026", "--output", csvPath, "--json"
        ]);
        Assert.AreEqual(0, exportRes.ProgramReturn, exportRes.StdErr);
        Assert.IsTrue(File.Exists(csvPath));
        var csvContent = await File.ReadAllTextAsync(csvPath);
        StringAssert.Contains(csvContent, "2026-11 Engineering Salary");
        StringAssert.Contains(csvContent, "11300");
    }

    [TestMethod]
    public async Task ReimbursementFullStateMachineSelfApprovalBlockAndAttachmentsEndToEnd()
    {
        await LoginAsAdmin();
        var adminKey = await CreateCurrentUserApiKeyAsync("Admin Reimbursement Key");
        var (_, _, submitterKey) = await RegisterUserWithApiKeyAsync(
            "Submitter Key",
            AppPermissionNames.CanSubmitReimbursement);

        var adminEnv = CreateEnv(adminKey);
        var subEnv = CreateEnv(submitterKey);
        using var adminSdk = CreateSdkClient(adminKey).Provider;
        var adminClient = adminSdk.GetRequiredService<EmployeeCenterApiClient>();
        using var subSdk = CreateSdkClient(submitterKey).Provider;
        var subClient = subSdk.GetRequiredService<EmployeeCenterApiClient>();

        // 1. Future expense time is rejected with Code.InvalidInput.
        var futureEx = await Assert.ThrowsAsync<AiurUnexpectedServerResponseException>(() =>
            subClient.CreateReimbursementAsync(new SaveReimbursementRequest
            {
                ExpenseTime = DateTime.UtcNow.AddDays(5),
                Purpose = "Future flight",
                Amount = 500m,
                Category = "Travel"
            }));
        Assert.AreEqual(Code.InvalidInput, futureEx.Response.Code);

        // 2. Submitter creates Draft with local invoice upload via CLI.
        var receiptFile = Path.Combine(_tempDir, "flight-receipt.pdf");
        await File.WriteAllBytesAsync(receiptFile, Encoding.UTF8.GetBytes("%PDF-1.4\nReceipt\n"));
        var expenseDate = DateTime.UtcNow.AddDays(-2).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        var draftRes = await EmplCommandApp.Create(subEnv).TestRunAsync([
            "reimbursement", "create",
            "--expense-time", expenseDate,
            "--purpose", "Client Onsite Flight",
            "--amount", "200.50",
            "--category", "Travel",
            "--currency", "CNY",
            "--invoice-file", receiptFile,
            "--draft",
            "--json"
        ]);
        Assert.AreEqual(0, draftRes.ProgramReturn, draftRes.StdErr);
        var draftObj = JObject.Parse(draftRes.StdOut)["reimbursement"]!;
        var claimId = draftObj.Value<int>("id");
        Assert.AreEqual("Draft", draftObj.Value<string>("status"));
        StringAssert.StartsWith(draftObj.Value<string>("invoicePath")!, "reimbursement/");
        StringAssert.Contains(draftObj.Value<string>("invoiceUrl")!, "/download-private/");

        // 3. Edit Draft -> still Draft, then submit (--draft false) -> Applying.
        var editDraftRes = await EmplCommandApp.Create(subEnv).TestRunAsync([
            "reimbursement", "update",
            "--id", claimId.ToString(CultureInfo.InvariantCulture),
            "--amount", "250.00",
            "--draft", "true",
            "--json"
        ]);
        Assert.AreEqual(0, editDraftRes.ProgramReturn, editDraftRes.StdErr);
        Assert.AreEqual("Draft", JObject.Parse(editDraftRes.StdOut)["reimbursement"]!.Value<string>("status"));
        Assert.AreEqual(250m, JObject.Parse(editDraftRes.StdOut)["reimbursement"]!.Value<decimal>("amount"));

        var submitDraftRes = await EmplCommandApp.Create(subEnv).TestRunAsync([
            "reimbursement", "update",
            "--id", claimId.ToString(CultureInfo.InvariantCulture),
            "--draft", "false",
            "--json"
        ]);
        Assert.AreEqual(0, submitDraftRes.ProgramReturn, submitDraftRes.StdErr);
        Assert.AreEqual("Applying", JObject.Parse(submitDraftRes.StdOut)["reimbursement"]!.Value<string>("status"));

        // 4. Draft delete & Applying revoke flows.
        var throwawayDraft = (await subClient.CreateReimbursementAsync(new SaveReimbursementRequest
        {
            ExpenseTime = DateTime.UtcNow.AddDays(-1),
            Purpose = "Temp draft",
            Amount = 50m,
            Category = "Meals",
            SaveAsDraft = true
        })).Reimbursement;
        var delDraftRes = await EmplCommandApp.Create(subEnv).TestRunAsync([
            "reimbursement", "delete", "--id", throwawayDraft.Id.ToString(CultureInfo.InvariantCulture)
        ]);
        Assert.AreEqual(0, delDraftRes.ProgramReturn, delDraftRes.StdErr);

        var revokableClaim = (await subClient.CreateReimbursementAsync(new SaveReimbursementRequest
        {
            ExpenseTime = DateTime.UtcNow.AddDays(-1),
            Purpose = "Cancelable dinner",
            Amount = 88m,
            Category = "Meals",
            SaveAsDraft = false
        })).Reimbursement;
        var revokeRes = await EmplCommandApp.Create(subEnv).TestRunAsync([
            "reimbursement", "revoke", "--id", revokableClaim.Id.ToString(CultureInfo.InvariantCulture), "--json"
        ]);
        Assert.AreEqual(0, revokeRes.ProgramReturn, revokeRes.StdErr);
        Assert.AreEqual("Revoked", JObject.Parse(revokeRes.StdOut)["reimbursement"]!.Value<string>("status"));

        // 5. Submitter cannot access manage or approval endpoints.
        await Assert.ThrowsAsync<AiurUnexpectedServerResponseException>(() => subClient.ManageReimbursementsAsync());
        await Assert.ThrowsAsync<AiurUnexpectedServerResponseException>(() => subClient.AcknowledgeReimbursementAsync(claimId));

        // 6. Admin manages -> acknowledges -> reimburses submitter's claim.
        var manageRes = await EmplCommandApp.Create(adminEnv).TestRunAsync(["reimbursement", "manage", "--json"]);
        Assert.AreEqual(0, manageRes.ProgramReturn, manageRes.StdErr);
        var pendingEntry = JObject.Parse(manageRes.StdOut)["pending"]!.Single(r => r.Value<int>("id") == claimId);
        Assert.IsTrue(pendingEntry.Value<bool>("canApprove"));

        var ackRes = await EmplCommandApp.Create(adminEnv).TestRunAsync([
            "reimbursement", "acknowledge", "--id", claimId.ToString(CultureInfo.InvariantCulture), "--json"
        ]);
        Assert.AreEqual(0, ackRes.ProgramReturn, ackRes.StdErr);
        Assert.AreEqual("Acknowledged", JObject.Parse(ackRes.StdOut)["reimbursement"]!.Value<string>("status"));

        var payRes = await EmplCommandApp.Create(adminEnv).TestRunAsync([
            "reimbursement", "reimburse",
            "--id", claimId.ToString(CultureInfo.InvariantCulture),
            "--comment", "Paid via wire #8821",
            "--json"
        ]);
        Assert.AreEqual(0, payRes.ProgramReturn, payRes.StdErr);
        var paidObj = JObject.Parse(payRes.StdOut)["reimbursement"]!;
        Assert.AreEqual("Reimbursed", paidObj.Value<string>("status"));
        Assert.AreEqual("Paid via wire #8821", paidObj.Value<string>("comment"));

        // 7. Reject workflow.
        var rejectTarget = (await subClient.CreateReimbursementAsync(new SaveReimbursementRequest
        {
            ExpenseTime = DateTime.UtcNow.AddDays(-1),
            Purpose = "Unapproved software",
            Amount = 300m,
            Category = "Software",
            SaveAsDraft = false
        })).Reimbursement;
        var rejectRes = await EmplCommandApp.Create(adminEnv).TestRunAsync([
            "reimbursement", "reject",
            "--id", rejectTarget.Id.ToString(CultureInfo.InvariantCulture),
            "--comment", "Missing itemized invoice",
            "--json"
        ]);
        Assert.AreEqual(0, rejectRes.ProgramReturn, rejectRes.StdErr);
        Assert.AreEqual("Rejected", JObject.Parse(rejectRes.StdOut)["reimbursement"]!.Value<string>("status"));

        // 8. Self-approval security invariant: admin cannot acknowledge, reimburse, or reject own claim.
        var selfClaim = (await adminClient.CreateReimbursementAsync(new SaveReimbursementRequest
        {
            ExpenseTime = DateTime.UtcNow.AddDays(-1),
            Purpose = "Admin own expense",
            Amount = 120m,
            Category = "Travel",
            SaveAsDraft = false
        })).Reimbursement;

        var selfAck = await Assert.ThrowsAsync<AiurUnexpectedServerResponseException>(() =>
            adminClient.AcknowledgeReimbursementAsync(selfClaim.Id));
        Assert.AreEqual(Code.InvalidInput, selfAck.Response.Code);

        var selfPay = await Assert.ThrowsAsync<AiurUnexpectedServerResponseException>(() =>
            adminClient.ReimburseAsync(selfClaim.Id, "Trying self-approval"));
        Assert.AreEqual(Code.InvalidInput, selfPay.Response.Code);

        var selfReject = await Assert.ThrowsAsync<AiurUnexpectedServerResponseException>(() =>
            adminClient.RejectReimbursementAsync(selfClaim.Id, "Trying self-rejection"));
        Assert.AreEqual(Code.InvalidInput, selfReject.Response.Code);

        // Verify `mine --status Reimbursed` works cleanly.
        var mineFiltered = await EmplCommandApp.Create(subEnv).TestRunAsync([
            "reimbursement", "mine", "--status", "Reimbursed", "--json"
        ]);
        Assert.AreEqual(0, mineFiltered.ProgramReturn, mineFiltered.StdErr);
        var filteredItems = JObject.Parse(mineFiltered.StdOut)["reimbursements"]!;
        Assert.AreEqual(1, filteredItems.Count());
        Assert.AreEqual(claimId, filteredItems[0]!.Value<int>("id"));
    }

    [TestMethod]
    public async Task LedgerWriteOperationsEmitStructuredAuditLogsWithOperatorAndTimestamp()
    {
        await LoginAsAdmin();
        var adminKey = await CreateCurrentUserApiKeyAsync("Admin Entity Seed Key");
        using var adminSdk = CreateSdkClient(adminKey).Provider;
        var adminClient = adminSdk.GetRequiredService<EmployeeCenterApiClient>();

        var entity = (await adminClient.CreateCompanyEntityAsync(new SaveCompanyEntityRequest
        {
            CompanyName = "Audit Log Ledger Corp",
            EntityCode = "LEDGER-AUDIT-001",
            BaseCurrency = "HKD",
            CreateLedger = true
        })).Entity;

        var (operatorUserId, operatorEmail, operatorKey) = await RegisterUserWithApiKeyAsync(
            "Finance Audit Operator Key",
            AppPermissionNames.CanManageLedger);

        int operatorApiKeyId;
        string operatorUserName;
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var keyRecord = await db.PersonalApiKeys.SingleAsync(k => k.UserId == operatorUserId && k.Name == "Finance Audit Operator Key");
            operatorApiKeyId = keyRecord.Id;
            var userRecord = await db.Users.SingleAsync(u => u.Id == operatorUserId);
            operatorUserName = userRecord.UserName ?? operatorEmail;
        }

        var logProvider = new CaptureLoggerProvider();
        Server!.Services.GetRequiredService<ILoggerFactory>().AddProvider(logProvider);

        using var operatorSdk = CreateSdkClient(operatorKey).Provider;
        var operatorClient = operatorSdk.GetRequiredService<EmployeeCenterApiClient>();

        var beforeUtc = DateTime.UtcNow.AddSeconds(-1);

        // Read-only calls should not produce write audit entries.
        await operatorClient.ListLedgerAccountsAsync(entity.Id);
        await operatorClient.ListLedgerTransactionsAsync(entity.Id);

        // 1. CreateAccount x2
        var bankAccount = (await operatorClient.CreateLedgerAccountAsync(entity.Id, new SaveLedgerAccountRequest
        {
            AccountName = "Audit Bank HKD",
            AccountType = "Asset",
            Currency = "HKD",
            ShowInDashboard = true
        })).Account;

        var expenseAccount = (await operatorClient.CreateLedgerAccountAsync(entity.Id, new SaveLedgerAccountRequest
        {
            AccountName = "Audit Cloud Expense",
            AccountType = "Expense",
            Currency = "USD",
            ShowInDashboard = true
        })).Account;

        // Failed write should not emit an audit entry.
        await Assert.ThrowsAsync<AiurUnexpectedServerResponseException>(() =>
            operatorClient.CreateLedgerAccountAsync(entity.Id, new SaveLedgerAccountRequest
            {
                AccountName = "Invalid Type Account",
                AccountType = "NotAType",
                Currency = "HKD"
            }));

        // 2. UpdateAccount
        await operatorClient.UpdateLedgerAccountAsync(expenseAccount.Id, new SaveLedgerAccountRequest
        {
            AccountName = "Audit Cloud Expense Updated",
            AccountType = "Expense",
            Currency = "USD",
            ShowInDashboard = false,
            IsArchived = true
        });

        // 3. CreateTransaction
        var txTime = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        var createdTx = (await operatorClient.CreateLedgerTransactionAsync(entity.Id, new SaveLedgerTransactionRequest
        {
            Description = "Audit test cloud charge",
            SourceAccountId = bankAccount.Id,
            DestinationAccountId = expenseAccount.Id,
            Amount = 780.00m,
            ExchangeRate = 0.1282m,
            TransactionTime = txTime
        })).Transaction;

        // 4. UpdateTransaction
        await operatorClient.UpdateLedgerTransactionAsync(createdTx.Id, new SaveLedgerTransactionRequest
        {
            Description = "Audit test cloud charge adjusted",
            SourceAccountId = bankAccount.Id,
            DestinationAccountId = expenseAccount.Id,
            Amount = 785.50m,
            ExchangeRate = 0.1282m,
            TransactionTime = txTime
        });

        // 5. DeleteTransaction (+ failed delete on missing ID)
        await operatorClient.DeleteLedgerTransactionAsync(createdTx.Id);
        await Assert.ThrowsAsync<AiurUnexpectedServerResponseException>(() =>
            operatorClient.DeleteLedgerTransactionAsync(createdTx.Id));

        var afterUtc = DateTime.UtcNow.AddSeconds(1);

        var ledgerCategory = typeof(LedgerApiController).FullName!;
        var auditEntries = logProvider.Entries
            .Where(e => e.Category == ledgerCategory && e.Message.StartsWith("Ledger API audit:", StringComparison.Ordinal))
            .ToList();

        Assert.AreEqual(6, auditEntries.Count, string.Join(Environment.NewLine, auditEntries.Select(e => e.Message)));
        Assert.IsTrue(auditEntries.All(e => e.Level == LogLevel.Information));

        void AssertCommonAuditProperties(CapturedLogEntry entry, string expectedAction, int expectedEntityId)
        {
            Assert.AreEqual(expectedAction, entry.Properties["Action"]);
            Assert.AreEqual(expectedEntityId, entry.Properties["EntityId"]);
            Assert.AreEqual(operatorUserName, entry.Properties["UserName"]);
            Assert.AreEqual(operatorUserId, entry.Properties["UserId"]);
            Assert.AreEqual(operatorApiKeyId, entry.Properties["ApiKeyId"]);
            var loggedUtc = (DateTime)entry.Properties["TimestampUtc"]!;
            Assert.AreEqual(DateTimeKind.Utc, loggedUtc.Kind);
            Assert.IsTrue(loggedUtc >= beforeUtc && loggedUtc <= afterUtc, $"Logged UTC {loggedUtc:O} outside [{beforeUtc:O}, {afterUtc:O}]");
            StringAssert.Contains(entry.Message, operatorUserName);
            StringAssert.Contains(entry.Message, operatorUserId);
            StringAssert.Contains(entry.Message, $"ApiKeyId: {operatorApiKeyId}");
        }

        AssertCommonAuditProperties(auditEntries[0], "CreateAccount", entity.Id);
        Assert.AreEqual(bankAccount.Id, auditEntries[0].Properties["AccountId"]);

        AssertCommonAuditProperties(auditEntries[1], "CreateAccount", entity.Id);
        Assert.AreEqual(expenseAccount.Id, auditEntries[1].Properties["AccountId"]);

        AssertCommonAuditProperties(auditEntries[2], "UpdateAccount", entity.Id);
        Assert.AreEqual(expenseAccount.Id, auditEntries[2].Properties["AccountId"]);
        Assert.AreEqual(true, auditEntries[2].Properties["IsArchived"]);

        AssertCommonAuditProperties(auditEntries[3], "CreateTransaction", entity.Id);
        Assert.AreEqual(createdTx.Id, auditEntries[3].Properties["TransactionId"]);
        Assert.AreEqual(780.00m, auditEntries[3].Properties["Amount"]);

        AssertCommonAuditProperties(auditEntries[4], "UpdateTransaction", entity.Id);
        Assert.AreEqual(createdTx.Id, auditEntries[4].Properties["TransactionId"]);
        Assert.AreEqual(785.50m, auditEntries[4].Properties["Amount"]);

        AssertCommonAuditProperties(auditEntries[5], "DeleteTransaction", entity.Id);
        Assert.AreEqual(createdTx.Id, auditEntries[5].Properties["TransactionId"]);
        Assert.AreEqual(785.50m, auditEntries[5].Properties["Amount"]);

        // Calling HttpContext.AuthenticateAsync for audit context must reuse the cached ticket and never double-count API key uses.
        // Total authenticated calls made above: 2 reads + 2 create accounts + 1 invalid create + 1 update account + 1 create tx + 1 update tx + 1 delete tx + 1 missing delete = 10.
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var keyRecord = await db.PersonalApiKeys.AsNoTracking().SingleAsync(k => k.Id == operatorApiKeyId);
            Assert.AreEqual(10, keyRecord.TotalUses);
        }
    }

    private sealed record CapturedLogEntry(
        string Category,
        LogLevel Level,
        string Message,
        IReadOnlyDictionary<string, object?> Properties);

    private sealed class CaptureLoggerProvider : ILoggerProvider
    {
        public ConcurrentQueue<CapturedLogEntry> Entries { get; } = new();

        public ILogger CreateLogger(string categoryName) => new CaptureLogger(categoryName, Entries);

        public void Dispose()
        {
        }

        private sealed class CaptureLogger(string categoryName, ConcurrentQueue<CapturedLogEntry> entries) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(
                LogLevel logLevel,
                EventId eventId,
                TState state,
                Exception? exception,
                Func<TState, Exception?, string> formatter)
            {
                var props = new Dictionary<string, object?>(StringComparer.Ordinal);
                if (state is IEnumerable<KeyValuePair<string, object?>> kvps)
                {
                    foreach (var kv in kvps)
                    {
                        props[kv.Key] = kv.Value;
                    }
                }

                entries.Enqueue(new CapturedLogEntry(categoryName, logLevel, formatter(state, exception), props));
            }
        }
    }

    private sealed class StaticTokenProvider(string key) : IEmployeeCenterAccessTokenProvider
    {
        public ValueTask<string?> GetAccessTokenAsync(CancellationToken cancellationToken = default) =>
            ValueTask.FromResult<string?>(key);
    }
}
