using Aiursoft.EmployeeCenter.Authorization;
using Aiursoft.EmployeeCenter.Services;

namespace Aiursoft.EmployeeCenter.Tests.IntegrationTests;

[TestClass]
public class CompanyContactHubTests : TestBase
{
    private async Task<(int own, int customer, int both, int contact)> SeedHubAsync()
    {
        using var scope = Server!.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
        var suffix = Guid.NewGuid().ToString("N");
        var own = new CompanyEntity { CompanyName = "Hub Own", EntityCode = "HUB-OWN-" + suffix, CanOwnProjects = true, CanBeCustomer = false, CreateLedger = true, BankAccount = "PRIVATE-HUB-BANK", SealPath = "hub-seal.png", OrganizationCertificatePath = "company-certs/hub-cert.pdf" };
        var customer = new CompanyEntity { CompanyName = "Hub Customer", EntityCode = "HUB-CUSTOMER-" + suffix, CustomerCode = "HUB-CUST-" + suffix, CanOwnProjects = false, CanBeCustomer = true };
        var both = new CompanyEntity { CompanyName = "Hub Both", EntityCode = "HUB-BOTH-" + suffix, CustomerCode = "HUB-BOTH-" + suffix, CanOwnProjects = true, CanBeCustomer = true };
        db.AddRange(own, customer, both);
        var sync = scope.ServiceProvider.GetRequiredService<CompanyEntityCustomerSyncService>();
        await sync.SynchronizeAsync(customer);
        await sync.SynchronizeAsync(both);
        var contact = new CustomerRelationship { Name = "Hub Noncustomer Contact", CompanyEntity = own, Email = "hub@example.com" };
        db.AddRange(contact, new CustomerRelationship { Name = "Hub Customer Contact", CompanyEntity = customer }, new CustomerRelationship { Name = "Hub Unassigned Contact" });
        db.Servers.Add(new Aiursoft.EmployeeCenter.Entities.Server { Hostname = "hub-server", CompanyEntity = own });
        db.IntangibleAssets.Add(new IntangibleAsset { Name = "hub-intangible", CompanyEntity = own });
        var admin = await db.Users.SingleAsync(u => u.UserName == "admin");
        admin.SigningEntity = own;
        await db.SaveChangesAsync();
        return (own.Id, customer.Id, both.Id, contact.Id);
    }

    [TestMethod]
    public async Task TabsFiltersSearchAndDetailsPreserveAllCompanyContactsWithoutProjectionWrites()
    {
        await LoginAsAdmin();
        var ids = await SeedHubAsync();
        using var scope = Server!.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
        var count = await db.Customers.CountAsync();
        foreach (var role in new[] { "all", "own", "customer", "invalid" })
        {
            var html = await Http.GetStringAsync($"/CompanyEntity/Index?role={role}&keyword=Hub&page=-3");
            Assert.AreEqual(role != "customer", html.Contains("Hub Own"));
            Assert.AreEqual(role != "own", html.Contains("Hub Customer"));
            StringAssert.Contains(html, "Hub Both");
            Assert.DoesNotContain("Hub Noncustomer Contact", html);
            Assert.DoesNotContain("contactsTable", html);
            Assert.DoesNotContain("PRIVATE-HUB-BANK", html);
            Assert.DoesNotContain("hub-seal.png", html);
            Assert.DoesNotContain("hub-cert.pdf", html);
        }
        var contacts = await Http.GetStringAsync("/CompanyEntity/Index?tab=contacts&keyword=Hub");
        StringAssert.Contains(contacts, "Hub Noncustomer Contact");
        StringAssert.Contains(contacts, "Hub Unassigned Contact");
        StringAssert.Contains(contacts, "Hub Customer Contact");
        Assert.DoesNotContain("entitiesTable", contacts);
        Assert.DoesNotContain("PRIVATE-HUB-BANK", contacts);
        var search = await Http.GetStringAsync("/CompanyEntity/Index?tab=contacts&keyword=Hub%20Own");
        StringAssert.Contains(search, "Hub Noncustomer Contact");
        Assert.DoesNotContain("Hub Customer Contact", search);
        var contextual = await Http.GetStringAsync($"/CompanyEntity/Index?tab=contacts&companyEntityId={ids.own}");
        StringAssert.Contains(contextual, "Hub Noncustomer Contact");
        Assert.DoesNotContain("Hub Unassigned Contact", contextual);
        var detail = await Http.GetStringAsync($"/CompanyEntity/Details/{ids.own}");
        StringAssert.Contains(detail, "Hub Noncustomer Contact");
        StringAssert.Contains(detail, "hub-server");
        StringAssert.Contains(detail, "hub-intangible");
        StringAssert.Contains(detail, "Staff List");
        StringAssert.Contains(detail, "returnToCompany=true");
        var invalidTab = await Http.GetStringAsync("/CompanyEntity/Index?tab=invalid&keyword=Hub");
        StringAssert.Contains(invalidTab, "entitiesTable");
        Assert.AreEqual(count, await db.Customers.CountAsync());
        Assert.AreEqual(1, await db.Customers.CountAsync(c => c.CompanyEntityId == ids.customer));
        Assert.AreEqual(0, await db.Customers.CountAsync(c => c.CompanyEntityId == ids.own));
    }

    [TestMethod]
    public async Task ShortHubRedirectsOnceAndGeneratedLinksUseExplicitAction()
    {
        await LoginAsAdmin();
        var ids = await SeedHubAsync();
        var response = await Http.GetAsync($"/CompanyEntity?tab=contacts&role=own&keyword=Hub%20Contact&companyEntityId={ids.own}&page=2&returnUrl=https://example.com&extra=ignored");
        AssertRedirect(response, $"/CompanyEntity/Index?tab=contacts&role=own&keyword=Hub%20Contact&companyEntityId={ids.own}&page=2");
        var canonical = await Http.GetAsync(response.Headers.Location);
        Assert.AreEqual(HttpStatusCode.OK, canonical.StatusCode);
        Assert.IsNull(canonical.Headers.Location);
        var html = await canonical.Content.ReadAsStringAsync();
        Assert.DoesNotContain("href=\"/CompanyEntity?", html);
        StringAssert.Contains(html, "action=\"/CompanyEntity/Index\"");
        StringAssert.Contains(html, "/CompanyEntity/Index?tab=companies");
        AssertRedirect(await Http.GetAsync("/CompanyEntity?tab=wrong&role=wrong&companyEntityId=-4&page=-2&keyword=%20Hub%20"),
            "/CompanyEntity/Index?tab=companies&role=all&keyword=Hub&page=1");
        AssertRedirect(await Http.GetAsync("/CompanyEntity?companyEntityId=bad&page=bad"),
            "/CompanyEntity/Index?tab=companies&role=all&page=1");

        var links = Server!.Services.GetRequiredService<Microsoft.AspNetCore.Routing.LinkGenerator>();
        Assert.AreEqual("/employee/CompanyEntity/Index?tab=contacts&role=all",
            Microsoft.AspNetCore.Routing.LinkGeneratorEndpointNameAddressExtensions.GetPathByName(links,
                "CompanyContactHub", new { tab = "contacts", role = "all" },
                pathBase: new Microsoft.AspNetCore.Http.PathString("/employee")));
    }

    [TestMethod]
    public async Task SharedContactCrudReturnsToCanonicalFilteredContacts()
    {
        await LoginAsAdmin();
        var ids = await SeedHubAsync();
        var destination = $"/CompanyEntity/Index?tab=contacts&role=all&companyEntityId={ids.own}&page=1";
        var editor = await Http.GetStringAsync($"/CustomerRelationships/Edit/{ids.contact}");
        StringAssert.Contains(editor, destination.Replace("&", "&amp;"));
        AssertRedirect(await PostForm("/CustomerRelationships/Edit", new()
        {
            ["Id"] = ids.contact.ToString(), ["Name"] = "Canonical Edited Contact", ["CompanyEntityId"] = ids.own.ToString()
        }), destination);
        var html = await Http.GetStringAsync(destination);
        StringAssert.Contains(html, "Canonical Edited Contact");
        StringAssert.Contains(html, $"/CustomerRelationships/Edit/{ids.contact}");
        AssertRedirect(await PostForm($"/CustomerRelationships/Delete/{ids.contact}", new()), destination);
        Assert.DoesNotContain("Canonical Edited Contact", await Http.GetStringAsync(destination));
    }

    [TestMethod]
    public async Task LegacyRedirectsRetainFiltersAndManagementAuthorization()
    {
        await LoginAsAdmin();
        AssertRedirect(await Http.GetAsync("/CompanyEntity/Manage?role=own&keyword=needle&page=2"), "/CompanyEntity/Index?tab=companies&role=own&keyword=needle&page=2");
        AssertRedirect(await Http.GetAsync("/Customers/Index?keyword=needle&page=2"), "/CompanyEntity/Index?tab=companies&role=customer&keyword=needle&page=2");
        foreach (var action in new[] { "Index", "Manage" })
            AssertRedirect(await Http.GetAsync($"/CustomerRelationships/{action}?companyEntityId=42&keyword=needle&page=3"), "/CompanyEntity/Index?tab=contacts&role=all&keyword=needle&companyEntityId=42&page=3");
        await Http.GetAsync("/Account/LogOff");
        await RegisterAndLoginAsync();
        foreach (var url in new[] { "/CompanyEntity/Manage", "/CustomerRelationships/Manage", "/CompanyEntity/Create", "/CustomerRelationships/Create" })
        {
            var response = await Http.GetAsync(url);
            Assert.AreEqual(HttpStatusCode.Found, response.StatusCode);
            StringAssert.Contains(response.Headers.Location!.ToString(), "Code403");
        }
        Assert.AreEqual(HttpStatusCode.OK, (await Http.GetAsync("/CompanyEntity/Index?tab=contacts")).StatusCode);
        AssertRedirect(await Http.GetAsync("/Customers/Index"), "/CompanyEntity/Index?tab=companies&role=customer&page=1");
    }

    [TestMethod]
    public async Task RolePermissionsExposeOnlyCorrespondingManagementControls()
    {
        await LoginAsAdmin();
        var ids = await SeedHubAsync();
        await Http.GetAsync("/Account/LogOff");
        var (email, password) = await RegisterAndLoginAsync();
        var companies = await Http.GetStringAsync("/CompanyEntity/Index?keyword=Hub");
        var contacts = await Http.GetStringAsync("/CompanyEntity/Index?tab=contacts&keyword=Hub");
        Assert.DoesNotContain("PRIVATE-HUB-BANK", companies);
        Assert.DoesNotContain("hub-cert.pdf", companies);
        Assert.DoesNotContain("hub-seal.png", companies);
        Assert.DoesNotContain("/CompanyEntity/Create", companies);
        Assert.DoesNotContain("/CompanyEntity/Edit/", companies);
        Assert.DoesNotContain("/CustomerRelationships/Create", contacts);
        Assert.DoesNotContain("/CustomerRelationships/Edit/", contacts);
        Assert.DoesNotContain("PRIVATE-HUB-BANK", contacts);
        var deniedMutation = await PostForm($"/CustomerRelationships/Delete/{ids.contact}", new());
        Assert.AreEqual(HttpStatusCode.Found, deniedMutation.StatusCode);
        StringAssert.Contains(deniedMutation.Headers.Location!.ToString(), "Code403");
        using (var scope = Server!.Services.CreateScope())
        {
            var roles = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
            var users = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
            var role = new IdentityRole("HubContactManager");
            Assert.IsTrue((await roles.CreateAsync(role)).Succeeded);
            Assert.IsTrue((await roles.AddClaimAsync(role, new Claim(AppPermissions.Type, AppPermissionNames.CanManageCustomerRelationships))).Succeeded);
            Assert.IsTrue((await users.AddToRoleAsync((await users.FindByEmailAsync(email))!, role.Name!)).Succeeded);
        }
        await Http.GetAsync("/Account/LogOff");
        await LoginAsAsync(email, password);
        contacts = await Http.GetStringAsync("/CompanyEntity/Index?tab=contacts&keyword=Hub");
        StringAssert.Contains(contacts, "/CustomerRelationships/Create");
        StringAssert.Contains(contacts, "/CustomerRelationships/Edit/");
        companies = await Http.GetStringAsync("/CompanyEntity/Index?keyword=Hub");
        Assert.DoesNotContain("/CompanyEntity/Create", companies);
        Assert.DoesNotContain("/CompanyEntity/Edit/", companies);
        var details = await Http.GetStringAsync($"/CompanyEntity/Details/{ids.own}");
        StringAssert.Contains(details, $"/CustomerRelationships/Edit/{ids.contact}");
        Assert.DoesNotContain($"/CompanyEntity/Edit/{ids.own}", details);
        using (var scope = Server!.Services.CreateScope())
        {
            var roles = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
            var role = (await roles.FindByNameAsync("HubContactManager"))!;
            await roles.RemoveClaimAsync(role, new Claim(AppPermissions.Type, AppPermissionNames.CanManageCustomerRelationships));
            await roles.AddClaimAsync(role, new Claim(AppPermissions.Type, AppPermissionNames.CanManageCompanyEntities));
        }
        await Http.GetAsync("/Account/LogOff");
        await LoginAsAsync(email, password);
        companies = await Http.GetStringAsync("/CompanyEntity/Index?keyword=Hub");
        StringAssert.Contains(companies, "/CompanyEntity/Create");
        contacts = await Http.GetStringAsync("/CompanyEntity/Index?tab=contacts&keyword=Hub");
        Assert.DoesNotContain("/CustomerRelationships/Create", contacts);
    }

    [TestMethod]
    public async Task ContactContextIsValidatedAndMutationsReturnToCompany()
    {
        await LoginAsAdmin();
        var ids = await SeedHubAsync();
        var create = await Http.GetStringAsync($"/CustomerRelationships/Create?companyEntityId={ids.own}&returnToCompany=true");
        StringAssert.Contains(create, $"selected=\"selected\" value=\"{ids.own}\"");
        Assert.AreEqual(HttpStatusCode.NotFound, (await Http.GetAsync("/CustomerRelationships/Create?companyEntityId=2147483647")).StatusCode);
        var invalid = await PostForm("/CustomerRelationships/Create", new() { ["Name"] = "Invalid Hub Contact", ["CompanyEntityId"] = "2147483647" });
        Assert.AreEqual(HttpStatusCode.OK, invalid.StatusCode);
        StringAssert.Contains(await invalid.Content.ReadAsStringAsync(), "Select an existing company.");
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            Assert.IsFalse(await db.CustomerRelationships.AnyAsync(c => c.Name == "Invalid Hub Contact"));
        }
        var data = new Dictionary<string, string> { ["Name"] = "Hub Contextual Contact", ["CompanyEntityId"] = ids.own.ToString(), ["ReturnToCompany"] = "true" };
        AssertRedirect(await PostForm("/CustomerRelationships/Create", data), $"/CompanyEntity/Details/{ids.own}");
        data = new() { ["Id"] = ids.contact.ToString(), ["Name"] = "Hub Updated Contact", ["CompanyEntityId"] = ids.own.ToString(), ["ReturnToCompany"] = "true" };
        AssertRedirect(await PostForm("/CustomerRelationships/Edit", data), $"/CompanyEntity/Details/{ids.own}");
        var forged = await PostForm("/CustomerRelationships/Edit", new() { ["Id"] = ids.contact.ToString(), ["Name"] = "Forged Hub", ["CompanyEntityId"] = "2147483647" });
        Assert.AreEqual(HttpStatusCode.OK, forged.StatusCode);
        var noToken = await PostForm($"/CustomerRelationships/Delete/{ids.contact}", new(), includeToken: false);
        Assert.AreEqual(HttpStatusCode.BadRequest, noToken.StatusCode);
        AssertRedirect(await PostForm($"/CustomerRelationships/Delete/{ids.contact}", new() { ["ReturnToCompany"] = "true" }), $"/CompanyEntity/Details/{ids.own}");
    }

    [TestMethod]
    public async Task PaginationIsStableAndRetainsQueryContext()
    {
        await LoginAsAdmin();
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            for (var i = 0; i < 27; i++)
            {
                db.CompanyEntities.Add(new CompanyEntity { CompanyName = $"Paging Company {i:D2}", EntityCode = $"PAGE-{i}", CanOwnProjects = true });
                db.CustomerRelationships.Add(new CustomerRelationship { Name = $"Paging Contact {i:D2}" });
            }
            await db.SaveChangesAsync();
        }
        foreach (var tab in new[] { "companies", "contacts" })
        {
            var label = tab == "companies" ? "Company" : "Contact";
            var first = await Http.GetStringAsync($"/CompanyEntity/Index?tab={tab}&role=own&keyword=Paging&page=1");
            StringAssert.Contains(first, $"Paging {label} 00");
            Assert.DoesNotContain($"Paging {label} 25", first);
            StringAssert.Contains(first, "page=2");
            StringAssert.Contains(first, "keyword=Paging");
            var second = await Http.GetStringAsync($"/CompanyEntity/Index?tab={tab}&role=own&keyword=Paging&page=2");
            StringAssert.Contains(second, $"Paging {label} 25");
            Assert.DoesNotContain($"Paging {label} 00", second);
        }
    }
}
