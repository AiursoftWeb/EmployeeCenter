using System.CommandLine;
using Aiursoft.AiurProtocol.Models;
using Aiursoft.CommandFramework.Framework;
using Aiursoft.EmployeeCenter.SDK;
using Aiursoft.EmployeeCenter.SDK.Models;

namespace Aiursoft.EmployeeCenter.Client;

public sealed class DomainAliasHandler(EmplCliEnvironment env) : NavigationCommandHandlerBuilder
{
    protected override string Name => "domain-alias";
    protected override string Description => "Manage registered domain aliases (HTTP redirects and CNAME aliases).";

    protected override CommandHandlerBuilder[] GetSubCommandHandlers() =>
    [
        new ListHandler(env),
        new GetHandler(env),
        new CreateHandler(env),
        new UpdateHandler(env),
        new DeleteHandler(env)
    ];

    private sealed class ListHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "list";
        protected override string Description => "List domain aliases and audit health (requires CanViewInfrastructure).";

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.ListDomainAliasesAsync();

        protected override void WriteHumanOutput(TextWriter output, object result)
        {
            var response = (DomainAliasListResponse)result;
            if (response.CanViewAudit)
            {
                output.WriteLine(
                    $"Summary: Healthy={CliParsingHelper.FmtInt(response.HealthyAliasCount)}, Unhealthy={CliParsingHelper.FmtInt(response.UnhealthyAliasCount)}, Pending={CliParsingHelper.FmtInt(response.PendingAliasCount)}, AvailableUnknownDns={CliParsingHelper.FmtInt(response.AvailableSourceDomains.Count)}");
            }

            if (response.DomainAliases.Count == 0)
            {
                output.WriteLine("No domain aliases found.");
                return;
            }

            foreach (var a in response.DomainAliases)
            {
                var health = a.IsHealthy.HasValue ? (a.IsHealthy.Value ? "Healthy" : "Unhealthy") : "Pending";
                output.WriteLine(
                    $"#{CliParsingHelper.FmtInt(a.Id)}  [{a.Type}/{health}] {a.Domain} -> {a.TargetServiceDomain ?? "-"} {(string.IsNullOrWhiteSpace(a.TargetUrl) ? string.Empty : $"({a.TargetUrl})")}");
            }
        }
    }

    private sealed class GetHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "get";
        protected override string Description => "Get domain alias details (requires CanViewInfrastructure).";

        private readonly Option<int> _id = new("--id") { Description = "Domain alias ID.", Required = true };
        protected override IEnumerable<Option> CommandOptions() => [_id];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.GetDomainAliasAsync(context.GetValue(_id));

        protected override void WriteHumanOutput(TextWriter output, object result) =>
            WriteAliasDetail(output, ((DomainAliasDetailResponse)result).DomainAlias);
    }

    private sealed class CreateHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "create";
        protected override string Description => "Register a domain alias from a current Unknown DNS finding (requires CanManageInfrastructure and CanViewServiceAudit).";

        private readonly Option<string> _domain = new("--domain") { Description = "Source hostname (must be a current Unknown DNS finding).", Required = true };
        private readonly Option<int> _targetServiceId = new("--target-service-id") { Description = "Target service ID.", Required = true };
        private readonly Option<string> _type = new("--type") { Description = "Alias type: HttpRedirect or Cname (default: HttpRedirect).", DefaultValueFactory = _ => "HttpRedirect" };
        private readonly Option<string?> _targetUrl = new("--target-url") { Description = "Absolute HTTPS target URL (required for HttpRedirect)." };
        protected override IEnumerable<Option> CommandOptions() => [_domain, _targetServiceId, _type, _targetUrl];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.CreateDomainAliasAsync(new CreateDomainAliasRequest
            {
                Domain = context.GetValue(_domain)!,
                TargetServiceId = context.GetValue(_targetServiceId),
                Type = context.GetValue(_type) ?? "HttpRedirect",
                TargetUrl = context.GetValue(_targetUrl)
            });

        protected override void WriteHumanOutput(TextWriter output, object result) =>
            WriteAliasDetail(output, ((DomainAliasDetailResponse)result).DomainAlias);
    }

    private sealed class UpdateHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "update";
        protected override string Description => "Update a domain alias target (requires CanManageInfrastructure).";

        private readonly Option<int> _id = new("--id") { Description = "Domain alias ID.", Required = true };
        private readonly Option<int?> _targetServiceId = new("--target-service-id") { Description = "Target service ID." };
        private readonly Option<string?> _type = new("--type") { Description = "Alias type: HttpRedirect or Cname." };
        private readonly Option<string?> _targetUrl = new("--target-url") { Description = "Absolute HTTPS target URL." };
        protected override IEnumerable<Option> CommandOptions() => [_id, _targetServiceId, _type, _targetUrl];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context)
        {
            var id = context.GetValue(_id);
            var existing = (await client.GetDomainAliasAsync(id)).DomainAlias;
            var type = context.GetValue(_type) ?? existing.Type;
            return await client.UpdateDomainAliasAsync(id, new UpdateDomainAliasRequest
            {
                TargetServiceId = context.GetValue(_targetServiceId) ?? existing.TargetServiceId,
                Type = type,
                TargetUrl = context.GetValue(_targetUrl) ?? existing.TargetUrl
            });
        }

        protected override void WriteHumanOutput(TextWriter output, object result) =>
            WriteAliasDetail(output, ((DomainAliasDetailResponse)result).DomainAlias);
    }

    private sealed class DeleteHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "delete";
        protected override string Description => "Delete a domain alias (requires CanManageInfrastructure).";

        private readonly Option<int> _id = new("--id") { Description = "Domain alias ID.", Required = true };
        protected override IEnumerable<Option> CommandOptions() => [_id];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.DeleteDomainAliasAsync(context.GetValue(_id));

        protected override void WriteHumanOutput(TextWriter output, object result) =>
            output.WriteLine(((AiurResponse)result).Message ?? "Domain alias deleted.");
    }

    private static void WriteAliasDetail(TextWriter output, DomainAliasDto a)
    {
        output.WriteLine($"Domain Alias #{CliParsingHelper.FmtInt(a.Id)}: {a.Domain}");
        output.WriteLine($"Type: {a.Type} | Target Service: #{CliParsingHelper.FmtInt(a.TargetServiceId)} ({a.TargetServiceDomain ?? "-"})");
        if (!string.IsNullOrWhiteSpace(a.TargetUrl)) output.WriteLine($"Target URL: {a.TargetUrl}");
        if (a.IsHealthy.HasValue) output.WriteLine($"Audit Health: {(a.IsHealthy.Value ? "Healthy" : "Unhealthy")}");
    }
}
