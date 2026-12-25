using Aiursoft.EmployeeCenter.Authorization;

namespace Aiursoft.EmployeeCenter.Tests.IntegrationTests;

[TestClass]
public class UnifiedCompanyCustomerTests : TestBase
{
    [TestMethod]
    public async Task UnifiedRolesControlCustomerAndOwnerProjectSelections()
    {
        await LoginAsAdmin();
        await CreateCompanyAsync("Customer Only", "CUSTOMER-ONLY-TAX", "CUSTOMER-ONLY", canBeCustomer: true, canOwn: false, active: true);
        await CreateCompanyAsync("Owner Only", "OWNER-ONLY-TAX", null, canBeCustomer: false, canOwn: true, active: true);
        await CreateCompanyAsync("Both Roles", "BOTH-TAX", "BOTH-ROLES", canBeCustomer: true, canOwn: true, active: true);
        await CreateCompanyAsync("Inactive Both", "INACTIVE-TAX", "INACTIVE-BOTH", canBeCustomer: true, canOwn: true, active: false);

        var response = await Http.GetAsync("/ProjectManagement/Create");
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        var html = await response.Content.ReadAsStringAsync();
        StringAssert.Contains(html, "Customer Only (CUSTOMER-ONLY)");
        StringAssert.Contains(html, "Both Roles (BOTH-ROLES)");
        StringAssert.Contains(html, "Owner Only (OWNER-ONLY-TAX)");
        StringAssert.Contains(html, "Both Roles (BOTH-TAX)");
        Assert.DoesNotContain("Customer Only (CUSTOMER-ONLY-TAX)", html);
        Assert.DoesNotContain("Owner Only (OWNER-ONLY)", html);
        Assert.DoesNotContain("Inactive Both", html);
    }

    [TestMethod]
    public async Task OldCustomerCreateRoutesRedirectWithoutWriting()
    {
        await LoginAsAdmin();
        var before = await CustomerCountAsync();
        var getResponse = await Http.GetAsync("/Customers/Create");
        AssertRedirect(getResponse, "/CompanyEntity/Create");
        var postResponse = await PostForm("/Customers/Create", new Dictionary<string, string>
        {
            ["Code"] = "LEGACY-FORGED",
            ["LegalName"] = "Legacy Forged Customer",
            ["BaseCurrency"] = "CNY"
        });
        AssertRedirect(postResponse, "/CompanyEntity/Create");
        Assert.AreEqual(before, await CustomerCountAsync());
    }

    [TestMethod]
    public async Task ForgedProjectCompanyRolesAreRejected()
    {
        await LoginAsAdmin();
        int ownerOnlyCustomerId;
        int customerOnlyCompanyId;
        string adminId;
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var ownerOnly = new CompanyEntity
            {
                CompanyName = "Forged Owner Only",
                EntityCode = "FORGED-OWNER",
                CustomerCode = "FORGED-OWNER-CUSTOMER",
                CanOwnProjects = true,
                CanBeCustomer = false,
                IsActive = true
            };
            var invalidCustomerAdapter = new Customer
            {
                Code = ownerOnly.CustomerCode,
                LegalName = ownerOnly.CompanyName,
                CompanyEntity = ownerOnly,
                IsActive = true
            };
            var customerOnly = new CompanyEntity
            {
                CompanyName = "Forged Customer Only",
                EntityCode = "FORGED-CUSTOMER",
                CustomerCode = "FORGED-CUSTOMER-CODE",
                CanOwnProjects = false,
                CanBeCustomer = true,
                IsActive = true
            };
            db.AddRange(invalidCustomerAdapter, customerOnly);
            await db.SaveChangesAsync();
            ownerOnlyCustomerId = invalidCustomerAdapter.Id;
            customerOnlyCompanyId = customerOnly.Id;
            adminId = await db.Users.Where(value => value.UserName == "admin").Select(value => value.Id).SingleAsync();
        }

        var response = await PostForm("/ProjectManagement/Create", new Dictionary<string, string>
        {
            ["Name"] = "Forged Role Project",
            ["Type"] = ProjectType.Internal.ToString(),
            ["CustomerId"] = ownerOnlyCustomerId.ToString(),
            ["OwningCompanyEntityId"] = customerOnlyCompanyId.ToString(),
            ["ManagerId"] = adminId,
            ["Currency"] = "CNY",
            ["BudgetAmount"] = "1"
        });
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        var html = await response.Content.ReadAsStringAsync();
        StringAssert.Contains(html, "Select an active company with the customer role.");
        using var verifyScope = Server!.Services.CreateScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
        Assert.IsFalse(await verifyDb.Projects.AnyAsync(value => value.Name == "Forged Role Project"));
    }

    private async Task CreateCompanyAsync(string name, string entityCode, string? customerCode, bool canBeCustomer, bool canOwn, bool active)
    {
        var response = await PostForm("/CompanyEntity/Create", new Dictionary<string, string>
        {
            ["CompanyName"] = name,
            ["EntityCode"] = entityCode,
            ["CustomerCode"] = customerCode ?? string.Empty,
            ["CanBeCustomer"] = canBeCustomer.ToString(),
            ["CanOwnProjects"] = canOwn.ToString(),
            ["IsActive"] = active.ToString(),
            ["BaseCurrency"] = "CNY"
        });
        Assert.AreEqual(HttpStatusCode.Found, response.StatusCode);
    }

    private async Task<int> CustomerCountAsync()
    {
        using var scope = Server!.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
        return await db.Customers.CountAsync();
    }
}
