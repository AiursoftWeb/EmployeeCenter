using System.Net;
using Aiursoft.EmployeeCenter.Authorization;
using Aiursoft.EmployeeCenter.Services.FileStorage;
using Aiursoft.EmployeeCenter.Sqlite;
using Aiursoft.WebTools.Abstractions.Models;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection.Extensions;
using System.Text.Json;

namespace Aiursoft.EmployeeCenter.Tests.IntegrationTests;

[TestClass]
public class SupplierPrepaymentPageTests : TestBase
{
    private DirectoryInfo? _registrationDirectory;

    public TestContext TestContext { get; set; } = null!;

    protected override async Task<IHost> CreateHostAsync()
    {
        if (TestContext.TestName != nameof(IndependentCashierRegistersExternalAdvanceOnceWithoutBankReference))
            return await base.CreateHostAsync();

        _registrationDirectory = Directory.CreateTempSubdirectory("ec-prepayment-http-");
        var connection = new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(_registrationDirectory.FullName, "app.db"),
            Pooling = false
        };
        return await AppAsync<SqlitePrepaymentStartup>(
            [$"--PrepaymentTestConnection={connection}", $"--Storage:Path={Path.Combine(_registrationDirectory.FullName, "storage")}"], port: Port);
    }

    public override async Task CleanServer()
    {
        try { await base.CleanServer(); }
        finally { _registrationDirectory?.Delete(recursive: true); }
    }

    public sealed class SqlitePrepaymentStartup : Startup, IWebStartup
    {
        void IWebStartup.ConfigureServices(IConfiguration configuration, IWebHostEnvironment environment, IServiceCollection services)
        {
            base.ConfigureServices(configuration, environment, services);
            services.RemoveAll<EmployeeCenterDbContext>();
            services.AddDbContext<SqliteContext>(options => options.UseSqlite(configuration["PrepaymentTestConnection"]!));
            services.AddScoped<EmployeeCenterDbContext>(provider => provider.GetRequiredService<SqliteContext>());
        }
    }

    [TestMethod]
    public async Task IndependentCashierRegistersExternalAdvanceOnceWithoutBankReference()
    {
        const string password = "Test-Password-123";
        var cashierEmail = $"advance-cashier-{Guid.NewGuid():N}@aiursoft.com";
        var viewerEmail = $"advance-viewer-{Guid.NewGuid():N}@aiursoft.com";
        Guid requestId;
        string cashierId;
        int companyId;
        int debitedAccountId;
        int advanceAccountId;
        using (var scope = Server!.Services.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
            var cashier = new User { UserName = cashierEmail, Email = cashierEmail, DisplayName = "Cashier", AvatarRelativePath = User.DefaultAvatarPath };
            var viewer = new User { UserName = viewerEmail, Email = viewerEmail, DisplayName = "Viewer", AvatarRelativePath = User.DefaultAvatarPath };
            Assert.IsTrue((await users.CreateAsync(cashier, password)).Succeeded);
            Assert.IsTrue((await users.CreateAsync(viewer, password)).Succeeded);
            cashierId = cashier.Id;
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            db.UserClaims.Add(new IdentityUserClaim<string> { UserId = cashier.Id, ClaimType = AppPermissions.Type, ClaimValue = AppPermissionNames.CanExecutePayments });
            db.UserClaims.Add(new IdentityUserClaim<string> { UserId = viewer.Id, ClaimType = AppPermissions.Type, ClaimValue = AppPermissionNames.CanApprovePayments });
            var company = new CompanyEntity { CompanyName = "Advance test company", EntityCode = $"ADV-{Guid.NewGuid():N}", CanOwnProjects = true };
            var supplier = new Supplier { Code = $"ADV-{Guid.NewGuid():N}"[..20], LegalName = "Advance test supplier", IsActive = true };
            var contract = new PurchaseContract { ContractNo = $"ADV-{Guid.NewGuid():N}"[..20], Name = "Advance test contract", Currency = "CNY", ContractAmount = 141m, BuyerCompanyEntity = company, Supplier = supplier, Status = PurchaseContractStatus.Active, SignedAt = DateTime.UtcNow.Date,
                Project = new Project { Code = $"ADV-{Guid.NewGuid():N}"[..20], Name = "Advance test project", Currency = "CNY", Type = ProjectType.SoftwareDevelopment, Status = ProjectStatus.Active, ManagerId = viewer.Id, OwningCompanyEntity = company,
                    Customer = new Customer { Code = $"ADV-CUST-{Guid.NewGuid():N}"[..25], LegalName = "Advance customer", CompanyEntity = new CompanyEntity { CompanyName = "Advance customer", EntityCode = $"ADV-CUST-{Guid.NewGuid():N}", CanBeCustomer = true } } } };
            var order = new PurchaseOrder { OrderNo = $"PO-ADV-{Guid.NewGuid():N}"[..24], BuyerCompanyEntity = company, Supplier = supplier, PurchaseContract = contract, Currency = "CNY", TotalAmount = 141m, BusinessStatus = PurchaseOrderBusinessStatus.Approved, ApprovalStatus = PurchaseOrderApprovalStatus.Approved, RequestedById = viewer.Id, RequestedByDisplayName = viewer.DisplayName };
            var milestone = new PurchaseContractPaymentMilestone { PurchaseContract = contract, PurchaseOrder = order, Trigger = "Before delivery", Amount = 141m, PaymentTiming = ContractPaymentTiming.BeforeDelivery, InvoiceRequirementConfirmed = true };
            var request = new SupplierPrepayment { Milestone = milestone, CompanyEntityId = 0, SupplierId = 0, Currency = "CNY", Amount = 141m, RequestedById = "another-requester", ProjectApprovedById = "project-reviewer", FinanceApprovedById = "finance-reviewer", Status = SupplierPrepaymentStatus.Approved,
                RecipientBankNameSnapshot = "Test bank", RecipientAccountNameSnapshot = "Test recipient", RecipientBankAccountSnapshot = "1234567890123456" };
            db.SupplierPrepayments.Add(request);
            var debitedAccount = new FinanceAccount { AccountName = "Actual debited bank", AccountType = FinanceAccountType.Asset, CompanyEntity = company, Currency = "CNY" };
            var advanceAccount = new FinanceAccount { AccountName = "Supplier advance", AccountType = FinanceAccountType.Asset, CompanyEntity = company, Currency = "CNY", IsSupplierAdvanceAccount = true };
            db.FinanceAccounts.AddRange(
                new FinanceAccount { AccountName = "Another eligible bank", AccountType = FinanceAccountType.Asset, CompanyEntity = company, Currency = "CNY" },
                debitedAccount, advanceAccount);
            await db.SaveChangesAsync();
            companyId = company.Id;
            request.CompanyEntityId = companyId;
            request.SupplierId = supplier.Id;
            await db.SaveChangesAsync();
            requestId = request.Id;
            debitedAccountId = debitedAccount.Id;
            advanceAccountId = advanceAccount.Id;
        }
        await LoginAsAsync(viewerEmail, password);
        var viewerResponse = await Http.GetAsync($"/SupplierPrepayments/Details/{requestId}");
        Assert.AreEqual(HttpStatusCode.OK, viewerResponse.StatusCode);
        var viewerHtml = await viewerResponse.Content.ReadAsStringAsync();
        Assert.DoesNotContain("1234567890123456", viewerHtml);
        Assert.Contains("3456", viewerHtml);
        Assert.Contains("Advance test company", viewerHtml);
        Assert.Contains("data-utc-time=", viewerHtml);
        await LoginAsAsync(cashierEmail, password);
        var cashierResponse = await Http.GetAsync($"/SupplierPrepayments/Details/{requestId}");
        Assert.AreEqual(HttpStatusCode.OK, cashierResponse.StatusCode);
        var cashierHtml = await cashierResponse.Content.ReadAsStringAsync();
        Assert.Contains("1234567890123456", cashierHtml);
        Assert.Contains("RecipientVerified", cashierHtml);
        var storage = GetService<StorageService>();
        var uploadUrl = storage.GetProcurementEvidenceUploadUrl(
            $"business-attachments/{cashierId}/supplier-prepayments/{requestId:D}", subjectUserId: cashierId);
        string voucherPath;
        using (var uploadContent = new MultipartFormDataContent())
        {
            var png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAACCAIAAAAW4yFwAAAAEElEQVR4nGP4z8DAxMDAAAAHCQEClNBcOwAAAABJRU5ErkJggg==");
            uploadContent.Add(new ByteArrayContent(png), "file", "receipt.png");
            var uploadResult = await Http.PostAsync(uploadUrl, uploadContent);
            Assert.AreEqual(HttpStatusCode.OK, uploadResult.StatusCode);
            using var json = JsonDocument.Parse(await uploadResult.Content.ReadAsStringAsync());
            Assert.IsTrue(json.RootElement.TryGetProperty("Path", out var uploadedPath));
            voucherPath = uploadedPath.GetString()!;
            Assert.StartsWith($"business-attachments/{cashierId}/supplier-prepayments/{requestId:D}/", voucherPath);
        }
        var detailsUrl = $"/SupplierPrepayments/Details/{requestId}";
        var registerUrl = $"/SupplierPrepayments/Execute/{requestId}";
        var form = new Dictionary<string, string>
        {
            ["SourceAccountId"] = debitedAccountId.ToString(),
            ["AdvanceAccountId"] = advanceAccountId.ToString(),
            ["__RequestVerificationToken"] = await GetAntiCsrfToken(detailsUrl)
        };
        var missingConfirmation = await PostForm(registerUrl, new(form) { ["VoucherPath"] = voucherPath });
        Assert.AreEqual(HttpStatusCode.BadRequest, missingConfirmation.StatusCode);
        Assert.Contains("Confirm the full recipient account", await missingConfirmation.Content.ReadAsStringAsync());

        form["RecipientVerified"] = "true";
        var missingVoucher = await PostForm(registerUrl, form);
        Assert.AreEqual(HttpStatusCode.BadRequest, missingVoucher.StatusCode);
        Assert.Contains("Upload the original payment voucher", await missingVoucher.Content.ReadAsStringAsync());

        form["VoucherPath"] = voucherPath;
        var missingDebit = await PostForm(registerUrl, new(form) { ["SourceAccountId"] = "" });
        Assert.AreEqual(HttpStatusCode.BadRequest, missingDebit.StatusCode);
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var request = await db.SupplierPrepayments.SingleAsync(item => item.Id == requestId);
            Assert.AreEqual(SupplierPrepaymentStatus.Approved, request.Status);
            Assert.IsNull(request.LedgerTransactionId);
        }

        var registered = await PostForm(registerUrl, form);
        Assert.AreEqual(HttpStatusCode.Found, registered.StatusCode, await registered.Content.ReadAsStringAsync());
        AssertRedirect(registered, detailsUrl);
        var duplicate = await PostForm(registerUrl, form);
        AssertRedirect(duplicate, "/Error/Code403", exact: false);

        using (var scope = Server.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var request = await db.SupplierPrepayments.SingleAsync(item => item.Id == requestId);
            Assert.AreEqual(SupplierPrepaymentStatus.Paid, request.Status);
            Assert.IsNull(request.BankTransferReference);
            Assert.AreEqual(cashierId, request.ExecutedById);
            Assert.AreEqual(voucherPath, request.PaymentVoucherPath);
            var ledger = await db.Transactions.SingleAsync(item => item.PaymentVoucherPath == voucherPath);
            Assert.AreEqual(ledger.Id, request.LedgerTransactionId);
            Assert.AreEqual(debitedAccountId, ledger.SourceAccountId);
            Assert.AreEqual(advanceAccountId, ledger.DestinationAccountId);
            Assert.AreEqual(request.Amount, ledger.Amount);
            Assert.AreEqual(1, await db.Transactions.CountAsync(item => item.DestinationAccountId == advanceAccountId));
        }
        await LoginAsAdmin();
        var dashboard = await Http.GetStringAsync($"/Ledger/DashboardTransactionsApi?id={companyId}&accountId={debitedAccountId}");
        Assert.Contains($"Supplier advance {requestId}", dashboard);
    }

    [TestMethod]
    public async Task ProjectManagerChangeRemovesAdvanceFromActionableListAndBadgeWithoutReassignment()
    {
        var (oldEmail, oldPassword) = await RegisterAndLoginAsync();
        var (newEmail, newPassword) = await RegisterAndLoginAsync();
        Guid requestId;
        int projectId;
        const string orderNo = "PO-ADV-PROJECT-MANAGER";
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var manager = await db.Users.SingleAsync(u => u.Email == oldEmail);
            var company = new CompanyEntity { CompanyName = "Buyer", EntityCode = "ADV-PM-BUYER", CanOwnProjects = true };
            var supplier = new Supplier { Code = "ADV-PM-SUP", LegalName = "Supplier" };
            var project = new Project { Code = "ADV-PM-PRJ", Name = "Advance project", ManagerId = manager.Id,
                OwningCompanyEntity = company, Customer = new Customer { Code = "ADV-PM-CUST", LegalName = "Customer" } };
            var contract = new PurchaseContract { ContractNo = "ADV-PM-PC", Name = "Advance contract", Project = project,
                BuyerCompanyEntity = company, Supplier = supplier, Status = PurchaseContractStatus.Active, ContractAmount = 100m,
                Currency = "CNY" };
            var order = new PurchaseOrder { OrderNo = orderNo, PurchaseContract = contract, BuyerCompanyEntity = company,
                Supplier = supplier, Currency = "CNY", TotalAmount = 100m, RequestedById = "requester", RequestedByDisplayName = "Requester" };
            var advance = new SupplierPrepayment { RequestedById = "requester", Amount = 60m, Currency = "CNY",
                Milestone = new PurchaseContractPaymentMilestone { PurchaseContract = contract, PurchaseOrder = order,
                    Trigger = "Signing", Amount = 60m } };
            db.SupplierPrepaymentApprovalTasks.Add(new SupplierPrepaymentApprovalTask { Prepayment = advance,
                Step = SupplierPrepaymentApprovalStep.ProjectManager, AssigneeId = manager.Id });
            await db.SaveChangesAsync();
            requestId = advance.Id;
            projectId = project.Id;
        }
        await LoginAsAsync(oldEmail, oldPassword);
        var detail = $"/SupplierPrepayments/Details/{requestId}";
        Assert.Contains("Approve as assigned project manager", await Http.GetStringAsync(detail));
        Assert.Contains(orderNo, await Http.GetStringAsync("/SupplierPrepayments"));
        Assert.Contains("\"supplierPrepayments\":1", await Http.GetStringAsync("/api/approval-counts"));
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var project = await db.Projects.SingleAsync(p => p.Id == projectId);
            project.ManagerId = (await db.Users.SingleAsync(u => u.Email == newEmail)).Id;
            await db.SaveChangesAsync();
        }
        Assert.AreEqual(HttpStatusCode.NotFound, (await Http.GetAsync(detail)).StatusCode);
        Assert.DoesNotContain(orderNo, await Http.GetStringAsync("/SupplierPrepayments"));
        Assert.Contains("\"supplierPrepayments\":0", await Http.GetStringAsync("/api/approval-counts"));
        await LoginAsAsync(newEmail, newPassword);
        Assert.DoesNotContain(orderNo, await Http.GetStringAsync("/SupplierPrepayments"));
        Assert.Contains("\"supplierPrepayments\":0", await Http.GetStringAsync("/api/approval-counts"));
    }

    [TestMethod]
    public async Task EmptyPrepaymentPageRendersForAuthenticatedUser()
    {
        await LoginAsAdmin();
        var response = await Http.GetAsync("/SupplierPrepayments");
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        var html = await response.Content.ReadAsStringAsync();
        Assert.Contains("Supplier prepayment requests", html);
        Assert.Contains("Payment milestones", html);
        Assert.Contains("id=\"sidebar\"", html);
        Assert.Contains("href=\"/\"", html);
    }
}
