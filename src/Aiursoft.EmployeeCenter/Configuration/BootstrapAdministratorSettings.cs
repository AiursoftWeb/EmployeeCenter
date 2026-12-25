namespace Aiursoft.EmployeeCenter.Configuration;

internal sealed class BootstrapAdministratorSettings
{
    internal const string SectionName = "BootstrapAdministrator";

    public required string UserName { get; init; }
    public required string Email { get; init; }
    public required string Password { get; init; }

    public static BootstrapAdministratorSettings FromConfiguration(IConfiguration configuration)
    {
        var section = configuration.GetSection(SectionName);
        var userName = section[nameof(UserName)];
        var email = section[nameof(Email)];
        var password = section[nameof(Password)];
        if (string.IsNullOrWhiteSpace(userName) || string.IsNullOrWhiteSpace(email) || string.IsNullOrWhiteSpace(password))
        {
            throw new InvalidOperationException("Empty identity store: configure BootstrapAdministrator:UserName, BootstrapAdministrator:Email and BootstrapAdministrator:Password before first startup.");
        }

        return new BootstrapAdministratorSettings { UserName = userName, Email = email, Password = password };
    }
}
