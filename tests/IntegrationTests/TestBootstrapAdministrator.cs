using Aiursoft.EmployeeCenter.Configuration;
using Microsoft.Extensions.Configuration;

namespace Aiursoft.EmployeeCenter.Tests.IntegrationTests;

internal static class TestBootstrapAdministrator
{
    internal const string UserName = "admin";
    internal const string Email = "admin@default.com";
    internal static string Password { get; } = $"Fixture9!{Guid.NewGuid():N}";

    internal static Task<IHost> SeedWithTestAdministratorAsync(this IHost host)
    {
        var configuration = host.Services.GetRequiredService<IConfiguration>();
        configuration[$"{BootstrapAdministratorSettings.SectionName}:UserName"] = UserName;
        configuration[$"{BootstrapAdministratorSettings.SectionName}:Email"] = Email;
        configuration[$"{BootstrapAdministratorSettings.SectionName}:Password"] = Password;
        return host.SeedAsync();
    }
}
