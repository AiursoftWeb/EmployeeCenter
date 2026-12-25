using Aiursoft.EmployeeCenter.Authorization;
using Microsoft.AspNetCore.Identity;

namespace Aiursoft.EmployeeCenter.Tests.IntegrationTests;

[TestClass]
public class ReceiptFlowTests : TestBase
{
    [TestMethod]
    public async Task ReceiptLedgerConfirmationAndAllocationFlowWorks()
    {
        int companyId;
        int customerId;
        int bankId;
        int incomeId;
        Guid receivableId;
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var admin = await db.Users.SingleAsync(user => user.UserName == "admin");
            var company = new CompanyEntity { CompanyName = "Receipt Flow Company", EntityCode = $"RFC-{Guid.NewGuid():N}", CustomerCode = $"RC-{Guid.NewGuid():N}", CreateLedger = true, CanOwnProjects = true, CanBeCustomer = true };
            var customer = new Customer { Code = company.CustomerCode, LegalName = "Receipt Flow Customer", CompanyEntity = company };
            var bank = new FinanceAccount { AccountName = "Receipt Bank", AccountType = FinanceAccountType.Asset, CompanyEntity = company, Currency = "CNY" };
            var income = new FinanceAccount { AccountName = "Receipt Income", AccountType = FinanceAccountType.Income, CompanyEntity = company, Currency = "CNY" };
            var project = new Project { Code = $"RP-{Guid.NewGuid():N}"[..20], Name = "Receipt Flow Project", Type = ProjectType.SoftwareDevelopment, Status = ProjectStatus.Active, Customer = customer, OwningCompanyEntity = company, ManagerId = admin.Id };
            var contract = new SalesContract { ContractNo = $"SC-{Guid.NewGuid():N}"[..20], Name = "Receipt Flow Contract", Project = project, SellerCompanyEntity = company, Customer = customer, Currency = "CNY", ContractAmount = 500m, Status = SalesContractStatus.Active };
            var application = new InvoiceApplication { ApplicationNo = $"IA-{Guid.NewGuid():N}"[..20], SalesContract = contract, ApplicantId = admin.Id, ApplicantDisplayName = admin.DisplayName, RequestedAmount = 500m, Currency = "CNY", RequestedInvoiceDate = DateTime.UtcNow.Date, BusinessStatus = InvoiceApplicationBusinessStatus.Issued, ApprovalStatus = InvoiceApplicationApprovalStatus.Approved };
            var invoice = new SalesInvoice { InvoiceNo = $"INV-{Guid.NewGuid():N}", SalesContract = contract, InvoiceApplication = application, SellerCompanyEntity = company, Customer = customer, InvoiceDate = DateTime.UtcNow.Date, DueDate = DateTime.UtcNow.Date.AddDays(30), Currency = "CNY", NetAmount = 500m, TaxAmount = 0, GrossAmount = 500m };
            invoice.Receivable = new Receivable { Project = project, Customer = customer, Currency = "CNY", OriginalAmount = 500m, DueDate = invoice.DueDate };
            db.AddRange(bank, income, invoice);
            await db.SaveChangesAsync();
            companyId = company.Id; customerId = customer.Id; bankId = bank.Id; incomeId = income.Id; receivableId = invoice.Receivable.Id;
        }

        await LoginAsAdmin();
        var create = await PostForm("/Receipts/Create", new Dictionary<string, string>
        {
            ["CompanyEntityId"] = companyId.ToString(), ["CustomerId"] = customerId.ToString(), ["FinanceAccountId"] = bankId.ToString(),
            ["Amount"] = "500", ["Currency"] = "CNY", ["ReceivedAt"] = DateTime.UtcNow.Date.ToString("yyyy-MM-dd"),
            ["BankReference"] = "BANK-RECEIPT-001", ["Description"] = "Customer payment"
        });
        Assert.AreEqual(HttpStatusCode.Found, create.StatusCode);

        Guid receiptId;
        long receiptVersion;
        using (var scope = Server.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var receipt = await db.Receipts.SingleAsync(item => item.BankReference == "BANK-RECEIPT-001");
            receiptId = receipt.Id; receiptVersion = receipt.Version;
        }
        var ledger = await PostForm($"/Receipts/CreateLedgerTransaction/{receiptId}", new Dictionary<string, string> { ["sourceAccountId"] = incomeId.ToString() }, tokenUrl: $"/Receipts/Details/{receiptId}");
        Assert.AreEqual(HttpStatusCode.Found, ledger.StatusCode);
        using (var scope = Server.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            receiptVersion = await db.Receipts.Where(receipt => receipt.Id == receiptId).Select(receipt => receipt.Version).SingleAsync();
        }
        var confirm = await PostForm($"/Receipts/Confirm/{receiptId}", new Dictionary<string, string> { ["version"] = receiptVersion.ToString() }, tokenUrl: $"/Receipts/Details/{receiptId}");
        Assert.AreEqual(HttpStatusCode.Found, confirm.StatusCode);
        var allocate = await PostForm($"/Receipts/Allocate/{receiptId}", new Dictionary<string, string> { ["ReceivableId"] = receivableId.ToString(), ["Amount"] = "500" }, tokenUrl: $"/Receipts/Details/{receiptId}");
        Assert.AreEqual(HttpStatusCode.Found, allocate.StatusCode);

        int transactionId;
        using (var scope = Server.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var receipt = await db.Receipts.Include(item => item.Allocations).SingleAsync(item => item.Id == receiptId);
            Assert.AreEqual(ReceiptStatus.Confirmed, receipt.Status);
            Assert.HasCount(1, receipt.Allocations);
            transactionId = receipt.LedgerTransactionId!.Value;
            Assert.AreEqual(ReceivableStatus.Settled, (await db.Receivables.FindAsync(receivableId))?.Status);
        }

        var delete = await PostForm("/Ledger/DeleteTransaction", new Dictionary<string, string> { ["id"] = transactionId.ToString(), ["entityId"] = companyId.ToString() });
        Assert.AreEqual(HttpStatusCode.Conflict, delete.StatusCode);
    }

    [TestMethod]
    public async Task ConfirmedUnlinkedReceiptCanBeLatePostedFromDetails()
    {
        Guid receiptId;
        int incomeId;
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var admin = await db.Users.SingleAsync(user => user.UserName == "admin");
            var company = new CompanyEntity
            {
                CompanyName = "Late Receipt HTTP Company",
                EntityCode = $"LRH-{Guid.NewGuid():N}",
                CreateLedger = true,
                CanOwnProjects = true
            };
            var bank = new FinanceAccount { AccountName = "Late Receipt Bank", AccountType = FinanceAccountType.Asset, CompanyEntity = company, Currency = "CNY" };
            var income = new FinanceAccount { AccountName = "Late Receipt Income", AccountType = FinanceAccountType.Income, CompanyEntity = company, Currency = "CNY" };
            var receipt = new Receipt
            {
                ReceiptNo = $"RC-LATE-{Guid.NewGuid():N}"[..28],
                CompanyEntity = company,
                FinanceAccount = bank,
                Amount = 6000m,
                Currency = "CNY",
                ReceivedAt = DateTime.UtcNow.Date,
                Status = ReceiptStatus.Confirmed,
                CreatedById = admin.Id,
                ConfirmedById = admin.Id,
                ConfirmedAt = DateTime.UtcNow
            };
            db.AddRange(income, receipt);
            await db.SaveChangesAsync();
            receiptId = receipt.Id;
            incomeId = income.Id;
        }

        await LoginAsAdmin();
        var details = await Http.GetAsync($"/Receipts/Details/{receiptId}");
        details.EnsureSuccessStatusCode();
        var beforeHtml = await details.Content.ReadAsStringAsync();
        Assert.Contains("Create Ledger Transaction", beforeHtml);
        Assert.Contains("Late Receipt Income", beforeHtml);
        Assert.Contains("confirmed and may already be allocated", beforeHtml);
        Assert.Contains("will not change receipt allocations or receivables", beforeHtml);
        Assert.Contains("Not linked", beforeHtml);

        var post = await PostForm(
            $"/Receipts/CreateLedgerTransaction/{receiptId}",
            new Dictionary<string, string> { ["sourceAccountId"] = incomeId.ToString() },
            tokenUrl: $"/Receipts/Details/{receiptId}");
        Assert.AreEqual(HttpStatusCode.Found, post.StatusCode);

        var linkedDetails = await Http.GetAsync($"/Receipts/Details/{receiptId}");
        linkedDetails.EnsureSuccessStatusCode();
        var afterHtml = await linkedDetails.Content.ReadAsStringAsync();
        Assert.DoesNotContain("Create Ledger Transaction", afterHtml);
        Assert.Contains("Linked", afterHtml);
        using var verifyScope = Server.Services.CreateScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
        var linked = await verifyDb.Receipts.SingleAsync(item => item.Id == receiptId);
        Assert.IsNotNull(linked.LedgerTransactionId);
    }

    [TestMethod]
    public async Task ReceiptViewerWithoutLedgerPermissionCannotPost()
    {
        const string password = "Test-Password-123";
        var email = $"receipt-viewer-{Guid.NewGuid():N}@aiursoft.com";
        Guid receiptId;
        int incomeId;
        using (var scope = Server!.Services.CreateScope())
        {
            var userManager = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
            var viewer = new User
            {
                UserName = email.Split('@')[0],
                Email = email,
                DisplayName = "Receipt Viewer",
                AvatarRelativePath = User.DefaultAvatarPath
            };
            Assert.IsTrue((await userManager.CreateAsync(viewer, password)).Succeeded);
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            db.UserClaims.Add(new IdentityUserClaim<string>
            {
                UserId = viewer.Id,
                ClaimType = AppPermissions.Type,
                ClaimValue = AppPermissionNames.CanViewReceipts
            });
            var company = new CompanyEntity { CompanyName = "Receipt Viewer Company", EntityCode = $"RVC-{Guid.NewGuid():N}", CanOwnProjects = true, CreateLedger = true };
            var bank = new FinanceAccount { AccountName = "Viewer Bank", AccountType = FinanceAccountType.Asset, CompanyEntity = company, Currency = "CNY" };
            var income = new FinanceAccount { AccountName = "Viewer Income", AccountType = FinanceAccountType.Income, CompanyEntity = company, Currency = "CNY" };
            var receipt = new Receipt
            {
                ReceiptNo = $"RC-VIEW-{Guid.NewGuid():N}"[..28],
                CompanyEntity = company,
                FinanceAccount = bank,
                Amount = 100m,
                Currency = "CNY",
                ReceivedAt = DateTime.UtcNow.Date,
                Status = ReceiptStatus.Confirmed,
                CreatedById = viewer.Id
            };
            db.AddRange(income, receipt);
            await db.SaveChangesAsync();
            receiptId = receipt.Id;
            incomeId = income.Id;
        }

        await LoginAsAsync(email, password);
        var details = await Http.GetAsync($"/Receipts/Details/{receiptId}");
        details.EnsureSuccessStatusCode();
        Assert.DoesNotContain("Create Ledger Transaction", await details.Content.ReadAsStringAsync());
        var post = await PostForm(
            $"/Receipts/CreateLedgerTransaction/{receiptId}",
            new Dictionary<string, string> { ["sourceAccountId"] = incomeId.ToString() },
            includeToken: false);
        AssertRedirect(post, "/Error/Code403", exact: false);
        using var verifyScope = Server.Services.CreateScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
        Assert.IsNull((await verifyDb.Receipts.FindAsync(receiptId))?.LedgerTransactionId);
        Assert.AreEqual(0, await verifyDb.Transactions.CountAsync(item => item.Description.Contains("RC-VIEW-")));
    }

    [TestMethod]
    public async Task NormalUserCannotAccessReceiptWorkbench()
    {
        await RegisterAndLoginAsync();
        var response = await Http.GetAsync("/Receipts/Index");
        AssertRedirect(response, "/Error/Code403", exact: false);
    }
}
