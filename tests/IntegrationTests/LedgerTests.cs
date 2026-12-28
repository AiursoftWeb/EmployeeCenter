using Aiursoft.EmployeeCenter.Models.LedgerViewModels;

namespace Aiursoft.EmployeeCenter.Tests.IntegrationTests;

[TestClass]
public class LedgerTests : TestBase
{
    [TestMethod]
    public async Task TestLedgerFlow()
    {
        // 1. Setup - Create an entity
        int entityId;
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var entity = new CompanyEntity
            {
                CompanyName = "Test Entity",
                EntityCode = "TE001",
                BaseCurrency = "HKD",
                CreateLedger = true
            };
            db.CompanyEntities.Add(entity);
            await db.SaveChangesAsync();
            entityId = entity.Id;
        }

        // 2. Login as Admin
        await LoginAsAdmin();

        // 3. Create Accounts
        var createAccountResponse = await PostForm("/Ledger/CreateAccount", new Dictionary<string, string>
        {
            { "EntityId", entityId.ToString() },
            { "AccountName", "Bank" },
            { "AccountType", FinanceAccountType.Asset.ToString() },
            { "Currency", "HKD" }
        });
        AssertRedirect(createAccountResponse, "/Ledger/Accounts/" + entityId);

        var createAccountResponse2 = await PostForm("/Ledger/CreateAccount", new Dictionary<string, string>
        {
            { "EntityId", entityId.ToString() },
            { "AccountName", "Capital" },
            { "AccountType", FinanceAccountType.Equity.ToString() },
            { "Currency", "HKD" }
        });
        AssertRedirect(createAccountResponse2, "/Ledger/Accounts/" + entityId);

        int bankId, capitalId;
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            bankId = db.FinanceAccounts.First(a => a.AccountName == "Bank").Id;
            capitalId = db.FinanceAccounts.First(a => a.AccountName == "Capital").Id;
        }

        // 4. Create Transaction (Injection)
        var createTransactionResponse = await PostForm("/Ledger/CreateTransaction", new Dictionary<string, string>
        {
            { "EntityId", entityId.ToString() },
            { "Description", "Initial Capital" },
            { "Notes", "Director contribution\n<script>unsafe</script>" },
            { "SourceAccountId", capitalId.ToString() },
            { "DestinationAccountId", bankId.ToString() },
            { "Amount", "10000" },
            { "ExchangeRate", "1" },
            { "TransactionTime", DateTime.UtcNow.ToString("O") }
        });
        AssertRedirect(createTransactionResponse, "/Ledger/Dashboard/" + entityId);

        var listResponse = await Http.GetAsync($"/Ledger/Transactions/{entityId}");
        listResponse.EnsureSuccessStatusCode();
        var listHtml = await listResponse.Content.ReadAsStringAsync();
        Assert.Contains("&lt;script&gt;unsafe&lt;/script&gt;", listHtml);
        Assert.DoesNotContain("<script>unsafe</script>", listHtml);
        Assert.Contains("<details", listHtml);

        // 5. Verify Balance
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();

            Assert.AreEqual("Director contribution\n<script>unsafe</script>", db.Transactions.Single(t => t.SourceAccountId == capitalId && t.DestinationAccountId == bankId && t.Description == "Initial Capital").Notes);

            // Asset: Destination - Source = 10000 - 0 = 10000
            var bankBalance = await GetBalance(db, bankId);
            Assert.AreEqual(10000, bankBalance);

            // Equity: Source - Destination = 10000 - 0 = 10000
            var capitalBalance = await GetBalance(db, capitalId);
            Assert.AreEqual(10000, capitalBalance);
        }

        // 6. Create Expense Transaction
        int expenseAccountId;
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var expenseAccount = new FinanceAccount
            {
                AccountName = "Legal Fee",
                AccountType = FinanceAccountType.Expense,
                CompanyEntityId = entityId,
                Currency = "HKD"
            };
            db.FinanceAccounts.Add(expenseAccount);
            await db.SaveChangesAsync();
            expenseAccountId = expenseAccount.Id;
        }

        var createExpenseResponse = await PostForm("/Ledger/CreateTransaction", new Dictionary<string, string>
        {
            { "EntityId", entityId.ToString() },
            { "Description", "Sleek fee" },
            { "SourceAccountId", bankId.ToString() },
            { "DestinationAccountId", expenseAccountId.ToString() },
            { "Amount", "3000" },
            { "ExchangeRate", "1" },
            { "TransactionTime", DateTime.UtcNow.ToString("O") }
        });
        AssertRedirect(createExpenseResponse, "/Ledger/Dashboard/" + entityId);

        // 7. Verify Final Balances
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();

            // Bank: 10000 - 3000 = 7000
            Assert.AreEqual(7000, await GetBalance(db, bankId));

            // Expense: 3000 - 0 = 3000
            Assert.AreEqual(3000, await GetBalance(db, expenseAccountId));
        }

        // 8. Edit Transaction
        int transactionId;
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            transactionId = db.Transactions.First(t => t.Description == "Sleek fee").Id;
        }

        var editTransactionResponse = await PostForm("/Ledger/EditTransaction", new Dictionary<string, string>
        {
            { "EntityId", entityId.ToString() },
            { "TransactionId", transactionId.ToString() },
            { "Description", "Sleek fee updated" },
            { "Notes", "Prepaid secretary service\nAwaiting card settlement" },
            { "SourceAccountId", bankId.ToString() },
            { "DestinationAccountId", expenseAccountId.ToString() },
            { "Amount", "4000" },
            { "ExchangeRate", "1" },
            { "TransactionTime", DateTime.UtcNow.AddDays(-1).ToString("O") }
        });
        AssertRedirect(editTransactionResponse, "/Ledger/Dashboard/" + entityId);

        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var transaction = await db.Transactions.FindAsync(transactionId);
            Assert.AreEqual("Sleek fee updated", transaction!.Description);
            Assert.AreEqual("Prepaid secretary service\nAwaiting card settlement", transaction.Notes);
            Assert.AreEqual(4000, transaction.Amount);

            // Bank: 10000 - 4000 = 6000
            Assert.AreEqual(6000, await GetBalance(db, bankId));
        }

        var editPage = await Http.GetAsync($"/Ledger/EditTransaction/{transactionId}?entityId={entityId}");
        editPage.EnsureSuccessStatusCode();
        Assert.Contains("Prepaid secretary service", await editPage.Content.ReadAsStringAsync());

        var clearNotes = new Dictionary<string, string>
        {
            { "EntityId", entityId.ToString() },
            { "TransactionId", transactionId.ToString() },
            { "Description", "Sleek fee updated" },
            { "Notes", new string('n', 4001) },
            { "SourceAccountId", bankId.ToString() },
            { "DestinationAccountId", expenseAccountId.ToString() },
            { "Amount", "4000" },
            { "ExchangeRate", "1" },
            { "TransactionTime", DateTime.UtcNow.ToString("O") }
        };
        var invalidNotesResponse = await PostForm("/Ledger/EditTransaction", clearNotes);
        Assert.AreEqual(HttpStatusCode.OK, invalidNotesResponse.StatusCode);
        using (var scope = Server.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            Assert.AreEqual("Prepaid secretary service\nAwaiting card settlement", (await db.Transactions.FindAsync(transactionId))!.Notes);
        }

        clearNotes["Notes"] = string.Empty;
        AssertRedirect(await PostForm("/Ledger/EditTransaction", clearNotes), "/Ledger/Dashboard/" + entityId);
        using (var scope = Server.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            Assert.IsNull((await db.Transactions.FindAsync(transactionId))!.Notes);
            Assert.AreEqual(6000, await GetBalance(db, bankId));
        }

        // 9. Delete Transaction
        var deleteTransactionResponse = await PostForm("/Ledger/DeleteTransaction", new Dictionary<string, string>
        {
            { "id", transactionId.ToString() },
            { "entityId", entityId.ToString() }
        });
        AssertRedirect(deleteTransactionResponse, "/Ledger/Dashboard/" + entityId);

        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var transaction = await db.Transactions.FindAsync(transactionId);
            Assert.IsNull(transaction);

            // Bank: 10000 - 0 = 10000 (since only one transaction remains)
            Assert.AreEqual(10000, await GetBalance(db, bankId));
        }
    }

    [TestMethod]
    public async Task TestTransactionMaterials()
    {
        // 1. Setup - Create an entity and accounts
        int entityId;
        int bankId, capitalId;
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var entity = new CompanyEntity
            {
                CompanyName = "Materials Test Entity",
                EntityCode = "MTE01",
                BaseCurrency = "USD",
                CreateLedger = true
            };
            db.CompanyEntities.Add(entity);
            await db.SaveChangesAsync();
            entityId = entity.Id;

            var bank = new FinanceAccount { AccountName = "Bank", AccountType = FinanceAccountType.Asset, CompanyEntityId = entityId, Currency = "USD", ShowInDashboard = true };
            var capital = new FinanceAccount { AccountName = "Capital", AccountType = FinanceAccountType.Equity, CompanyEntityId = entityId, Currency = "USD", ShowInDashboard = true };
            db.FinanceAccounts.AddRange(bank, capital);
            await db.SaveChangesAsync();
            bankId = bank.Id;
            capitalId = capital.Id;
        }

        // 2. Login
        await LoginAsAdmin();

        // 3. Create Transaction with Materials
        var createTransactionResponse = await PostForm("/Ledger/CreateTransaction", new Dictionary<string, string>
        {
            { "EntityId", entityId.ToString() },
            { "Description", "Transaction with materials" },
            { "SourceAccountId", capitalId.ToString() },
            { "DestinationAccountId", bankId.ToString() },
            { "Amount", "100" },
            { "ExchangeRate", "1" },
            { "InvoicePath", "vault/invoices/test.pdf" },
            { "MT103Path", "vault/mt103/test.pdf" },
            { "PaymentVoucherPath", "vault/vouchers/test.pdf" },
            { "TransactionTime", DateTime.UtcNow.ToString("O") }
        });
        AssertRedirect(createTransactionResponse, "/Ledger/Dashboard/" + entityId);

        // 4. Verify in DB
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var transaction = await db.Transactions.FirstOrDefaultAsync(t => t.Description == "Transaction with materials");
            Assert.IsNotNull(transaction);
            Assert.AreEqual("vault/invoices/test.pdf", transaction.InvoicePath);
            Assert.AreEqual("vault/mt103/test.pdf", transaction.MT103Path);
            Assert.AreEqual("vault/vouchers/test.pdf", transaction.PaymentVoucherPath);
        }

        // 5. Verify in Dashboard View
        var dashboardResponse = await Http.GetAsync($"/Ledger/Dashboard/{entityId}");
        var dashboardContent = await dashboardResponse.Content.ReadAsStringAsync();
        Assert.Contains("fa-file-invoice", dashboardContent);
        Assert.Contains("fa-file-contract", dashboardContent);
        Assert.Contains("fa-receipt", dashboardContent);

        // 6. Verify in Transactions View
        var transactionsResponse = await Http.GetAsync($"/Ledger/Transactions/{entityId}");
        var transactionsContent = await transactionsResponse.Content.ReadAsStringAsync();
        Assert.Contains("fa-file-invoice", transactionsContent);
        Assert.Contains("fa-file-contract", transactionsContent);
        Assert.Contains("fa-receipt", transactionsContent);
    }

    [TestMethod]
    public async Task TestAccountEditAndDashboardFiltering()
    {
        // 1. Setup - Create an entity and an account
        int entityId;
        int accountId;
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var entity = new CompanyEntity
            {
                CompanyName = "Filter Test Entity",
                EntityCode = "FTE01",
                BaseCurrency = "USD",
                CreateLedger = true
            };
            db.CompanyEntities.Add(entity);
            await db.SaveChangesAsync();
            entityId = entity.Id;

            var account = new FinanceAccount
            {
                AccountName = "Initial Name",
                AccountType = FinanceAccountType.Asset,
                CompanyEntityId = entityId,
                Currency = "USD",
                ShowInDashboard = true
            };
            db.FinanceAccounts.Add(account);
            await db.SaveChangesAsync();
            accountId = account.Id;
        }

        // 2. Login
        await LoginAsAdmin();

        // 3. Edit Account - Rename and Hide from Dashboard
        var editAccountResponse = await PostForm("/Ledger/EditAccount", new Dictionary<string, string>
        {
            { "Id", accountId.ToString() },
            { "EntityId", entityId.ToString() },
            { "AccountName", "Updated Name" },
            { "AccountType", FinanceAccountType.Liability.ToString() },
            { "Currency", "EUR" },
            { "ShowInDashboard", "false" },
            { "IsArchived", "false" }
        });
        AssertRedirect(editAccountResponse, "/Ledger/Accounts/" + entityId);

        // 4. Verify in DB
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var account = await db.FinanceAccounts.FindAsync(accountId);
            Assert.IsNotNull(account);
            Assert.AreEqual("Updated Name", account.AccountName);
            Assert.AreEqual(FinanceAccountType.Liability, account.AccountType);
            Assert.AreEqual("EUR", account.Currency);
            Assert.IsFalse(account.ShowInDashboard);
        }

        // 5. Verify Dashboard page loads successfully
        var dashboardResponse = await Http.GetAsync("/Ledger/Dashboard/" + entityId);
        dashboardResponse.EnsureSuccessStatusCode();

        // 5b. Verify DashboardSummaryApi does not include the hidden account
        var summaryResponse = await Http.GetAsync($"/Ledger/DashboardSummaryApi?id={entityId}");
        var summaryContent = await summaryResponse.Content.ReadAsStringAsync();
        Assert.DoesNotContain("Updated Name", summaryContent, "Hidden account should not be in dashboard summary API.");

        // 6. Show it again
        await PostForm("/Ledger/EditAccount", new Dictionary<string, string>
        {
            { "Id", accountId.ToString() },
            { "EntityId", entityId.ToString() },
            { "AccountName", "Updated Name" },
            { "AccountType", FinanceAccountType.Liability.ToString() },
            { "Currency", "EUR" },
            { "ShowInDashboard", "true" },
            { "IsArchived", "false" }
        });

        // 7. Verify DashboardSummaryApi now includes the account
        var summaryResponse2 = await Http.GetAsync($"/Ledger/DashboardSummaryApi?id={entityId}");
        var summaryContent2 = await summaryResponse2.Content.ReadAsStringAsync();
        Assert.Contains("Updated Name", summaryContent2, "Visible account should be in dashboard summary API.");
    }

    [TestMethod]
    public async Task TestDashboardFilteredView()
    {
        // 1. Setup - Create an entity and two accounts
        int entityId;
        int accountAId, accountBId;
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var entity = new CompanyEntity
            {
                CompanyName = "Filtered Dashboard Entity",
                EntityCode = "FDE01",
                BaseCurrency = "USD",
                CreateLedger = true
            };
            db.CompanyEntities.Add(entity);
            await db.SaveChangesAsync();
            entityId = entity.Id;

            var accountA = new FinanceAccount { AccountName = "Account A", AccountType = FinanceAccountType.Asset, CompanyEntityId = entityId, Currency = "USD", ShowInDashboard = true };
            var accountB = new FinanceAccount { AccountName = "Account B", AccountType = FinanceAccountType.Asset, CompanyEntityId = entityId, Currency = "USD", ShowInDashboard = true };
            db.FinanceAccounts.AddRange(accountA, accountB);
            await db.SaveChangesAsync();
            accountAId = accountA.Id;
            accountBId = accountB.Id;

            // Transaction for Account A
            db.Transactions.Add(new Transaction { Description = "Transaction A", Notes = "Card settlement pending", SourceAccountId = accountBId, DestinationAccountId = accountAId, Amount = 100, ExchangeRate = 1, TransactionTime = DateTime.UtcNow });
            // Transaction for Account B only (not A)
            db.Transactions.Add(new Transaction { Description = "Transaction B Only", SourceAccountId = accountBId, DestinationAccountId = accountBId, Amount = 50, ExchangeRate = 1, TransactionTime = DateTime.UtcNow });
            await db.SaveChangesAsync();
        }

        // 2. Login
        await LoginAsAdmin();

        // 3. View Main Dashboard (page loads successfully)
        var dashboardResponse = await Http.GetAsync($"/Ledger/Dashboard/{entityId}");
        dashboardResponse.EnsureSuccessStatusCode();

        // 3b. Verify Summary API contains both accounts
        var summaryResponse = await Http.GetAsync($"/Ledger/DashboardSummaryApi?id={entityId}");
        var summaryContent = await summaryResponse.Content.ReadAsStringAsync();
        Assert.Contains("Account A", summaryContent);
        Assert.Contains("Account B", summaryContent);

        // 3c. Verify Transactions API contains Transaction A
        var txResponse = await Http.GetAsync($"/Ledger/DashboardTransactionsApi?id={entityId}");
        var txContent = await txResponse.Content.ReadAsStringAsync();
        Assert.Contains("Transaction A", txContent);
        Assert.Contains("Card settlement pending", txContent);

        // 4. View Filtered Dashboard for Account A
        var filteredResponse = await Http.GetAsync($"/Ledger/Dashboard/{entityId}?accountId={accountAId}");
        var filteredContent = await filteredResponse.Content.ReadAsStringAsync();

        // Should contain account name in the filtered view header
        Assert.Contains("Account A - Dashboard", filteredContent);

        // 4b. Verify Transactions API for filtered account contains Transaction A
        var filteredTxResponse = await Http.GetAsync($"/Ledger/DashboardTransactionsApi?id={entityId}&accountId={accountAId}");
        var filteredTxContent = await filteredTxResponse.Content.ReadAsStringAsync();
        Assert.Contains("Transaction A", filteredTxContent);

        // Should NOT contain Transaction B Only (it doesn't involve Account A)
        Assert.DoesNotContain("Transaction B Only", filteredTxContent);
    }

    [TestMethod]
    public async Task TestLedgerIndexFiltering()
    {
        // 1. Setup - Create two entities, one with CreateLedger = true, one with false
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            db.CompanyEntities.AddRange(
                new CompanyEntity
                {
                    CompanyName = "Show In Ledger",
                    EntityCode = "SIL01",
                    CreateLedger = true
                },
                new CompanyEntity
                {
                    CompanyName = "Hide From Ledger",
                    EntityCode = "HFL01",
                    CreateLedger = false
                }
            );
            await db.SaveChangesAsync();
        }

        // 2. Login as Admin
        await LoginAsAdmin();

        // 3. View Ledger Index
        var response = await Http.GetAsync("/Ledger/Index");
        var content = await response.Content.ReadAsStringAsync();

        // 4. Verify
        Assert.Contains("Show In Ledger", content);
        Assert.DoesNotContain("Hide From Ledger", content);
    }

    private async Task<decimal> GetBalance(EmployeeCenterDbContext db, int accountId)
    {
        var account = await db.FinanceAccounts.FindAsync(accountId);
        var sourceSum = await db.Transactions
            .Where(t => t.SourceAccountId == accountId)
            .SumAsync(t => (decimal?)t.Amount) ?? 0;

        var destinationSum = await db.Transactions
            .Where(t => t.DestinationAccountId == accountId)
            .SumAsync(t => (decimal?)t.Amount * t.ExchangeRate) ?? 0;

        return account!.AccountType switch
        {
            FinanceAccountType.Asset or FinanceAccountType.Expense => destinationSum - sourceSum,
            FinanceAccountType.Liability or FinanceAccountType.Equity or FinanceAccountType.Income => sourceSum - destinationSum,
            _ => 0
        };
    }

    /// <summary>
    /// Regression test: DashboardAssetTrendApi must not throw 500 when the underlying query
    /// mixes OR navigation conditions (SourceAccount || DestinationAccount) with DateTime
    /// comparisons and Asset/Liability account types in the same Where chain.
    ///
    /// Before the fix, Pomelo MySQL EF Core provider's SqlNullabilityProcessor would crash
    /// with "Unhandled expression MySqlComplexFunctionArgumentExpression" because it
    /// doesn't know how to handle this specific expression tree combination.
    ///
    /// The fix splits the query into two completely separate database queries — one for
    /// transactions where the entity owns the source account, and another for transactions
    /// where the entity owns the destination account (excluding those already captured by
    /// the first query). This eliminates the OR condition on navigation properties entirely,
    /// which avoids the Pomelo SqlNullabilityProcessor bug. AccountType filtering is still
    /// done in-memory in Phase 3 of GetMonthlyAssetTrendAsync.
    /// </summary>
    [TestMethod]
    public async Task DashboardAssetTrendApi_WithAssetAndLiabilityTransactions_ReturnsValidTrendData()
    {
        // 1. Setup: Create entity with CreateLedger = true and Asset/Liability accounts
        int entityId;
        int assetAccountId, liabilityAccountId, equityAccountId;
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var entity = new CompanyEntity
            {
                CompanyName = "AssetTrend Test Entity",
                EntityCode = "ATT01",
                BaseCurrency = "USD",
                CreateLedger = true
            };
            db.CompanyEntities.Add(entity);
            await db.SaveChangesAsync();
            entityId = entity.Id;

            // Asset account (source of truth for initial balance)
            var assetAccount = new FinanceAccount
            {
                CompanyEntityId = entityId,
                AccountName = "Cash",
                AccountType = FinanceAccountType.Asset,
                Currency = "USD",
                ShowInDashboard = true
            };
            // Liability account
            var liabilityAccount = new FinanceAccount
            {
                CompanyEntityId = entityId,
                AccountName = "Loan Payable",
                AccountType = FinanceAccountType.Liability,
                Currency = "USD",
                ShowInDashboard = true
            };
            // Equity account (for initial capital injection)
            var equityAccount = new FinanceAccount
            {
                CompanyEntityId = entityId,
                AccountName = "Retained Earnings",
                AccountType = FinanceAccountType.Equity,
                Currency = "USD",
                ShowInDashboard = true
            };
            db.FinanceAccounts.AddRange(assetAccount, liabilityAccount, equityAccount);
            await db.SaveChangesAsync();

            assetAccountId = assetAccount.Id;
            liabilityAccountId = liabilityAccount.Id;
            equityAccountId = equityAccount.Id;
        }

        // 2. Login as Admin
        await LoginAsAdmin();

        // 3. Create transactions
        //
        // Transaction 1: Equity -> Asset (initial capital injection, Asset account receives funds)
        // Transaction 2: Asset -> Liability (Asset pays Liability, liability owed increases)
        // Transaction 3: Asset -> Liability (Asset pays Liability again)
        //
        // This exercises the exact OR navigation pattern that previously triggered the bug:
        //   t.SourceAccount!.CompanyEntityId == entityId  OR  t.DestinationAccount!.CompanyEntityId == entityId
        // combined with DateTime range and AccountType filtering.
        var utcNow = DateTime.UtcNow;

        var transaction1 = await PostForm("/Ledger/CreateTransaction", new Dictionary<string, string>
        {
            { "EntityId", entityId.ToString() },
            { "Description", "Initial capital injection" },
            { "SourceAccountId", equityAccountId.ToString() },
            { "DestinationAccountId", assetAccountId.ToString() },
            { "Amount", "5000" },
            { "ExchangeRate", "1" },
            { "TransactionTime", utcNow.AddDays(-5).ToString("O") }
        });
        AssertRedirect(transaction1, $"/Ledger/Dashboard/{entityId}");

        var transaction2 = await PostForm("/Ledger/CreateTransaction", new Dictionary<string, string>
        {
            { "EntityId", entityId.ToString() },
            { "Description", "Asset pays liability" },
            { "SourceAccountId", assetAccountId.ToString() },
            { "DestinationAccountId", liabilityAccountId.ToString() },
            { "Amount", "1000" },
            { "ExchangeRate", "1" },
            { "TransactionTime", utcNow.AddDays(-3).ToString("O") }
        });
        AssertRedirect(transaction2, $"/Ledger/Dashboard/{entityId}");

        var transaction3 = await PostForm("/Ledger/CreateTransaction", new Dictionary<string, string>
        {
            { "EntityId", entityId.ToString() },
            { "Description", "Asset pays liability again" },
            { "SourceAccountId", assetAccountId.ToString() },
            { "DestinationAccountId", liabilityAccountId.ToString() },
            { "Amount", "500" },
            { "ExchangeRate", "1" },
            { "TransactionTime", utcNow.AddDays(-1).ToString("O") }
        });
        AssertRedirect(transaction3, $"/Ledger/Dashboard/{entityId}");

        // 4. Call DashboardAssetTrendApi (this previously threw 500 with the buggy query)
        var apiResponse = await Http.GetAsync($"/Ledger/DashboardAssetTrendApi?id={entityId}&year={utcNow.Year}");

        // 5. Verify the response is 200 OK (regression check for the Pomelo MySQL bug)
        Assert.AreEqual(HttpStatusCode.OK, apiResponse.StatusCode,
            "DashboardAssetTrendApi should return 200 OK; a 500 indicates the Pomelo MySQL SqlNullabilityProcessor bug was not fixed.");

        // 6. Verify the response body is a valid AssetTrendResponse
        var apiContent = await apiResponse.Content.ReadAsStringAsync();
        StringAssert.Contains(apiContent, "Labels", "API response should contain Labels field.");
        StringAssert.Contains(apiContent, "AssetData", "API response should contain AssetData field.");
        StringAssert.Contains(apiContent, "LiabilityData", "API response should contain LiabilityData field.");

        // Deserialize and validate the data structure
        var trend = await apiResponse.Content.ReadFromJsonAsync<AssetTrendResponse>();
        Assert.IsNotNull(trend);
        Assert.AreEqual(13, trend.Labels.Length, "Should have 13 labels (Initial + 12 months).");
        Assert.AreEqual(13, trend.AssetData.Length, "Should have 13 asset data points.");
        Assert.AreEqual(13, trend.LiabilityData.Length, "Should have 13 liability data points.");

        // Initial balance should be 0 (no transactions as of Jan 1 of current year)
        Assert.AreEqual(0, trend.AssetData[0], "Initial asset balance should be 0 before capital injection.");
        Assert.AreEqual(0, trend.LiabilityData[0], "Initial liability balance should be 0.");

        // After capital injection (5000 Asset inflow on equity account), asset should increase.
        // The capital injection transaction (equity -> asset) increases asset balance.
        // Find the data point for the current month.
        var currentMonthIndex = utcNow.Month; // 1-based
        Assert.IsTrue(trend.AssetData[currentMonthIndex].HasValue,
            $"Asset data for month {currentMonthIndex} should have a value after transactions.");
        Assert.IsTrue(trend.LiabilityData[currentMonthIndex].HasValue,
            $"Liability data for month {currentMonthIndex} should have a value after transactions.");
    }

    [TestMethod]
    public async Task DashboardSummaryAndChart_SubtractIncomeAndExpenseReversals()
    {
        int entityId;
        int merchantAssetId, hkdBankId, salesRevenueId, processingFeesId;
        var txTime = DateTime.UtcNow.AddMinutes(-5);

        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var entity = new CompanyEntity
            {
                CompanyName = "Reversal Net Flow Entity",
                EntityCode = "RNFE01",
                BaseCurrency = "USD",
                CreateLedger = true
            };
            db.CompanyEntities.Add(entity);
            await db.SaveChangesAsync();
            entityId = entity.Id;

            var merchantAsset = new FinanceAccount
            {
                CompanyEntityId = entityId,
                AccountName = "Merchant Account",
                AccountType = FinanceAccountType.Asset,
                Currency = "USD",
                ShowInDashboard = true
            };
            var hkdBank = new FinanceAccount
            {
                CompanyEntityId = entityId,
                AccountName = "HKD Bank",
                AccountType = FinanceAccountType.Asset,
                Currency = "HKD",
                ShowInDashboard = true
            };
            var salesRevenue = new FinanceAccount
            {
                CompanyEntityId = entityId,
                AccountName = "Sales Revenue",
                AccountType = FinanceAccountType.Income,
                Currency = "USD",
                ShowInDashboard = true
            };
            var processingFees = new FinanceAccount
            {
                CompanyEntityId = entityId,
                AccountName = "Processing Fees",
                AccountType = FinanceAccountType.Expense,
                Currency = "USD",
                ShowInDashboard = true
            };
            db.FinanceAccounts.AddRange(merchantAsset, hkdBank, salesRevenue, processingFees);
            await db.SaveChangesAsync();

            merchantAssetId = merchantAsset.Id;
            hkdBankId = hkdBank.Id;
            salesRevenueId = salesRevenue.Id;
            processingFeesId = processingFees.Id;

            db.Transactions.AddRange(
                // Gross revenue: 29 + 29 = 58 USD
                new Transaction
                {
                    Description = "Sale #1",
                    SourceAccountId = salesRevenueId,
                    DestinationAccountId = merchantAssetId,
                    Amount = 29m,
                    ExchangeRate = 1m,
                    TransactionTime = txTime
                },
                new Transaction
                {
                    Description = "Sale #2",
                    SourceAccountId = salesRevenueId,
                    DestinationAccountId = merchantAssetId,
                    Amount = 29m,
                    ExchangeRate = 1m,
                    TransactionTime = txTime
                },
                // Same-currency customer refund (Asset -> Income): -29 USD
                new Transaction
                {
                    Description = "Refund #2",
                    SourceAccountId = merchantAssetId,
                    DestinationAccountId = salesRevenueId,
                    Amount = 29m,
                    ExchangeRate = 1m,
                    TransactionTime = txTime
                },
                // Cross-currency customer refund (HKD Asset -> USD Income): 80 HKD * 0.125 = -10 USD
                new Transaction
                {
                    Description = "Cross-currency refund",
                    SourceAccountId = hkdBankId,
                    DestinationAccountId = salesRevenueId,
                    Amount = 80m,
                    ExchangeRate = 0.125m,
                    TransactionTime = txTime
                },
                // Gross expense: 19 USD
                new Transaction
                {
                    Description = "Payment processing fees",
                    SourceAccountId = merchantAssetId,
                    DestinationAccountId = processingFeesId,
                    Amount = 19m,
                    ExchangeRate = 1m,
                    TransactionTime = txTime
                },
                // Expense rebate / reversal (Expense -> Asset): -16.72 USD
                new Transaction
                {
                    Description = "Fee rebate",
                    SourceAccountId = processingFeesId,
                    DestinationAccountId = merchantAssetId,
                    Amount = 16.72m,
                    ExchangeRate = 1m,
                    TransactionTime = txTime
                });
            await db.SaveChangesAsync();
        }

        await LoginAsAdmin();

        // 1. Company-wide summary must match net double-entry Income/Expense balances.
        var summaryResponse = await Http.GetAsync(
            $"/Ledger/DashboardSummaryApi?id={entityId}&year={txTime.Year}&month={txTime.Month}");
        summaryResponse.EnsureSuccessStatusCode();
        var summary = await summaryResponse.Content.ReadFromJsonAsync<DashboardSummaryResponse>();
        Assert.IsNotNull(summary);
        Assert.AreEqual(19m, summary.RevenueForPeriod);
        Assert.AreEqual(19m, summary.TotalInflow);
        Assert.AreEqual(2.28m, summary.ExpensesForPeriod);
        Assert.AreEqual(2.28m, summary.TotalOutflow);
        Assert.AreEqual(16.72m, summary.NetIncomeForPeriod);
        Assert.AreEqual(2.28m, summary.MonthlyBurnRate);

        var revenueAccount = summary.Accounts.Single(a => a.Id == salesRevenueId);
        var expenseAccount = summary.Accounts.Single(a => a.Id == processingFeesId);
        Assert.AreEqual(revenueAccount.Balance, summary.RevenueForPeriod);
        Assert.AreEqual(expenseAccount.Balance, summary.ExpensesForPeriod);

        // 2. Company-wide monthly chart must also reflect net revenue and net expense.
        var chartResponse = await Http.GetAsync($"/Ledger/DashboardChartApi?id={entityId}&year={txTime.Year}");
        chartResponse.EnsureSuccessStatusCode();
        var chart = await chartResponse.Content.ReadFromJsonAsync<DashboardChartResponse>();
        Assert.IsNotNull(chart);
        Assert.AreEqual(19m, chart.InflowData[txTime.Month - 1]);
        Assert.AreEqual(2.28m, chart.OutflowData[txTime.Month - 1]);

        // 3. Single-account summary must continue showing gross inflows/outflows for that account.
        var accountSummaryResponse = await Http.GetAsync(
            $"/Ledger/DashboardSummaryApi?id={entityId}&accountId={merchantAssetId}&year={txTime.Year}&month={txTime.Month}");
        accountSummaryResponse.EnsureSuccessStatusCode();
        var accountSummary = await accountSummaryResponse.Content.ReadFromJsonAsync<DashboardSummaryResponse>();
        Assert.IsNotNull(accountSummary);
        Assert.AreEqual(74.72m, accountSummary.TotalInflow);
        Assert.AreEqual(48m, accountSummary.TotalOutflow);
        Assert.AreEqual(26.72m, accountSummary.FilteredAccountBalance);
    }

    [TestMethod]
    public async Task DashboardSummaryApi_WithMoreThan100Transactions_DoesNotTruncateTotals()
    {
        int entityId;
        int bankId;
        var year = DateTime.UtcNow.Year;
        var baseTime = new DateTime(year, 1, 15, 0, 0, 0, DateTimeKind.Utc);

        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var entity = new CompanyEntity
            {
                CompanyName = "High Volume Ledger Entity",
                EntityCode = "HVLE01",
                BaseCurrency = "USD",
                CreateLedger = true
            };
            db.CompanyEntities.Add(entity);
            await db.SaveChangesAsync();
            entityId = entity.Id;

            var bank = new FinanceAccount
            {
                CompanyEntityId = entityId,
                AccountName = "Main Bank",
                AccountType = FinanceAccountType.Asset,
                Currency = "USD",
                ShowInDashboard = true
            };
            var sales = new FinanceAccount
            {
                CompanyEntityId = entityId,
                AccountName = "Sales",
                AccountType = FinanceAccountType.Income,
                Currency = "USD",
                ShowInDashboard = true
            };
            var ops = new FinanceAccount
            {
                CompanyEntityId = entityId,
                AccountName = "Operations",
                AccountType = FinanceAccountType.Expense,
                Currency = "USD",
                ShowInDashboard = true
            };
            db.FinanceAccounts.AddRange(bank, sales, ops);
            await db.SaveChangesAsync();
            bankId = bank.Id;

            for (var i = 0; i < 105; i++)
            {
                db.Transactions.Add(new Transaction
                {
                    Description = $"Order {i + 1}",
                    SourceAccountId = sales.Id,
                    DestinationAccountId = bankId,
                    Amount = 10m,
                    ExchangeRate = 1m,
                    TransactionTime = baseTime.AddMinutes(i)
                });
                db.Transactions.Add(new Transaction
                {
                    Description = $"Expense {i + 1}",
                    SourceAccountId = bankId,
                    DestinationAccountId = ops.Id,
                    Amount = 2m,
                    ExchangeRate = 1m,
                    TransactionTime = baseTime.AddMinutes(i)
                });
            }

            await db.SaveChangesAsync();
        }

        await LoginAsAdmin();

        var companySummaryResponse = await Http.GetAsync($"/Ledger/DashboardSummaryApi?id={entityId}&year={year}");
        companySummaryResponse.EnsureSuccessStatusCode();
        var companySummary = await companySummaryResponse.Content.ReadFromJsonAsync<DashboardSummaryResponse>();
        Assert.IsNotNull(companySummary);
        Assert.AreEqual(1050m, companySummary.RevenueForPeriod);
        Assert.AreEqual(210m, companySummary.ExpensesForPeriod);
        Assert.AreEqual(840m, companySummary.NetIncomeForPeriod);

        var accountSummaryResponse = await Http.GetAsync(
            $"/Ledger/DashboardSummaryApi?id={entityId}&accountId={bankId}&year={year}");
        accountSummaryResponse.EnsureSuccessStatusCode();
        var accountSummary = await accountSummaryResponse.Content.ReadFromJsonAsync<DashboardSummaryResponse>();
        Assert.IsNotNull(accountSummary);
        Assert.AreEqual(1050m, accountSummary.TotalInflow);
        Assert.AreEqual(210m, accountSummary.TotalOutflow);
    }

    [TestMethod]
    public async Task DashboardCustomDateRange_PassesDatesViaDataAttributesWithoutHtmlEncodedQuotes()
    {
        int entityId;
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var entity = new CompanyEntity
            {
                CompanyName = "HK Custom Range Script Test",
                EntityCode = "HK-RANGE-JS-01",
                BaseCurrency = "HKD",
                CreateLedger = true
            };
            db.CompanyEntities.Add(entity);
            await db.SaveChangesAsync();
            entityId = entity.Id;
        }

        await LoginAsAdmin();

        var response = await Http.GetAsync($"/Ledger/Dashboard/{entityId}?fromDate=2026-01-06&toDate=2027-03-31");
        response.EnsureSuccessStatusCode();
        var html = await response.Content.ReadAsStringAsync();

        Assert.Contains("data-from-date=\"2026-01-06\"", html);
        Assert.Contains("data-to-date=\"2027-03-31\"", html);
        Assert.DoesNotContain("&#x27;2026-01-06&#x27;", html);
        Assert.DoesNotContain("&#x27;2027-03-31&#x27;", html);
    }
}
