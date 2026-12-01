using Aiursoft.CommandFramework;

namespace Aiursoft.EmployeeCenter.Client;

public static class EmplCommandApp
{
    public static NestedCommandApp Create(EmplCliEnvironment? env = null)
    {
        var environment = env ?? EmplCliEnvironment.Default;
        return new NestedCommandApp()
            .WithFeature(new LoginHandler(environment))
            .WithFeature(new LogoutHandler(environment))
            .WithFeature(new WhoAmIHandler(environment))
            .WithFeature(new FileHandler(environment));
    }
}
