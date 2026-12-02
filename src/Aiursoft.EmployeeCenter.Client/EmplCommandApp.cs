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
            .WithFeature(new FileHandler(environment))
            .WithFeature(new CompanyHandler(environment))
            .WithFeature(new LedgerHandler(environment))
            .WithFeature(new PayrollHandler(environment))
            .WithFeature(new ReimbursementHandler(environment))
            .WithFeature(new UserHandler(environment))
            .WithFeature(new RoleHandler(environment))
            .WithFeature(new LeaveHandler(environment))
            .WithFeature(new ContractHandler(environment))
            .WithFeature(new WeeklyReportHandler(environment))
            .WithFeature(new AssetHandler(environment))
            .WithFeature(new IntangibleAssetHandler(environment))
            .WithFeature(new ServerHandler(environment))
            .WithFeature(new ServiceHandler(environment))
            .WithFeature(new DomainAliasHandler(environment))
            .WithFeature(new ServiceAuditHandler(environment))
            .WithFeature(new SshKeyHandler(environment))
            .WithFeature(new PasswordHandler(environment));
    }
}
