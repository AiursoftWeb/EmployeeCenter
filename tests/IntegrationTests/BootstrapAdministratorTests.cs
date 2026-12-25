using Aiursoft.EmployeeCenter.Services.Authentication;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;

namespace Aiursoft.EmployeeCenter.Tests.IntegrationTests;

[TestClass]
public class BootstrapAdministratorTests
{
    private sealed class BootstrapDbContext(DbContextOptions<BootstrapDbContext> options) : EmployeeCenterDbContext(options);

    [TestMethod]
    [DataRow("UserName")]
    [DataRow("Email")]
    [DataRow("Password")]
    [DataRow("invalid-password")]
    public async Task MissingOrInvalidBootstrapCredentialsLeaveIdentityStoreEmpty(string scenario)
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        using var host = new HostBuilder()
            .ConfigureServices((context, services) =>
            {
                context.Configuration["AppSettings:AuthProvider"] = "Local";
                context.Configuration["AppSettings:Local:AllowWeakPassword"] = "false";
                services.AddDbContext<EmployeeCenterDbContext, BootstrapDbContext>(options => options.UseSqlite(connection));
                services.AddEmployeeCenterAuth(context.Configuration);
            }).Build();
        var configuration = host.Services.GetRequiredService<IConfiguration>();
        configuration["BootstrapAdministrator:UserName"] = "deployment-owner";
        configuration["BootstrapAdministrator:Email"] = "deployment-owner@example.test";
        configuration["BootstrapAdministrator:Password"] = TestBootstrapAdministrator.Password;
        if (scenario == "invalid-password")
            configuration["BootstrapAdministrator:Password"] = "x";
        else
            configuration[$"BootstrapAdministrator:{scenario}"] = null;

        using var scope = host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<EmployeeCenterDbContext>();
        await db.Database.EnsureCreatedAsync();
        var error = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => host.SeedAsync());
        Assert.Contains(scenario == "invalid-password" ? "Unable to create" : "Empty identity store", error.Message);
        Assert.IsFalse(await db.Users.AnyAsync());
        Assert.IsFalse(await db.Roles.AnyAsync());
        Assert.IsFalse(await db.RoleClaims.AnyAsync());
    }
}
