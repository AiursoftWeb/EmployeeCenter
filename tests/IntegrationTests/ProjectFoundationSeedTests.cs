using Microsoft.Extensions.Configuration;
using Aiursoft.EmployeeCenter.Authorization;
using Aiursoft.WebTools.Abstractions.Models;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Aiursoft.EmployeeCenter.Tests.IntegrationTests;

[TestClass]
public class ProjectFoundationSeedTests : TestBase
{
    protected override async Task<IHost> CreateHostAsync() => await AppAsync<IsolatedSeedStartup>([], port: Port);

    private sealed class SeedTestDbContext(DbContextOptions<SeedTestDbContext> options) : EmployeeCenterDbContext(options)
    {
        public override Task MigrateAsync(CancellationToken cancellationToken) => Database.EnsureCreatedAsync(cancellationToken);
        public override Task<bool> CanConnectAsync() => Database.CanConnectAsync();
    }

    public sealed class IsolatedSeedStartup : Startup, IWebStartup
    {
        void IWebStartup.ConfigureServices(IConfiguration configuration, IWebHostEnvironment environment, IServiceCollection services)
        {
            base.ConfigureServices(configuration, environment, services);
            var databaseName = $"seed-tests-{Guid.NewGuid():N}";
            services.RemoveAll<EmployeeCenterDbContext>();
            services.AddDbContext<SeedTestDbContext>(options => options.UseInMemoryDatabase(databaseName));
            services.AddScoped<EmployeeCenterDbContext>(provider => provider.GetRequiredService<SeedTestDbContext>());
        }
    }

    [TestMethod]
    public async Task SeedsSingleInternalCustomerIdempotently()
    {
        var server = Server ?? throw new InvalidOperationException("The test server was not started.");
        await server.SeedAsync();

        using var scope = server.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
        var customers = await db.Customers
            .Where(customer => customer.Code == Customer.InternalCustomerCode)
            .ToListAsync();

        Assert.HasCount(1, customers);
        Assert.IsTrue(customers[0].IsInternal);
        Assert.AreEqual(Customer.InternalCustomerName, customers[0].LegalName);
    }

    [TestMethod]
    public async Task BootstrapAdministratorCanManageRolesButReceivesNoLegacyCorrectionGrant()
    {
        using var scope = Server!.Services.CreateScope();
        var roleManager = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
        var administrators = await roleManager.FindByNameAsync("Administrators");
        Assert.IsNotNull(administrators);
        var permissions = (await roleManager.GetClaimsAsync(administrators))
            .Where(claim => claim.Type == AppPermissions.Type).Select(claim => claim.Value).ToHashSet();

        Assert.Contains(AppPermissionNames.CanEditRoles, permissions);
        Assert.DoesNotContain(AppPermissionNames.CanCorrectLegacyPurchaseContracts, permissions);
        Assert.IsNull(await roleManager.FindByNameAsync("Accounts Payable Clerk"));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ExistingIdentityStorePreservesUsersRolesAndClaims(bool hasAccountsPayableRole)
    {
        const string adminRoleName = "Administrators";
        const string apRoleName = "Accounts Payable Clerk";
        var server = Server!;
        string? passwordHash;
        using (var scope = server.Services.CreateScope())
        {
            var roles = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
            var users = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
            var admin = await users.FindByNameAsync(TestBootstrapAdministrator.UserName);
            Assert.IsNotNull(admin);
            passwordHash = admin.PasswordHash;
            var administrators = await roles.FindByNameAsync(adminRoleName);
            Assert.IsNotNull(administrators);
            foreach (var permission in new[] { AppPermissionNames.CanManagePayroll, AppPermissionNames.CanAdministerProjects })
            {
                Assert.IsTrue((await roles.RemoveClaimAsync(administrators, new Claim(AppPermissions.Type, permission))).Succeeded);
            }
            if (hasAccountsPayableRole)
            {
                var ap = new IdentityRole(apRoleName);
                Assert.IsTrue((await roles.CreateAsync(ap)).Succeeded);
                Assert.IsTrue((await roles.AddClaimAsync(ap, new Claim(AppPermissions.Type, AppPermissionNames.CanViewPayables))).Succeeded);
            }
        }

        var configuration = server.Services.GetRequiredService<IConfiguration>();
        configuration["BootstrapAdministrator:Password"] = null;
        await server.SeedAsync();
        configuration["BootstrapAdministrator:UserName"] = "unused-bootstrap-user";
        configuration["BootstrapAdministrator:Password"] = $"Unused9!{Guid.NewGuid():N}";
        await server.SeedAsync();

        using var verifyScope = server.Services.CreateScope();
        var verifyRoles = verifyScope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
        var verifyUsers = verifyScope.ServiceProvider.GetRequiredService<UserManager<User>>();
        var existingAdmin = await verifyUsers.FindByNameAsync(TestBootstrapAdministrator.UserName);
        Assert.IsNotNull(existingAdmin);
        Assert.IsTrue(passwordHash == existingAdmin.PasswordHash, "Startup must not reset or rehash the existing password.");
        Assert.IsTrue(await verifyUsers.IsInRoleAsync(existingAdmin, adminRoleName));
        Assert.HasCount(1, await verifyUsers.Users.ToListAsync());

        var adminRole = await verifyRoles.FindByNameAsync(adminRoleName);
        Assert.IsNotNull(adminRole);
        var adminPermissions = (await verifyRoles.GetClaimsAsync(adminRole)).Select(claim => claim.Value).ToHashSet();
        Assert.Contains(AppPermissionNames.CanEditRoles, adminPermissions);
        Assert.DoesNotContain(AppPermissionNames.CanManagePayroll, adminPermissions);
        Assert.DoesNotContain(AppPermissionNames.CanAdministerProjects, adminPermissions);
        Assert.DoesNotContain(AppPermissionNames.CanCorrectLegacyPurchaseContracts, adminPermissions);
        var apRole = await verifyRoles.FindByNameAsync(apRoleName);
        if (hasAccountsPayableRole)
        {
            Assert.IsNotNull(apRole);
            CollectionAssert.AreEquivalent(new[] { AppPermissionNames.CanViewPayables },
                (await verifyRoles.GetClaimsAsync(apRole)).Select(claim => claim.Value).ToArray());
        }
        else
        {
            Assert.IsNull(apRole);
        }
    }
}
