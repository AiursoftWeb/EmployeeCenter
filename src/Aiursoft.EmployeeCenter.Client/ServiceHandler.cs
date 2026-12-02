using System.CommandLine;
using System.Globalization;
using Aiursoft.AiurProtocol.Models;
using Aiursoft.CommandFramework.Framework;
using Aiursoft.EmployeeCenter.SDK;
using Aiursoft.EmployeeCenter.SDK.Models;

namespace Aiursoft.EmployeeCenter.Client;

public sealed class ServiceHandler(EmplCliEnvironment env) : NavigationCommandHandlerBuilder
{
    protected override string Name => "service";
    protected override string Description => "Manage registered infrastructure services, data quality, and DNS providers.";

    protected override CommandHandlerBuilder[] GetSubCommandHandlers() =>
    [
        new SummaryHandler(env),
        new ListHandler(env),
        new GetHandler(env),
        new DataQualityHandler(env),
        new CreateHandler(env),
        new UpdateHandler(env),
        new RetireHandler(env),
        new DnsProviderHandler(env)
    ];

    private sealed class SummaryHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "summary";
        protected override string Description => "Show infrastructure service dashboard summary (requires CanViewInfrastructure).";

        private readonly Option<int?> _serverId = new("--server-id") { Description = "Filter summary by server ID." };
        protected override IEnumerable<Option> CommandOptions() => [_serverId];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.GetServiceSummaryAsync(context.GetValue(_serverId));

        protected override void WriteHumanOutput(TextWriter output, object result)
        {
            var s = (ServiceSummaryResponse)result;
            output.WriteLine($"Total Services: {CliParsingHelper.FmtInt(s.TotalServices)} (Running: {CliParsingHelper.FmtInt(s.RunningServices)}, Assigned: {CliParsingHelper.FmtInt(s.AssignedServices)})");
            output.WriteLine($"Cloudflare Proxied: {CliParsingHelper.FmtInt(s.CloudflareProxiedServices)} | FRPS: {CliParsingHelper.FmtInt(s.FrpsServices)} | Authentik: {CliParsingHelper.FmtInt(s.AuthentikIntegratedServices)} | Self-Developed: {CliParsingHelper.FmtInt(s.SelfDevelopedServices)}");
            output.WriteLine($"Active Servers: {CliParsingHelper.FmtInt(s.ActiveServerCount)} | Active Locations: {CliParsingHelper.FmtInt(s.ActiveLocationCount)}");
            if (s.OperationalPercentage.HasValue)
            {
                output.WriteLine(
                    $"Audit Health: {s.OperationalPercentage.Value.ToString("F1", CultureInfo.InvariantCulture)}% | Critical: {CliParsingHelper.FmtInt(s.DnsAuditCriticalCount ?? 0)}, Error: {CliParsingHelper.FmtInt(s.DnsAuditErrorCount ?? 0)}, Warning: {CliParsingHelper.FmtInt(s.DnsAuditWarningCount ?? 0)}");
            }
        }
    }

    private sealed class ListHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "list";
        protected override string Description => "List registered services (requires CanViewInfrastructure).";

        private readonly Option<int?> _serverId = new("--server-id") { Description = "Filter by server or FRPS server ID." };
        private readonly Option<bool> _includeRetired = new("--include-retired") { Description = "Include retired services." };
        private readonly Option<string?> _status = new("--status") { Description = "Filter by status (Running, Developing, Testing, Offline, Retired)." };
        private readonly Option<string?> _purpose = new("--purpose") { Description = "Filter by purpose (Global, Domestic, Both, Internal, InternalAndPartners)." };
        private readonly Option<string?> _search = new("--search") { Description = "Search by primary domain, name, or remark." };
        protected override IEnumerable<Option> CommandOptions() => [_serverId, _includeRetired, _status, _purpose, _search];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.ListServicesAsync(
                context.GetValue(_serverId),
                context.GetValue(_includeRetired),
                context.GetValue(_status),
                context.GetValue(_purpose),
                context.GetValue(_search));

        protected override void WriteHumanOutput(TextWriter output, object result)
        {
            var response = (ServiceListResponse)result;
            if (response.Services.Count == 0)
            {
                output.WriteLine("No services found.");
                return;
            }

            foreach (var s in response.Services)
            {
                var obs = s.LatestObservation != null ? $" | Health: {s.LatestObservation.Health}" : string.Empty;
                output.WriteLine(
                    $"#{CliParsingHelper.FmtInt(s.Id)}  [{s.Status}/{s.Purpose}] {s.PrimaryDomain} ({s.Name ?? "-"}) | Server: {s.ServerHostname ?? "-"}{obs}");
            }
        }
    }

    private sealed class GetHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "get";
        protected override string Description => "Get full details of a service (requires CanViewInfrastructure).";

        private readonly Option<int> _id = new("--id") { Description = "Service ID.", Required = true };
        protected override IEnumerable<Option> CommandOptions() => [_id];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.GetServiceAsync(context.GetValue(_id));

        protected override void WriteHumanOutput(TextWriter output, object result) =>
            WriteServiceDetail(output, ((ServiceDetailResponse)result).Service);
    }

    private sealed class DataQualityHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "data-quality";
        protected override string Description => "Scan infrastructure registry data quality issues (requires CanManageInfrastructure).";

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.ScanInfrastructureDataQualityAsync();

        protected override void WriteHumanOutput(TextWriter output, object result)
        {
            var response = (InfrastructureDataQualityResponse)result;
            if (response.Issues.Count == 0)
            {
                output.WriteLine("No infrastructure data quality issues found.");
                return;
            }

            foreach (var i in response.Issues)
            {
                output.WriteLine($"[{i.Severity}] {i.ResourceType} #{CliParsingHelper.FmtInt(i.ResourceId)} ({i.Code}): {i.Message}");
            }
        }
    }

    private sealed class CreateHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "create";
        protected override string Description => "Register a new service (requires CanManageInfrastructure).";

        private readonly Option<string> _name = new("--name") { Description = "Service display name.", Required = true };
        private readonly Option<string> _domain = new("--domain") { Description = "Primary domain.", Required = true };
        private readonly Option<int?> _companyEntityId = new("--company-entity-id") { Description = "Owner company entity ID." };
        private readonly Option<int?> _alternativeServiceId = new("--alternative-service-id") { Description = "Alternative service ID." };
        private readonly Option<string?> _protocols = new("--protocols") { Description = "Protocols (e.g. HTTPS, TCP)." };
        private readonly Option<int?> _serverId = new("--server-id") { Description = "Hosting server ID." };
        private readonly Option<bool> _viaFrps = new("--via-frps") { Description = "Service is exposed via FRPS." };
        private readonly Option<int?> _frpsServerId = new("--frps-server-id") { Description = "FRPS relay server ID." };
        private readonly Option<int?> _dnsProviderId = new("--dns-provider-id") { Description = "DNS provider ID." };
        private readonly Option<bool> _cloudflareProxied = new("--cloudflare-proxied") { Description = "Orange-cloud Cloudflare proxied." };
        private readonly Option<bool> _disableAvailabilityAudit = new("--disable-availability-audit") { Description = "Disable availability audit for this service." };
        private readonly Option<string> _status = new("--status") { Description = "Status (default: Running).", DefaultValueFactory = _ => "Running" };
        private readonly Option<string> _purpose = new("--purpose") { Description = "Purpose (default: Global).", DefaultValueFactory = _ => "Global" };
        private readonly Option<bool> _authentik = new("--authentik") { Description = "Authentik SSO integrated." };
        private readonly Option<bool> _selfDeveloped = new("--self-developed") { Description = "Self-developed service." };
        private readonly Option<string?> _remark = new("--remark") { Description = "Remark." };

        protected override IEnumerable<Option> CommandOptions() =>
        [
            _name, _domain, _companyEntityId, _alternativeServiceId, _protocols, _serverId,
            _viaFrps, _frpsServerId, _dnsProviderId, _cloudflareProxied, _disableAvailabilityAudit,
            _status, _purpose, _authentik, _selfDeveloped, _remark
        ];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
            await client.CreateServiceAsync(new CreateServiceRequest
            {
                Name = context.GetValue(_name)!,
                PrimaryDomain = context.GetValue(_domain)!,
                CompanyEntityId = context.GetValue(_companyEntityId),
                AlternativeServiceId = context.GetValue(_alternativeServiceId),
                Protocols = context.GetValue(_protocols),
                ServerId = context.GetValue(_serverId),
                IsViaFrps = context.GetValue(_viaFrps),
                FrpsServerId = context.GetValue(_frpsServerId),
                DnsProviderId = context.GetValue(_dnsProviderId),
                IsCloudflareProxied = context.GetValue(_cloudflareProxied),
                IsAvailabilityAuditEnabled = !context.GetValue(_disableAvailabilityAudit),
                Status = context.GetValue(_status) ?? "Running",
                Purpose = context.GetValue(_purpose) ?? "Global",
                AuthentikIntegrated = context.GetValue(_authentik),
                IsSelfDeveloped = context.GetValue(_selfDeveloped),
                Remark = context.GetValue(_remark)
            });

        protected override void WriteHumanOutput(TextWriter output, object result) =>
            WriteServiceDetail(output, ((ServiceDetailResponse)result).Service);
    }

    private sealed class UpdateHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "update";
        protected override string Description => "Update a registered service (requires CanManageInfrastructure).";

        private readonly Option<int> _id = new("--id") { Description = "Service ID.", Required = true };
        private readonly Option<string?> _name = new("--name") { Description = "Service display name." };
        private readonly Option<string?> _domain = new("--domain") { Description = "Primary domain." };
        private readonly Option<int?> _companyEntityId = new("--company-entity-id") { Description = "Owner company entity ID." };
        private readonly Option<int?> _alternativeServiceId = new("--alternative-service-id") { Description = "Alternative service ID." };
        private readonly Option<string?> _protocols = new("--protocols") { Description = "Protocols." };
        private readonly Option<int?> _serverId = new("--server-id") { Description = "Hosting server ID." };
        private readonly Option<bool?> _viaFrps = new("--via-frps") { Description = "Set FRPS flag (true/false)." };
        private readonly Option<int?> _frpsServerId = new("--frps-server-id") { Description = "FRPS relay server ID." };
        private readonly Option<int?> _dnsProviderId = new("--dns-provider-id") { Description = "DNS provider ID." };
        private readonly Option<bool?> _cloudflareProxied = new("--cloudflare-proxied") { Description = "Set Cloudflare proxy flag (true/false)." };
        private readonly Option<bool?> _availabilityAudit = new("--availability-audit") { Description = "Enable/disable availability audit (true/false)." };
        private readonly Option<string?> _status = new("--status") { Description = "Status." };
        private readonly Option<string?> _purpose = new("--purpose") { Description = "Purpose." };
        private readonly Option<bool?> _authentik = new("--authentik") { Description = "Authentik integrated (true/false)." };
        private readonly Option<bool?> _selfDeveloped = new("--self-developed") { Description = "Self-developed (true/false)." };
        private readonly Option<string?> _remark = new("--remark") { Description = "Remark." };

        protected override IEnumerable<Option> CommandOptions() =>
        [
            _id, _name, _domain, _companyEntityId, _alternativeServiceId, _protocols, _serverId,
            _viaFrps, _frpsServerId, _dnsProviderId, _cloudflareProxied, _availabilityAudit,
            _status, _purpose, _authentik, _selfDeveloped, _remark
        ];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context)
        {
            var id = context.GetValue(_id);
            var existing = (await client.GetServiceAsync(id)).Service;
            var isViaFrps = context.GetValue(_viaFrps) ?? existing.IsViaFrps;
            return await client.UpdateServiceAsync(id, new UpdateServiceRequest
            {
                Name = context.GetValue(_name) ?? existing.Name ?? string.Empty,
                PrimaryDomain = context.GetValue(_domain) ?? existing.PrimaryDomain,
                CompanyEntityId = context.GetValue(_companyEntityId) ?? existing.CompanyEntityId,
                AlternativeServiceId = context.GetValue(_alternativeServiceId) ?? existing.AlternativeServiceId,
                Protocols = context.GetValue(_protocols) ?? existing.Protocols,
                ServerId = context.GetValue(_serverId) ?? existing.ServerId,
                IsViaFrps = isViaFrps,
                FrpsServerId = isViaFrps ? (context.GetValue(_frpsServerId) ?? existing.FrpsServerId) : null,
                DnsProviderId = context.GetValue(_dnsProviderId) ?? existing.DnsProviderId,
                IsCloudflareProxied = context.GetValue(_cloudflareProxied) ?? existing.IsCloudflareProxied,
                IsAvailabilityAuditEnabled = context.GetValue(_availabilityAudit) ?? existing.IsAvailabilityAuditEnabled,
                Status = context.GetValue(_status) ?? existing.Status,
                Purpose = context.GetValue(_purpose) ?? existing.Purpose,
                AuthentikIntegrated = context.GetValue(_authentik) ?? existing.AuthentikIntegrated,
                IsSelfDeveloped = context.GetValue(_selfDeveloped) ?? existing.IsSelfDeveloped,
                Remark = context.GetValue(_remark) ?? existing.Remark,
                ConcurrencyToken = existing.ConcurrencyToken
            });
        }

        protected override void WriteHumanOutput(TextWriter output, object result) =>
            WriteServiceDetail(output, ((ServiceDetailResponse)result).Service);
    }

    private sealed class RetireHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
    {
        protected override string Name => "retire";
        protected override string Description => "Soft-retire a service (requires CanManageInfrastructure).";

        private readonly Option<int> _id = new("--id") { Description = "Service ID.", Required = true };
        protected override IEnumerable<Option> CommandOptions() => [_id];

        protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context)
        {
            var id = context.GetValue(_id);
            var existing = (await client.GetServiceAsync(id)).Service;
            return await client.RetireServiceAsync(id, existing.ConcurrencyToken);
        }

        protected override void WriteHumanOutput(TextWriter output, object result) =>
            WriteServiceDetail(output, ((ServiceDetailResponse)result).Service);
    }

    private sealed class DnsProviderHandler(EmplCliEnvironment env) : NavigationCommandHandlerBuilder
    {
        protected override string Name => "dns-provider";
        protected override string Description => "Manage DNS providers.";

        protected override CommandHandlerBuilder[] GetSubCommandHandlers() =>
        [
            new ListDnsProvidersHandler(env),
            new CreateDnsProviderHandler(env),
            new DeleteDnsProviderHandler(env)
        ];

        private sealed class ListDnsProvidersHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
        {
            protected override string Name => "list";
            protected override string Description => "List DNS providers (requires CanViewInfrastructure).";

            protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
                await client.ListDnsProvidersAsync();

            protected override void WriteHumanOutput(TextWriter output, object result)
            {
                var response = (DnsProviderListResponse)result;
                if (response.DnsProviders.Count == 0)
                {
                    output.WriteLine("No DNS providers found.");
                    return;
                }

                foreach (var p in response.DnsProviders)
                {
                    output.WriteLine($"#{CliParsingHelper.FmtInt(p.Id)}  {p.Name} (Services: {CliParsingHelper.FmtInt(p.ServiceCount)})");
                }
            }
        }

        private sealed class CreateDnsProviderHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
        {
            protected override string Name => "create";
            protected override string Description => "Create a DNS provider (requires CanManageInfrastructure).";

            private readonly Option<string> _name = new("--name") { Description = "DNS provider name.", Required = true };
            private readonly Option<string?> _description = new("--description") { Description = "Optional description." };
            protected override IEnumerable<Option> CommandOptions() => [_name, _description];

            protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
                await client.CreateDnsProviderAsync(new CreateDnsProviderRequest
                {
                    Name = context.GetValue(_name)!,
                    Description = context.GetValue(_description)
                });

            protected override void WriteHumanOutput(TextWriter output, object result)
            {
                var p = ((DnsProviderResponse)result).DnsProvider;
                output.WriteLine($"Created DNS provider #{CliParsingHelper.FmtInt(p.Id)}: {p.Name}");
            }
        }

        private sealed class DeleteDnsProviderHandler(EmplCliEnvironment env) : EmplCommandHandler(env)
        {
            protected override string Name => "delete";
            protected override string Description => "Delete an unused DNS provider (requires CanManageInfrastructure).";

            private readonly Option<int> _id = new("--id") { Description = "DNS provider ID.", Required = true };
            protected override IEnumerable<Option> CommandOptions() => [_id];

            protected override async Task<object> InvokeAsync(EmployeeCenterApiClient client, ParseResult context) =>
                await client.DeleteDnsProviderAsync(context.GetValue(_id));

            protected override void WriteHumanOutput(TextWriter output, object result) =>
                output.WriteLine(((AiurResponse)result).Message ?? "DNS provider deleted.");
        }
    }

    private static void WriteServiceDetail(TextWriter output, ServiceDto s)
    {
        output.WriteLine($"Service #{CliParsingHelper.FmtInt(s.Id)}: {s.Name ?? "-"} ({s.PrimaryDomain})");
        output.WriteLine($"Status: {s.Status} | Purpose: {s.Purpose} | Retired: {(s.RetiredAt.HasValue ? CliParsingHelper.FmtDateTime(s.RetiredAt.Value) : "No")}");
        output.WriteLine($"Server: {s.ServerHostname ?? "-"} | FRPS: {(s.IsViaFrps ? s.FrpsServerHostname ?? "Yes" : "No")} | DNS Provider: {s.DnsProviderName ?? "-"}");
        output.WriteLine($"Cloudflare Proxied: {s.IsCloudflareProxied} | Availability Audit: {s.IsAvailabilityAuditEnabled} | Authentik: {s.AuthentikIntegrated} | Self-Developed: {s.IsSelfDeveloped}");
        if (!string.IsNullOrWhiteSpace(s.Protocols)) output.WriteLine($"Protocols: {s.Protocols}");
        if (!string.IsNullOrWhiteSpace(s.Remark)) output.WriteLine($"Remark: {s.Remark}");
        if (s.LatestObservation != null)
        {
            output.WriteLine($"Latest Observation: [{s.LatestObservation.Health}] {s.LatestObservation.Details}");
        }
    }
}
