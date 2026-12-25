
namespace Aiursoft.EmployeeCenter.Tests.IntegrationTests;

[TestClass]
public class CompanyEntityDeleteTests : TestBase
{
    [TestMethod]
    public async Task CustomerRoleCompany_WithUnreferencedAdapter_DeletesBoth()
    {
        await LoginAsAdmin();
        var createResponse = await PostForm("/CompanyEntity/Create", new Dictionary<string, string>
        {
            ["CompanyName"] = "Deletable Customer Company",
            ["EntityCode"] = "DELETE-CUSTOMER",
            ["CustomerCode"] = "DELETE-CUSTOMER-ADAPTER",
            ["CanBeCustomer"] = "true",
            ["CanOwnProjects"] = "true",
            ["IsActive"] = "true",
            ["BaseCurrency"] = "CNY"
        });
        Assert.AreEqual(HttpStatusCode.Found, createResponse.StatusCode);

        int companyId;
        int customerId;
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var company = await db.CompanyEntities.Include(entity => entity.Customer)
                .SingleAsync(entity => entity.EntityCode == "DELETE-CUSTOMER");
            companyId = company.Id;
            customerId = company.Customer?.Id ?? throw new AssertFailedException("Expected a compatibility customer adapter.");
        }

        var deleteResponse = await PostForm($"/CompanyEntity/Delete/{companyId}", new Dictionary<string, string>());
        AssertRedirect(deleteResponse, "/CompanyEntity/Index?tab=companies&role=all&page=1");

        using var verifyScope = Server!.Services.CreateScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
        Assert.IsNull(await verifyDb.CompanyEntities.FindAsync(companyId));
        Assert.IsNull(await verifyDb.Customers.FindAsync(customerId));
    }

    [TestMethod]
    public async Task CustomerAdapter_ReferencedByProject_BlocksAndRetainsBoth()
    {
        await LoginAsAdmin();
        int companyId;
        int customerId;
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var adminId = await db.Users.Where(user => user.UserName == "admin").Select(user => user.Id).SingleAsync();
            var company = new CompanyEntity
            {
                CompanyName = "Referenced Customer Company",
                EntityCode = "REFERENCED-CUSTOMER",
                CustomerCode = "REFERENCED-CUSTOMER-ADAPTER",
                CanBeCustomer = true,
                CanOwnProjects = true,
                IsActive = true
            };
            var customer = new Customer
            {
                CompanyEntity = company,
                Code = company.CustomerCode,
                LegalName = company.CompanyName,
                IsActive = true
            };
            db.Projects.Add(new Project
            {
                Code = "DELETE-ADAPTER-PROJECT",
                Name = "Adapter Reference Project",
                Type = ProjectType.Internal,
                Customer = customer,
                ManagerId = adminId
            });
            await db.SaveChangesAsync();
            companyId = company.Id;
            customerId = customer.Id;
        }

        var deleteResponse = await PostForm($"/CompanyEntity/Delete/{companyId}", new Dictionary<string, string>());
        Assert.AreEqual(HttpStatusCode.OK, deleteResponse.StatusCode);
        var html = await deleteResponse.Content.ReadAsStringAsync();
        StringAssert.Contains(html, "1 projects as customer");

        using var verifyScope = Server!.Services.CreateScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
        Assert.IsNotNull(await verifyDb.CompanyEntities.FindAsync(companyId));
        Assert.IsNotNull(await verifyDb.Customers.FindAsync(customerId));
    }

    [TestMethod]
    public async Task DeleteCompanyEntity_WithDependencies_HandlesCorrectly()
    {
        // 1. Login as admin
        await LoginAsAdmin();

        // 2. Create a Company Entity
        var createResponse = await PostForm("/CompanyEntity/Create", new Dictionary<string, string>
        {
            { "CompanyName", "Delete Dependency Test" },
            { "EntityCode", "DEP123" }
        });
        Assert.AreEqual(HttpStatusCode.Found, createResponse.StatusCode);

        int entityId;
        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            var entity = await db.CompanyEntities.FirstAsync(e => e.EntityCode == "DEP123");
            entityId = entity.Id;

            // 3. Add required dependencies from both legacy and project-finance modules.
            var account = new FinanceAccount
            {
                AccountName = "Test Account",
                CompanyEntityId = entityId,
                Currency = "CNY"
            };
            var ownerCustomer = new Customer
            {
                Code = "DELETE-OWNER-CUSTOMER",
                LegalName = "Separate Project Customer",
                IsActive = true
            };
            var adminId = await db.Users.Where(user => user.UserName == "admin").Select(user => user.Id).SingleAsync();
            var ownedProject = new Project
            {
                Code = "DELETE-OWNER-PROJECT",
                Name = "Owned Reference Project",
                Type = ProjectType.Internal,
                Customer = ownerCustomer,
                OwningCompanyEntityId = entityId,
                ManagerId = adminId
            };
            db.AddRange(account, ownedProject);
            await db.SaveChangesAsync();
        }

        // 4. Try to delete - should fail with error message
        var deleteResponse = await PostForm($"/CompanyEntity/Delete/{entityId}", new Dictionary<string, string>());
        Assert.AreEqual(HttpStatusCode.OK, deleteResponse.StatusCode); // Returns view with error
        var html = await deleteResponse.Content.ReadAsStringAsync();
        StringAssert.Contains(html, "1 owning projects");
        StringAssert.Contains(html, "1 finance accounts (Ledger)");

        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            
            // 5. Remove the required dependencies
            var account = await db.FinanceAccounts.FirstAsync(a => a.CompanyEntityId == entityId);
            var ownedProject = await db.Projects.FirstAsync(project => project.OwningCompanyEntityId == entityId);
            db.RemoveRange(account, ownedProject);
            await db.SaveChangesAsync();

            // 6. Add optional dependencies
            var server = new Server { Hostname = "test-server", CompanyEntityId = entityId };
            db.Servers.Add(server);
            
            var user = await db.Users.FirstAsync();
            user.SigningEntityId = entityId;
            
            // 7. Add some logs
            var log = new CompanyEntityLog
            {
                CompanyEntityId = entityId,
                UserId = user.Id,
                Action = "Test Log"
            };
            db.CompanyEntityLogs.Add(log);
            
            await db.SaveChangesAsync();
        }

        // 8. Delete again - should succeed
        var deleteResponse2 = await PostForm($"/CompanyEntity/Delete/{entityId}", new Dictionary<string, string>());
        AssertRedirect(deleteResponse2, "/CompanyEntity/Index?tab=companies&role=all&page=1");

        using (var scope = Server!.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
            
            // 9. Verify entity is gone
            var entity = await db.CompanyEntities.FindAsync(entityId);
            Assert.IsNull(entity);

            // 10. Verify optional dependencies are null
            var server = await db.Servers.FirstAsync(s => s.Hostname == "test-server");
            Assert.IsNull(server.CompanyEntityId);

            var user = await db.Users.FirstAsync();
            Assert.IsNull(user.SigningEntityId);

            // 11. Verify logs are deleted
            var logsCount = await db.CompanyEntityLogs.CountAsync(l => l.CompanyEntityId == entityId);
            Assert.AreEqual(0, logsCount);

            // 12. Verify a deletion log exists (with CompanyEntityId = null)
            var deletionLog = await db.CompanyEntityLogs.OrderByDescending(l => l.LogTime).FirstAsync(l => l.Action == "Delete");
            Assert.IsNull(deletionLog.CompanyEntityId);
            StringAssert.Contains(deletionLog.Details, "Deleted company entity: Delete Dependency Test");
        }
    }
}
